using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AgentDesk.Ark;
using AgentDesk.Launching;
using AgentDesk.Scanning;
using AgentDesk.Sessions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace AgentDesk
{
    /// <summary>
    /// 視窗有兩種大小：精簡（高度剛好容納網頁回報的內容）與展開（可自由調整）。
    /// 何時展開由網頁決定，這裡只負責改變視窗大小與位置。
    /// </summary>
    public partial class MainWindow : Window
    {
        #region Define Field
        // .example 是保留網域，不會真的去查 DNS
        private const string WebHost = "agentdesk.example";
        private const double DefaultExpandedWidth = 920;
        private const string DevVersion = "0.0.0-dev";     // 與 AgentDesk.csproj 的 Version 相同
        private const double DefaultExpandedHeight = 680;
        private const double MinExpandedHeight = 420;       // 比這個矮就回到精簡畫面
        private static readonly TimeSpan ExplorerTimeout = TimeSpan.FromSeconds(1);     // 檔案總管沒回應時，最多讓面板等這麼久
        private static readonly TimeSpan TerminalTimeout = TimeSpan.FromSeconds(2);     // Windows Terminal 沒回應時，切換分頁最多等這麼久

        private static readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        private readonly AppSettings _settings = AppSettings.Load();
        private readonly ProjectStore _projects = new ProjectStore(Path.Combine(AppLog.AppDataDir, "projects.json"));
        private readonly SessionMonitor _monitor = new SessionMonitor(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions"));

        private CoreWebView2Environment? _environment;      // 方舟共用同一個，才不會多開一組瀏覽器程序
        private ArkWindow? _ark;
        private readonly ArkVisibility _arkVisibility;
        private readonly DispatcherTimer _arkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };      // 方舟顯示期間，看 session 是不是都結束了
        private readonly SoundPlayer _notifySound = new SoundPlayer(Application.GetResourceStream(new Uri("notify.wav", UriKind.Relative)).Stream);
        private IReadOnlyList<RunningSession> _lastSessions = Array.Empty<RunningSession>();     // 上一次的結果，用來看誰剛停下來
        private ScanResult? _scanResult;
        private HashSet<string> _missingPaths = new HashSet<string>();      // 手動加入、但資料夾已經不在的
        private bool _isScanning;
        private bool _isWebReady;
        private bool _isPickingFolder;
        private string? _hotkeyWarning;     // 網頁準備好之後才能顯示
        private IntPtr _hotkeyExplorer;     // 按快捷鍵叫出時原本在最前面的檔案總管；收起時清掉，才不會用到很舊的

        private bool _isExpanded;
        private bool _isDragging;       // 使用者正在拖曳視窗或邊框
        private double _compactHeight = double.PositiveInfinity;    // 網頁回報之前還不知道
        private double _compactContentHeight = double.NaN;
        private double _compactWidth;
        private double _expandedWidth = DefaultExpandedWidth;
        private double _expandedHeight = DefaultExpandedHeight;

        // 展開時可能為了不超出螢幕而移動，縮回時要回到原位（螢幕像素）
        private NativeRect _compactBounds;
        private NativeRect _expandedBounds;
        #endregion

        #region Constructor / Destructor
        public MainWindow()
        {
            InitializeComponent();
            Title = $"AgentDesk {GetVersionLabel()}";
            UpdateTopmost();
            _arkVisibility = new ArkVisibility(_settings.Ark.AutoShow);
            _arkTimer.Tick += (_, _) => UpdateArk();
            _monitor.Changed += sessions => Dispatcher.BeginInvoke(() =>
            {
                PostRunning();
                UpdateArk();
                if (_ark != null && _settings.NotifySound && SessionMonitor.HasJustStopped(_lastSessions, sessions))
                    PlayNotifySound();
                _lastSessions = sessions;
            });
        }
        #endregion

        #region Member Function : Version
        // 打 tag 發佈時才會帶入版本號（見 tools/Publish-Prod.ps1），沒帶的就是開發版；+ 後面是 commit，不顯示
        private static string GetVersionLabel()
        {
            string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
            return version == DevVersion ? "開發版" : $"v{version}";
        }
        #endregion

        #region Member Function : Tray
        /// <summary>從系統匣或重複執行時叫出：回到精簡畫面並重新掃描。</summary>
        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            WebMain.Focus();
            UpdateCompactSize();    // 藏起來的期間大小可能沒跟上，叫出時重新對一次
            PostToWeb(new { Type = "reset" });
            _ = ScanAsync();
            _monitor.Start();
        }

        private void HideToTray()
        {
            WindowState = WindowState.Normal;
            Hide();
            UpdateMonitor();
            _hotkeyExplorer = IntPtr.Zero;
            PostToWeb(new { Type = "reset" });      // 趁看不見時先縮回，叫出來才不會閃一下
        }
        #endregion

        #region Member Function : Ark
        public bool IsArkShown => _ark != null;

        /// <summary>手動顯示或隱藏方舟，只管這一次；自動顯示開著時，有新的 session 會再出現。</summary>
        public void ToggleArk()
        {
            _arkVisibility.Toggle();
            ApplyArk();
        }

        private void UpdateArk()
        {
            _arkVisibility.Update(_monitor.Current.Select(s => s.Pid).ToList(), DateTimeOffset.Now);
            ApplyArk();
        }

        private void ApplyArk()
        {
            if (_environment == null)
                return;     // 剛啟動，畫面元件準備好之後會再來一次

            if (_arkVisibility.IsShown && _ark == null)
            {
                _ark = new ArkWindow(_settings.Ark, _environment, _monitor, FindTitle, SwitchToAsync) { IsMuted = IsMuted };
                _ark.SettingsChanged += SaveSettings;
                _ark.HideRequested += ToggleArk;
                _ark.MuteRequested += ToggleMute;
                _ark.Closed += Ark_Closed;
                _ark.Show();
                _arkTimer.Start();
            }
            else if (!_arkVisibility.IsShown && _ark != null)
            {
                _ark.Close();
            }
            else
            {
                return;
            }
            UpdateMonitor();
            PostSettings();     // 按鈕要反映現在的樣子
        }

        // 主視窗看不見時，方舟還要用；方舟沒顯示也不會自動顯示就停止。再開始時會立刻列一次
        private void UpdateMonitor()
        {
            if (IsVisible || _ark != null || _settings.Ark.AutoShow)
                _monitor.Start();
            else
                _monitor.Stop();
        }
        #endregion

        #region Member Function : Sound
        public bool IsMuted => !_settings.NotifySound;

        /// <summary>從系統匣或方舟的選單切換，和設定裡的勾選是同一個。</summary>
        public void ToggleMute() => SetNotifySound(IsMuted);

        private void SetNotifySound(bool isOn)
        {
            _settings.NotifySound = isOn;
            if (isOn)
                PlayNotifySound();      // 讓使用者聽一下是什麼聲音
            else
                _notifySound.Stop();    // 正在響的也停掉
            if (_ark != null)
                _ark.IsMuted = IsMuted;
            SaveSettings();
            PostSettings();
        }

        private void PlayNotifySound()
        {
            try
            {
                _notifySound.Play();
            }
            catch (Exception ex)
            {
                AppLog.Error("播放音效失敗", ex);
            }
        }
        #endregion

        #region Member Function : Hotkey
        private bool RegisterHotkey(HotkeySetting? hotkey)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(hwnd, HotkeyId);
            return hotkey == null || RegisterHotKey(hwnd, HotkeyId, hotkey.Modifiers | ModNoRepeat, hotkey.Key);
        }

        private void ChangeHotkey(HotkeySetting? hotkey)
        {
            if (RegisterHotkey(hotkey))
            {
                _settings.Hotkey = hotkey;
                SaveSettings();
            }
            else
            {
                RegisterHotkey(_settings.Hotkey);
                PostToWeb(new { Type = "error", Text = $"{hotkey!.Name} 已經被其他程式占用，沒有更改" });
            }
            PostSettings();
        }

        // 已經在最前面就收起來，其他情況（收在系統匣、被別的視窗蓋住）都叫到最前面
        private void ToggleByHotkey()
        {
            if (_isPickingFolder)
                return;     // 選資料夾的視窗還開著，主視窗不能操作

            IntPtr foreground = GetForegroundWindow();
            if (IsVisible && foreground == new WindowInteropHelper(this).Handle)
            {
                HideToTray();
            }
            else
            {
                // 叫出之後焦點就離開檔案總管了，要在這之前記下來，開新 session 的面板才知道使用者剛才在看哪個資料夾
                _hotkeyExplorer = ExplorerWindows.IsExplorer(foreground) ? foreground : IntPtr.Zero;
                ShowFromTray();
            }
        }
        #endregion

        #region Member Function : Layout
        // 展開後視窗很大，一直在最上層會擋住別的視窗，所以只有精簡畫面才維持
        private void UpdateTopmost() => Topmost = _settings.AlwaysOnTop && !_isExpanded;

        private void Expand()
        {
            _isExpanded = true;
            UpdateTopmost();
            _compactBounds = GetBounds();
            Place(_compactBounds.Left, _compactBounds.Top, _expandedWidth, _expandedHeight);
            _expandedBounds = GetBounds();
        }

        private void Collapse()
        {
            if (WindowState != WindowState.Normal)
            {
                WindowState = WindowState.Normal;
            }
            else if (ActualHeight >= MinExpandedHeight)
            {
                _expandedWidth = ActualWidth;
                _expandedHeight = ActualHeight;
            }

            _isExpanded = false;
            UpdateTopmost();
            MinHeight = 0;
            NativeRect rect = GetBounds();
            Place(
                rect.Left == _expandedBounds.Left ? _compactBounds.Left : rect.Left,
                rect.Top == _expandedBounds.Top ? _compactBounds.Top : rect.Top,
                _compactWidth, _compactHeight);
            MinHeight = _compactHeight;
        }

        // 從最大化還原，或使用者把視窗拉矮：放不下完整清單，就回到精簡畫面
        private void CollapseIfTooShort()
        {
            if (_isExpanded && !_isDragging && WindowState == WindowState.Normal && ActualHeight < MinExpandedHeight)
                PostToWeb(new { Type = "reset" });
        }

        private void SetCompactHeight(double contentHeight)
        {
            _compactContentHeight = contentHeight;
            UpdateCompactSize();
        }

        // 標題列與邊框的高度直接問視窗；WPF 的 ActualHeight 在視窗藏起來或剛改大小時可能還沒更新，算出來會少幾 px，內容被切掉
        private void UpdateCompactSize()
        {
            if (double.IsNaN(_compactContentHeight) || WindowState == WindowState.Minimized)
                return;

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            GetWindowRect(hwnd, out NativeRect window);
            GetClientRect(hwnd, out NativeRect client);
            double frame = (window.Bottom - window.Top - (client.Bottom - client.Top)) / VisualTreeHelper.GetDpi(this).DpiScaleY;
            double height = _compactContentHeight + frame;

            _compactHeight = height;
            if (_isExpanded)
                return;
            MinHeight = 0;
            NativeRect rect = GetBounds();
            Place(rect.Left, rect.Top, ActualWidth, height);
            MinHeight = height;
        }

        /// <summary>一次設定位置與大小以免閃爍，並保證留在目前螢幕的工作區內。left、top 是螢幕像素，width、height 是 WPF 單位。</summary>
        private void Place(int left, int top, double width, double height)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeRect work = GetWorkArea();
            DpiScale dpi = VisualTreeHelper.GetDpi(this);

            int newWidth = Math.Min((int)Math.Round(width * dpi.DpiScaleX), work.Right - work.Left);
            int newHeight = Math.Min((int)Math.Ceiling(height * dpi.DpiScaleY), work.Bottom - work.Top);
            int newLeft = Math.Clamp(left, work.Left, work.Right - newWidth);
            int newTop = Math.Clamp(top, work.Top, work.Bottom - newHeight);
            SetWindowPos(hwnd, IntPtr.Zero, newLeft, newTop, newWidth, newHeight, SwpNoZOrder | SwpNoActivate);
        }

        private NativeRect GetBounds()
        {
            GetWindowRect(new WindowInteropHelper(this).Handle, out NativeRect rect);
            return rect;
        }

        private NativeRect GetWorkArea()
        {
            MonitorInfo info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(this).Handle, MonitorDefaultToNearest), ref info);
            return info.Work;
        }
        #endregion

        #region Member Function : Frame
        /// <summary>標題列與邊框用網頁的背景色，看起來連成一片。保留原生視窗框，拖曳、貼齊與按鈕都照常。</summary>
        private void SetFrameColor(byte red, byte green, byte blue, bool isDark)
        {
            Background = new SolidColorBrush(Color.FromRgb(red, green, blue));      // 展開瞬間露出的底色也要一致

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int dark = isDark ? 1 : 0;      // 決定標題列按鈕是淺色還是深色
            int color = red | green << 8 | blue << 16;
            DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
            DwmSetWindowAttribute(hwnd, DwmCaptionColor, ref color, sizeof(int));
            DwmSetWindowAttribute(hwnd, DwmBorderColor, ref color, sizeof(int));
        }

        // 最小化與 X（含 Alt+F4）都攔下來直接收到系統匣；要結束程式只能從系統匣選單的「結束」
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmSysCommand && ((int)wParam & 0xFFF0) is ScMinimize or ScClose)
            {
                handled = true;
                HideToTray();
            }
            else if (msg == WmEnterSizeMove)
            {
                _isDragging = true;
            }
            else if (msg == WmExitSizeMove)
            {
                _isDragging = false;
                CollapseIfTooShort();       // 拖曳途中不縮回，放開才決定
            }
            else if (msg == WmHotkey)
            {
                handled = true;
                ToggleByHotkey();
            }
            return IntPtr.Zero;
        }
        #endregion

        #region Member Function : Web
        private void PostToWeb(object message)
        {
            if (_isWebReady)
                WebMain.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, _jsonOptions));
        }

        // 網頁用 prefers-color-scheme 判斷深淺，改這裡就會整個跟著換，標題列也會一起更新
        private void ApplyTheme()
        {
            WebMain.CoreWebView2.Profile.PreferredColorScheme = _settings.Theme switch
            {
                EmTheme.Light => CoreWebView2PreferredColorScheme.Light,
                EmTheme.Dark => CoreWebView2PreferredColorScheme.Dark,
                _ => CoreWebView2PreferredColorScheme.Auto,
            };
        }

        private void PostSettings()
        {
            PostToWeb(new { Type = "settings", _settings.MinimizeAfterLaunch, _settings.OpenInNewWindow, _settings.AlwaysOnTop, _settings.Hotkey, _settings.Theme, _settings.NotifySound, AutoShowArk = _settings.Ark.AutoShow, IsArkShown });
        }

        private async Task ScanAsync()
        {
            if (_isScanning)
                return;     // 正在跑的那一次完成後會更新畫面

            _isScanning = true;
            try
            {
                // 網路磁碟斷線時檢查資料夾會卡好幾秒，所以也放在背景
                string[] addedPaths = _projects.GetAddedPaths();
                (_scanResult, _missingPaths) = await Task.Run(() => (
                    ProjectScanner.Scan(),
                    addedPaths.Where(path => !Directory.Exists(path)).ToHashSet(StringComparer.OrdinalIgnoreCase)));
                PostProjects();
            }
            catch (Exception ex)
            {
                AppLog.Error("掃描失敗", ex);
                PostToWeb(new { Type = "error", Text = $"專案清單讀取失敗：{ex.Message}" });
            }
            finally
            {
                _isScanning = false;
            }
        }

        // 使用者的設定到這裡才套用：掃描途中按的釘選，不會被掃描開始時的舊資料蓋回去
        private void PostProjects()
        {
            if (_scanResult == null || !_isWebReady)
                return;

            PostToWeb(new { Type = "projects", Projects = _projects.Apply(_scanResult.Projects, _missingPaths), _scanResult.FailedClis });
            if (_projects.TakeWarning() is string warning)
                PostToWeb(new { Type = "error", Text = warning });
            PostRunning();      // 沒有名稱的 session 用掃描到的對話標題，清單更新後標題可能也變了
            _ark?.PostSessions();
        }

        // 路徑與專案清單用同樣的寫法，網頁才比對得到是哪個專案
        private void PostRunning()
        {
            PostToWeb(new
            {
                Type = "running",
                Sessions = _monitor.Current.Select(s => new
                {
                    Id = s.Pid,
                    s.Cli,
                    Path = ProjectMerger.NormalizePath(s.Cwd) ?? s.Cwd,
                    Title = FindTitle(s),
                    s.Status,
                    s.Since,
                    CanFocus = s.Terminal != null,
                }),
            });
        }

        /// <summary>
        /// CLI 提供的名稱優先，沒有就用掃描到的對話標題（Claude 的 AI 標題、Codex 的第一則訊息）。
        /// 掃描結果每個 CLI 只留專案最近的一個對話，所以知道 session ID 時只認同一個 ID；
        /// 不知道 ID 時（Antigravity、找不到記錄檔的 Codex）用這個專案最近的對話。
        /// </summary>
        private string FindTitle(RunningSession s)
        {
            if (s.Name.Length > 0 || _scanResult == null)
                return s.Name;

            string? path = ProjectMerger.NormalizePath(s.Cwd);
            SessionInfo? last = _scanResult.Projects
                .FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase))?.Sessions
                .FirstOrDefault(x => x.Cli == s.Cli);
            return last != null && (s.SessionId == null || last.Id == s.SessionId) ? last.Title : string.Empty;
        }

        /// <summary>變更專案設定並存檔。change 可以回傳要接著送給網頁的訊息。</summary>
        private void ChangeProjects(Func<object?> change)
        {
            object? reply = null;
            string? error = null;
            try
            {
                reply = change();
                _projects.Save();
            }
            catch (Exception ex)
            {
                AppLog.Error("專案設定儲存失敗", ex);
                error = $"專案設定沒有存起來：{ex.Message}";
            }

            PostProjects();     // 失敗也要送，畫面才會回到實際的狀態
            if (reply != null)
                PostToWeb(reply);
            if (error != null)
                PostToWeb(new { Type = "error", Text = error });
        }

        private void AddFolder()
        {
            if (_isPickingFolder || _scanResult == null)
                return;     // 連按兩下會送來兩次，不要開出兩個視窗

            _isPickingFolder = true;
            try
            {
                OpenFolderDialog dialog = new OpenFolderDialog { Title = "選擇要加入的專案資料夾" };
                bool isPicked = dialog.ShowDialog(this) == true;
                WebMain.Focus();
                if (!isPicked)
                    return;

                AddPath(dialog.FolderName);
            }
            catch (Exception ex)
            {
                AppLog.Error("加入資料夾失敗", ex);
                PostToWeb(new { Type = "error", Text = $"無法加入資料夾：{ex.Message}" });
            }
            finally
            {
                _isPickingFolder = false;
            }
        }

        /// <summary>加入專案清單，已在清單的不會重複加入；結果用 folderAdded 告訴網頁。</summary>
        private void AddPath(string path)
        {
            if (_scanResult == null)
            {
                PostToWeb(new { Type = "error", Text = "專案清單還在讀取，請稍後再試" });
                return;
            }

            ChangeProjects(() =>
            {
                EmAddResult result = _projects.Add(path, _scanResult.Projects, DateTimeOffset.Now);
                return new { Type = "folderAdded", Path = ProjectMerger.NormalizePath(path), Result = result };
            });
            _ = ScanAsync();        // 原本標示找不到、後來重新建立的資料夾，要更新狀態
        }

        // 剪貼簿只能在 UI 執行緒讀；檢查路徑放到背景，網路磁碟斷線時才不會卡住畫面
        // 檔案總管優先用快捷鍵叫出前記下的視窗，沒有就用最上層的那個
        private async Task PostCandidatesAsync()
        {
            IntPtr explorer = ExplorerWindows.IsExplorer(_hotkeyExplorer) ? _hotkeyExplorer : ExplorerWindows.FindTopmost();

            string? text = null;
            try
            {
                if (Clipboard.ContainsText())
                    text = Clipboard.GetText();
            }
            catch (Exception ex)
            {
                AppLog.Error("讀取剪貼簿失敗", ex);      // 通常是別的程式正占用剪貼簿，當作沒有
            }

            List<PathCandidate> candidates = await Task.Run(() =>
            {
                List<PathCandidate> found = new List<PathCandidate>();
                try
                {
                    string? folder = explorer == IntPtr.Zero ? null : PathCandidates.FromExplorer(ExplorerWindows.GetActiveTab(explorer, ExplorerTimeout), Directory.Exists);
                    if (folder != null)
                        found.Add(new PathCandidate(EmPathSource.Explorer, folder));
                }
                catch (Exception ex)
                {
                    AppLog.Error("讀取檔案總管的資料夾失敗", ex);      // 當作沒有，只列剪貼簿
                }

                string? clipboard = PathCandidates.ToFolder(text, Directory.Exists, File.Exists);
                if (clipboard != null)
                    found.Add(new PathCandidate(EmPathSource.Clipboard, clipboard));
                return PathCandidates.Distinct(found);
            });
            PostToWeb(new { Type = "candidates", Candidates = candidates });
        }

        private async Task LaunchAsync(JsonElement message)
        {
            LaunchMessage request = message.Deserialize<LaunchMessage>(_jsonOptions)!;
            try
            {
                AllowSetForegroundWindow(AnyProcess);       // 讓終端機可以跳到最前面
                await CliLauncher.LaunchAsync(request.Cli, request.Action, request.Path, request.SessionId, _settings.OpenInNewWindow);
            }
            catch (Exception ex)
            {
                AppLog.Error($"啟動 {request.Cli} 失敗", ex);
                PostToWeb(new { Type = "launched", Error = $"無法啟動：{ex.Message}" });
                return;
            }

            PostToWeb(new { Type = "launched" });
            if (_settings.MinimizeAfterLaunch)
                HideToTray();
        }

        // 成功後比照啟動 CLI，依設定收到系統匣
        private async Task FocusSessionAsync(int pid)
        {
            string? error = await SwitchToAsync(pid);
            PostToWeb(new { Type = "focused", Error = error });
            if (error == null && _settings.MinimizeAfterLaunch)
                HideToTray();
        }

        /// <summary>
        /// 切到 session 的終端機分頁，成功時回傳 null，失敗時回傳要顯示的原因。
        /// 選分頁在背景做（Windows Terminal 沒回應時才不會卡住畫面），叫到前景要在使用者點擊的這條執行緒上做。
        /// </summary>
        private async Task<string?> SwitchToAsync(int pid)
        {
            RunningSession? session = _monitor.Current.FirstOrDefault(s => s.Pid == pid);
            TerminalTab? tab = session?.Terminal;
            string? error = session == null ? "這個 session 已經結束了"
                : tab == null ? "這個 session 不是在 Windows Terminal 裡執行，無法切換過去"
                : !SessionFocuser.IsAlive(tab.Window) ? "找不到這個 session 的 Windows Terminal 視窗，可能剛關掉"
                : null;

            if (error == null)
            {
                bool isTabSelected = false;
                try
                {
                    isTabSelected = await Task.Run(() => SessionFocuser.SelectTab(tab!, session!.Name, TerminalTimeout));
                }
                catch (Exception ex)
                {
                    AppLog.Error("切換 Windows Terminal 的分頁失敗", ex);
                }

                if (!SessionFocuser.BringToFront(tab!.Window))
                    error = "Windows 不允許把終端機切到最前面，請從工作列切過去";
                else if (!isTabSelected)
                    error = "已叫出 Windows Terminal，但認不出是哪個分頁，請自己切換";

                if (error == null)
                {
                    try
                    {
                        await Task.Run(() => SessionFocuser.FocusTerminal(tab.Window, TerminalTimeout));
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("把焦點移到終端機內容失敗", ex);      // 分頁已經切過去了，焦點停在分頁標籤上也還能用
                    }
                }
            }

            return error;
        }

        private void OpenFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                    throw new DirectoryNotFoundException($"找不到資料夾 {path}");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                AppLog.Error("開啟資料夾失敗", ex);
                PostToWeb(new { Type = "error", Text = $"無法開啟：{ex.Message}" });
            }
        }

        private void SaveSettings()
        {
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                AppLog.Error("設定儲存失敗", ex);
                PostToWeb(new { Type = "error", Text = $"設定沒有存起來，重開後會還原：{ex.Message}" });
            }
        }

        private record LaunchMessage(EmCli Cli, EmLaunchAction Action, string Path, string? SessionId);

        /// <summary>網頁只送有改的項目，沒送的是 null。</summary>
        private record ProjectMessage(string Path, bool? IsPinned, bool? IsHidden, string? Alias);
        #endregion

        #region Event Function : UI
        private void Window_SourceInitialized(object? sender, EventArgs e)
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(WndProc);
            if (!RegisterHotkey(_settings.Hotkey))
                _hotkeyWarning = $"叫出視窗的快捷鍵 {_settings.Hotkey!.Name} 被其他程式占用，目前不能用。可以到設定裡換一組";

            // 以展開後的高度置中，展開時才不必移動視窗
            NativeRect work = GetWorkArea();
            int expandedHeight = (int)(DefaultExpandedHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);
            Place(GetBounds().Left, work.Top + Math.Max(0, (work.Bottom - work.Top - expandedHeight) / 2), Width, Height);
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _ = ScanAsync();
            _monitor.Start();
            try
            {
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppLog.AppDataDir, "WebView2"));
                await WebMain.EnsureCoreWebView2Async(environment);

                CoreWebView2 core = WebMain.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;     // 縮放後網頁回報的高度會跟視窗對不上
                ApplyTheme();
                core.SetVirtualHostNameToFolderMapping(
                    WebHost, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.Deny);
                core.WebMessageReceived += WebMain_WebMessageReceived;
                core.Navigate($"https://{WebHost}/index.html");

                _environment = environment;
                UpdateArk();
            }
            catch (Exception ex)
            {
                AppLog.Error("WebView2 啟動失敗", ex);
                MessageBox.Show(this, $"畫面元件 WebView2 無法啟動，請確認已安裝 WebView2 Runtime。\n\n{ex.Message}", "AgentDesk",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
            }
        }

        // 結束程式時方舟跟著關
        private void Window_Closed(object? sender, EventArgs e)
        {
            _isWebReady = false;
            _ark?.Close();
            _monitor.Stop();
        }

        private void Ark_Closed(object? sender, EventArgs e)
        {
            _ark = null;
            _arkTimer.Stop();
        }

        // 精簡畫面被使用者拉高或最大化時，直接展開成完整清單，不留一塊空白
        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isExpanded)
            {
                CollapseIfTooShort();
                return;
            }
            if (e.NewSize.Height <= _compactHeight + 8)
            {
                _compactWidth = e.NewSize.Width;
                return;
            }

            _isExpanded = true;
            UpdateTopmost();
            _compactBounds = _expandedBounds = GetBounds();
            PostToWeb(new { Type = "expand" });
        }

        // 最小化不一定經過標題列按鈕（例如 Win+↓），一樣收到系統匣
        private void Window_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized)
                Dispatcher.BeginInvoke(HideToTray);
        }

        private async void WebMain_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(e.WebMessageAsJson);
                switch (doc.RootElement.GetProperty("type").GetString())
                {
                    case "ready":
                        // 鍵盤焦點要進到網頁，開啟後才能直接打字搜尋或按 Enter
                        WebMain.Focus();
                        _isWebReady = true;
                        PostSettings();
                        PostProjects();
                        if (_hotkeyWarning != null)
                            PostToWeb(new { Type = "error", Text = _hotkeyWarning });
                        _hotkeyWarning = null;
                        break;

                    case "theme":
                        JsonElement rgb = doc.RootElement.GetProperty("background");
                        SetFrameColor(rgb[0].GetByte(), rgb[1].GetByte(), rgb[2].GetByte(), doc.RootElement.GetProperty("isDark").GetBoolean());
                        break;

                    case "launch":
                        await LaunchAsync(doc.RootElement);
                        break;

                    case "focusSession":
                        await FocusSessionAsync(doc.RootElement.GetProperty("id").GetInt32());
                        break;

                    case "openFolder":
                        OpenFolder(doc.RootElement.GetProperty("path").GetString()!);
                        break;

                    case "changeProject":
                        ProjectMessage m = doc.RootElement.Deserialize<ProjectMessage>(_jsonOptions)!;
                        ChangeProjects(() =>
                        {
                            _projects.Update(m.Path, m.IsPinned, m.IsHidden, m.Alias);
                            return null;
                        });
                        break;

                    case "addFolder":
                        // WebView2 的事件處理中不能開對話框（會擋住它後續的事件），所以等這個事件結束再開
                        _ = Dispatcher.BeginInvoke(AddFolder);
                        break;

                    case "getCandidates":
                        await PostCandidatesAsync();
                        break;

                    case "addPath":
                        AddPath(doc.RootElement.GetProperty("path").GetString()!);
                        break;

                    case "minimizeAfterLaunch":
                        _settings.MinimizeAfterLaunch = doc.RootElement.GetProperty("value").GetBoolean();
                        SaveSettings();
                        break;

                    case "openInNewWindow":
                        _settings.OpenInNewWindow = doc.RootElement.GetProperty("value").GetBoolean();
                        SaveSettings();
                        break;

                    case "alwaysOnTop":
                        _settings.AlwaysOnTop = doc.RootElement.GetProperty("value").GetBoolean();
                        UpdateTopmost();
                        SaveSettings();
                        break;

                    case "changeTheme":
                        _settings.Theme = doc.RootElement.GetProperty("value").Deserialize<EmTheme>(_jsonOptions);
                        ApplyTheme();
                        SaveSettings();
                        PostSettings();
                        break;

                    case "autoShowArk":
                        _settings.Ark.AutoShow = _arkVisibility.IsAutoShow = doc.RootElement.GetProperty("value").GetBoolean();
                        UpdateArk();
                        SaveSettings();
                        break;

                    case "notifySound":
                        SetNotifySound(doc.RootElement.GetProperty("value").GetBoolean());
                        break;

                    case "toggleArk":
                        ToggleArk();
                        break;

                    case "hide":
                        HideToTray();
                        break;

                    case "recordHotkey":
                        // 設定時先停用，否則按到目前這組會把視窗收起來；取消時恢復
                        RegisterHotkey(doc.RootElement.GetProperty("value").GetBoolean() ? null : _settings.Hotkey);
                        break;

                    case "changeHotkey":
                        ChangeHotkey(doc.RootElement.GetProperty("hotkey").Deserialize<HotkeySetting?>(_jsonOptions));
                        break;

                    case "compactHeight":
                        SetCompactHeight(doc.RootElement.GetProperty("height").GetDouble());
                        break;

                    case "expanded":
                        bool isExpanded = doc.RootElement.GetProperty("value").GetBoolean();
                        if (isExpanded && !_isExpanded)
                            Expand();
                        else if (!isExpanded && _isExpanded)
                            Collapse();
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("處理網頁訊息失敗", ex);
                MessageBox.Show(this, $"畫面無法更新。\n\n{ex.Message}", "AgentDesk", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Member Function : Native
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;
        private const int AnyProcess = -1;
        private const int HotkeyId = 1;
        private const uint ModNoRepeat = 0x4000;
        private const int WmHotkey = 0x0312;
        private const int WmSysCommand = 0x0112;
        private const int WmEnterSizeMove = 0x0231;
        private const int WmExitSizeMove = 0x0232;
        private const int ScMinimize = 0xF020;
        private const int ScClose = 0xF060;
        private const int DwmUseImmersiveDarkMode = 20;
        private const int DwmBorderColor = 34;
        private const int DwmCaptionColor = 35;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        #endregion
    }
}
