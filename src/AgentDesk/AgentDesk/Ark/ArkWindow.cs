using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using AgentDesk.Scanning;
using AgentDesk.Sessions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentDesk.Ark
{
    /// <summary>
    /// 方舟：放在桌面上的透明小視窗，每個執行中的 session 是一隻動物，點下去就切到它的終端機分頁。
    /// 圖形與動物的狀態由 Web/ark.js 決定；session 的偵測與切換都由主視窗提供。
    /// </summary>
    public class ArkWindow : Window
    {
        #region Define Field
        private const string WebHost = "agentdesk.example";
        private const int RandomCaptain = -1;                   // 與 ark.js 相同
        private const double TinyWidth = 150;
        private const double HeightRatio = 570 / 900d;          // 與 ark.js 的畫布比例相同
        private const double TinyHeightRatio = 670 / 900d;      // 縮小時上面多一塊放數字
        private static readonly (string Name, double Width)[] Sizes = { ("小", 360), ("中", ArkSettings.DefaultWidth), ("大", 580) };
        private static readonly TimeSpan RecheckDelay = TimeSpan.FromSeconds(2);

        // 選「隨機」時的船長，由 ark.js 除以船長數取餘數。static 才能在方舟隱藏再出現時維持同一位，下次啟動才換
        private static int _randomPick = Random.Shared.Next();

        private readonly ArkSettings _settings;
        private readonly CoreWebView2Environment _environment;
        private readonly SessionMonitor _monitor;
        private readonly Func<RunningSession, string> _findTitle;
        private readonly Func<int, Task<string?>> _switchTo;
        private readonly ClaudeQuestions _questions = new ClaudeQuestions(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"));
        private readonly WebView2CompositionControl _web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Transparent };

        private bool _isWebReady;
        private HashSet<int> _asking = new HashSet<int>();      // 停下來、最後一句是問句的 session
        private string[] _captains = Array.Empty<string>();
        private int _captain;
        #endregion

        #region Define Event
        /// <summary>位置、大小等設定變了，要存檔。</summary>
        public event Action? SettingsChanged;

        /// <summary>使用者選了「隱藏方舟」，或畫面無法啟動。</summary>
        public event Action? HideRequested;

        /// <summary>使用者選了「靜音」。</summary>
        public event Action? MuteRequested;
        #endregion

        #region Define Property
        /// <summary>選單上的「靜音」有沒有打勾；音效由主視窗播放。</summary>
        public bool IsMuted { get; set; }
        #endregion

        #region Constructor / Destructor
        /// <summary>switchTo 切到指定 PID 的 session，成功時回傳 null，失敗時回傳要顯示的原因。</summary>
        public ArkWindow(ArkSettings settings, CoreWebView2Environment environment, SessionMonitor monitor,
            Func<RunningSession, string> findTitle, Func<int, Task<string?>> switchTo)
        {
            _settings = settings;
            _environment = environment;
            _monitor = monitor;
            _findTitle = findTitle;
            _switchTo = switchTo;

            Title = "AgentDesk 方舟";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = settings.IsTopmost;
            ShowInTaskbar = false;
            ShowActivated = false;
            Content = _web;
            SourceInitialized += Window_SourceInitialized;
            Loaded += Window_Loaded;
            ContentRendered += (_, _) => ApplyLayer();
            Closed += Window_Closed;
        }
        #endregion

        #region Member Function : Session
        // 在背景執行緒。停下來的狀態可能比最後一句話先寫進檔案，所以隔一下再看一次
        private async void Monitor_Changed(IReadOnlyList<RunningSession> sessions)
        {
            CheckQuestions(sessions);
            await Task.Delay(RecheckDelay);
            CheckQuestions(_monitor.Current);
        }

        private void CheckQuestions(IReadOnlyList<RunningSession> sessions)
        {
            HashSet<int> asking = new HashSet<int>();
            try
            {
                asking = sessions
                    .Where(s => s.Cli == EmCli.Claude && s.Status == EmRunStatus.Idle && !s.NeedsReply && s.SessionId != null && _questions.IsAsking(s.SessionId))
                    .Select(s => s.Pid).ToHashSet();
            }
            catch (Exception ex)
            {
                AppLog.Error("判斷 session 是不是在問問題失敗", ex);
            }
            Dispatcher.BeginInvoke(() =>
            {
                _asking = asking;
                PostSessions();
            });
        }

        /// <summary>依 PID 排，順序才固定；睡著的排到後面由 ark.js 處理。</summary>
        public void PostSessions()
        {
            PostToWeb(new
            {
                type = "sessions",
                sessions = _monitor.Current.OrderBy(s => s.Pid).Select(s => new
                {
                    id = s.Pid,
                    cli = s.Cli.ToString().ToLowerInvariant(),
                    path = ProjectMerger.NormalizePath(s.Cwd) ?? s.Cwd,
                    name = Path.GetFileName(s.Cwd.TrimEnd('\\', '/')),
                    title = _findTitle(s),
                    status = s.NeedsReply ? "waiting" : _asking.Contains(s.Pid) && s.Status == EmRunStatus.Idle ? "asking" : s.Status.ToString().ToLowerInvariant(),
                    since = s.Since.ToUnixTimeMilliseconds(),
                }),
            });
        }
        #endregion

        #region Member Function : Layout
        private void ChangeSettings(Action change)
        {
            change();
            ApplyPlace();
            PostView();
            SettingsChanged?.Invoke();
        }

        // 縮放時右下角不動
        private void ApplyPlace()
        {
            NativePoint corner = GetCorner();
            double scale = GetScale(MonitorFromPoint(Inside(corner), MonitorDefaultToNearest));
            double width = _settings.IsTiny ? TinyWidth : _settings.Width;
            int newWidth = (int)Math.Round(width * scale);
            int newHeight = (int)Math.Round(width * (_settings.IsTiny ? TinyHeightRatio : HeightRatio) * scale);

            // 移到縮放比例不同的螢幕時 WPF 會自己再改一次大小，所以設兩次
            for (int i = 0; i < 2; i++)
                SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, corner.X - newWidth, corner.Y - newHeight, newWidth, newHeight, SwpNoZOrder | SwpNoActivate);
        }

        // 第一次開啟，或上次的螢幕已經不在時，放在主螢幕右下角
        private NativePoint GetCorner()
        {
            if (_settings.Right is int right && _settings.Bottom is int bottom)
            {
                NativePoint saved = new NativePoint { X = right, Y = bottom };
                if (MonitorFromPoint(Inside(saved), MonitorDefaultToNull) != IntPtr.Zero)
                    return saved;
            }
            Rect work = SystemParameters.WorkArea;
            double scale = GetScale(MonitorFromPoint(default, MonitorDefaultToNearest));
            return new NativePoint { X = (int)((work.Right - 16) * scale), Y = (int)((work.Bottom - 4) * scale) };
        }

        // 右下角往內一點，用來判斷在哪個螢幕
        private static NativePoint Inside(NativePoint corner) => new NativePoint { X = corner.X - 40, Y = corner.Y - 40 };

        private static double GetScale(IntPtr monitor) => GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96d : 1;

        // 不在最上層時退到所有視窗後面，像貼在桌面上
        private void ApplyLayer()
        {
            Topmost = _settings.IsTopmost;
            if (!_settings.IsTopmost)
                SetWindowPos(new WindowInteropHelper(this).Handle, HwndBottom, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
        }

        // 讓 Windows 接手拖曳，放開滑鼠才會返回
        private void Drag()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            ReleaseCapture();
            SendMessage(hwnd, WmNcLButtonDown, HtCaption, IntPtr.Zero);
            GetWindowRect(hwnd, out NativeRect rect);
            ChangeSettings(() => (_settings.Right, _settings.Bottom) = (rect.Right, rect.Bottom));
        }
        #endregion

        #region Member Function : Menu
        private void ShowMenu()
        {
            ContextMenu menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
            menu.Items.Add(CreateItem(_settings.IsTiny ? "展開（點一下船）" : "縮小（在船身點兩下）", false,
                () => ChangeSettings(() => _settings.IsTiny = !_settings.IsTiny)));

            MenuItem captains = new MenuItem { Header = "換船長" };
            captains.Items.Add(CreateItem("隨機（每次啟動換一位）", _captain == RandomCaptain, () =>
            {
                // 選了就馬上換成另一位，才看得出有作用
                int shown = _captain == RandomCaptain ? _randomPick % _captains.Length : _captain;
                _randomPick = (shown + Random.Shared.Next(1, _captains.Length)) % _captains.Length;
                _captain = RandomCaptain;
                PostToWeb(new { type = "captain", index = _captain, pick = _randomPick });
            }));
            captains.Items.Add(new Separator());
            for (int i = 0; i < _captains.Length; i++)
            {
                int index = i;
                captains.Items.Add(CreateItem(_captains[i], i == _captain, () =>
                {
                    _captain = index;
                    PostToWeb(new { type = "captain", index });
                }));
            }
            menu.Items.Add(captains);

            MenuItem sizes = new MenuItem { Header = "大小" };
            foreach ((string name, double width) in Sizes)
                sizes.Items.Add(CreateItem(name, width == _settings.Width, () => ChangeSettings(() => (_settings.Width, _settings.IsTiny) = (width, false))));
            menu.Items.Add(sizes);

            menu.Items.Add(CreateItem("永遠在最上層", _settings.IsTopmost, () =>
            {
                ChangeSettings(() => _settings.IsTopmost = !_settings.IsTopmost);
                ApplyLayer();
            }));
            menu.Items.Add(CreateItem("靜音", IsMuted, () => MuteRequested?.Invoke()));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateItem("隱藏方舟", false, () => HideRequested?.Invoke()));
            menu.IsOpen = true;
        }

        private static MenuItem CreateItem(string header, bool isChecked, Action click)
        {
            MenuItem item = new MenuItem { Header = header, IsChecked = isChecked };
            item.Click += (_, _) => click();
            return item;
        }
        #endregion

        #region Member Function : Web
        private void PostToWeb(object message)
        {
            if (_isWebReady)
                _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
        }

        private void PostView() => PostToWeb(new { type = "view", view = _settings.IsTiny ? "tiny" : "mini" });
        #endregion

        #region Event Function : UI
        private void Window_SourceInitialized(object? sender, EventArgs e)
        {
            // 點船不搶走正在打字的視窗，也不出現在 Alt+Tab
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() | WsExNoActivate | WsExToolWindow));
            ApplyPlace();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                await _web.EnsureCoreWebView2Async(_environment);

                CoreWebView2 core = _web.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.SetVirtualHostNameToFolderMapping(
                    WebHost, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.Deny);
                core.WebMessageReceived += Web_WebMessageReceived;
                core.Navigate($"https://{WebHost}/ark.html?pick={_randomPick}");
            }
            catch (Exception ex)
            {
                AppLog.Error("方舟啟動失敗", ex);
                MessageBox.Show($"方舟無法開啟。\n\n{ex.Message}", "AgentDesk", MessageBoxButton.OK, MessageBoxImage.Error);
                HideRequested?.Invoke();
            }
        }

        // 真的釋放網頁，隱藏時才不佔記憶體
        private void Window_Closed(object? sender, EventArgs e)
        {
            _isWebReady = false;
            _monitor.Changed -= Monitor_Changed;
            _web.Dispose();
        }

        private async void Web_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(e.WebMessageAsJson);
                JsonElement root = doc.RootElement;
                switch (root.GetProperty("type").GetString())
                {
                    case "ready":
                        _captains = root.GetProperty("captains").EnumerateArray().Select(c => c.GetString()!).ToArray();
                        _captain = root.GetProperty("captain").GetInt32();
                        _isWebReady = true;
                        PostView();
                        _monitor.Changed += Monitor_Changed;
                        await Task.Run(() => CheckQuestions(_monitor.Current));
                        break;

                    case "focus":
                        int id = root.GetProperty("id").GetInt32();
                        PostToWeb(new { type = "focused", id, error = await _switchTo(id) });
                        break;

                    case "expand":
                        ChangeSettings(() => _settings.IsTiny = false);
                        break;

                    case "shrink":
                        ChangeSettings(() => _settings.IsTiny = true);
                        break;

                    case "drag":
                        Drag();
                        break;

                    case "menu":
                        ShowMenu();
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("處理方舟訊息失敗", ex);
            }
        }
        #endregion

        #region Member Function : Native
        private const int GwlExStyle = -20;
        private const long WsExNoActivate = 0x08000000;
        private const long WsExToolWindow = 0x00000080;
        private const int WmNcLButtonDown = 0x00A1;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNull = 0;
        private const uint MonitorDefaultToNearest = 2;
        private static readonly IntPtr HtCaption = new IntPtr(2);
        private static readonly IntPtr HwndBottom = new IntPtr(1);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
        #endregion
    }
}
