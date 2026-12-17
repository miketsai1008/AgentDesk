using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AgentDesk.Scanning;
using Microsoft.Web.WebView2.Core;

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
        private const double DefaultExpandedHeight = 680;
        private const double MinExpandedHeight = 420;

        private static readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        private Task<ScanResult>? _scanTask;

        private bool _isExpanded;
        private double _compactHeight = double.PositiveInfinity;    // 網頁回報之前還不知道
        private double _expandedHeight = DefaultExpandedHeight;

        // 展開時可能為了不超出螢幕而往上移，縮回時要回到原位（螢幕像素）
        private int _compactTop;
        private int _expandedTop;
        #endregion

        #region Constructor / Destructor
        public MainWindow()
        {
            InitializeComponent();
        }
        #endregion

        #region Member Function : Layout
        private void Expand()
        {
            _isExpanded = true;
            _compactTop = GetBounds().Top;
            Place(_compactTop, _expandedHeight);
            _expandedTop = GetBounds().Top;
            MinHeight = MinExpandedHeight;      // 放在後面，否則 WPF 會先把視窗拉到最小高度，多閃一次
        }

        private void Collapse()
        {
            if (WindowState == WindowState.Normal)
                _expandedHeight = ActualHeight;
            else
                WindowState = WindowState.Normal;

            _isExpanded = false;
            MinHeight = 0;
            int top = GetBounds().Top;
            Place(top == _expandedTop ? _compactTop : top, _compactHeight);
            MinHeight = _compactHeight;
        }

        private void SetCompactHeight(double contentHeight)
        {
            double height = contentHeight + ActualHeight - WebMain.ActualHeight;    // 加上標題列與邊框
            if (Math.Abs(height - _compactHeight) < 0.5)
                return;

            _compactHeight = height;
            if (_isExpanded)
                return;
            MinHeight = 0;
            Place(GetBounds().Top, height);
            MinHeight = height;
        }

        /// <summary>一次設定位置與高度以免閃爍，並保證留在目前螢幕的工作區內。top 是螢幕像素，height 是 WPF 單位。</summary>
        private void Place(int top, double height)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeRect rect = GetBounds();
            NativeRect work = GetWorkArea();

            int newWidth = Math.Min(rect.Right - rect.Left, work.Right - work.Left);
            int newHeight = Math.Min((int)Math.Ceiling(height * VisualTreeHelper.GetDpi(this).DpiScaleY), work.Bottom - work.Top);
            int newLeft = Math.Clamp(rect.Left, work.Left, work.Right - newWidth);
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

        #region Member Function : Web
        private void PostToWeb(object message)
        {
            WebMain.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, _jsonOptions));
        }

        private async Task SendProjectsAsync()
        {
            ScanResult result = await _scanTask!;
            PostToWeb(new { Type = "projects", result.Projects, result.FailedClis });
        }
        #endregion

        #region Event Function : UI
        private void Window_SourceInitialized(object? sender, EventArgs e)
        {
            // 以展開後的高度置中，展開時才不必移動視窗
            NativeRect work = GetWorkArea();
            int expandedHeight = (int)(DefaultExpandedHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);
            Place(work.Top + Math.Max(0, (work.Bottom - work.Top - expandedHeight) / 2), Height);
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _scanTask = Task.Run(ProjectScanner.Scan);
            try
            {
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppLog.AppDataDir, "WebView2"));
                await WebMain.EnsureCoreWebView2Async(env);

                CoreWebView2 core = WebMain.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;     // 縮放後網頁回報的高度會跟視窗對不上
                core.SetVirtualHostNameToFolderMapping(
                    WebHost, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.Deny);
                core.WebMessageReceived += WebMain_WebMessageReceived;
                core.Navigate($"https://{WebHost}/index.html");
            }
            catch (Exception ex)
            {
                AppLog.Error("WebView2 啟動失敗", ex);
                MessageBox.Show(this, $"畫面元件 WebView2 無法啟動，請確認已安裝 WebView2 Runtime。\n\n{ex.Message}", "AgentDesk",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
            }
        }

        // 精簡畫面被使用者拉高或最大化時，直接展開成完整清單，不留一塊空白
        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isExpanded || e.NewSize.Height <= _compactHeight + 8)
                return;

            _isExpanded = true;
            _compactTop = _expandedTop = GetBounds().Top;
            MinHeight = MinExpandedHeight;
            PostToWeb(new { Type = "expand" });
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
                        await SendProjectsAsync();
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
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        #endregion
    }
}
