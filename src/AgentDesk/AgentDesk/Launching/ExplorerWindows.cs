using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AgentDesk.Launching
{
    /// <summary>檔案總管的一個分頁。Windows 11 同一個視窗的每個分頁 Window 相同、Tab 不同。</summary>
    public record ExplorerTab(IntPtr Window, IntPtr Tab, string? SelfPath, string? LocationUrl);

    /// <summary>找出使用者最近在用的檔案總管視窗，讀出它目前顯示的資料夾。</summary>
    public static class ExplorerWindows
    {
        #region Define Field
        private const string ExplorerClass = "CabinetWClass";
        private const string TabClass = "ShellTabWindowClass";
        private static readonly Guid SidTopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid IidShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");
        #endregion

        #region Member Function : Window
        public static bool IsExplorer(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;
            StringBuilder name = new StringBuilder(64);
            GetClassName(hwnd, name, name.Capacity);
            return name.ToString() == ExplorerClass;
        }

        /// <summary>EnumWindows 的順序就是 Z-order 由上到下，取第一個看得到的檔案總管；沒有就回傳 IntPtr.Zero。</summary>
        public static IntPtr FindTopmost()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || !IsExplorer(hwnd))
                    return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        // 切換分頁時作用中的會移到子視窗最上層，所以 FindWindowEx 先找到的就是它。
        // 2026-12-26 在 Windows 11 實測：沒在顯示的分頁 IsWindowVisible 也是 true，不能拿來判斷
        private static IntPtr FindActiveTab(IntPtr hwnd)
        {
            return FindWindowEx(hwnd, IntPtr.Zero, TabClass, null);
        }
        #endregion

        #region Member Function : Folder
        /// <summary>
        /// 讀出視窗目前顯示的分頁。COM 要在 STA 執行緒呼叫，所以開一條專用的；
        /// 檔案總管沒回應時最多等 timeout，逾時丟 TimeoutException，其他失敗照原樣丟出。
        /// </summary>
        public static ExplorerTab? GetActiveTab(IntPtr hwnd, TimeSpan timeout)
        {
            ExplorerTab? result = null;
            Exception? error = null;
            Thread thread = new Thread(() =>
            {
                try
                {
                    result = ReadActiveTab(hwnd);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            })
            { IsBackground = true, Name = "ExplorerWindows" };      // 逾時就丟著不管，不能擋住程式結束
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            if (!thread.Join(timeout))
                throw new TimeoutException($"檔案總管 {timeout.TotalSeconds} 秒內沒有回應");
            if (error != null)
                throw error;
            return result;
        }

        /// <summary>同一個視窗有好幾個分頁時，取分頁視窗與作用中分頁相同的；比對不到就用這個視窗的第一個。</summary>
        public static ExplorerTab? PickActive(IEnumerable<ExplorerTab> tabs, IntPtr hwnd, IntPtr activeTab)
        {
            List<ExplorerTab> mine = tabs.Where(t => t.Window == hwnd).ToList();
            return mine.FirstOrDefault(t => activeTab != IntPtr.Zero && t.Tab == activeTab) ?? mine.FirstOrDefault();
        }

        private static ExplorerTab? ReadActiveTab(IntPtr hwnd)
        {
            Type type = Type.GetTypeFromProgID("Shell.Application", true)!;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                // 每個分頁都是一個項目；其他視窗的不讀，免得多花時間
                dynamic windows = shell.Windows();
                List<ExplorerTab> tabs = new List<ExplorerTab>();
                int count = windows.Count;
                for (int i = 0; i < count; i++)
                {
                    object? entry = windows.Item(i);        // 正在關閉的視窗會是 null
                    if (entry is null)
                        continue;
                    dynamic item = entry;
                    if (new IntPtr(Convert.ToInt64(item.HWND)) != hwnd)
                        continue;
                    tabs.Add(new ExplorerTab(hwnd, GetTabWindow(item), GetSelfPath(item), (string?)item.LocationURL));
                }
                return PickActive(tabs, hwnd, tabs.Count > 1 ? FindActiveTab(hwnd) : IntPtr.Zero);
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }

        // 「本機」等虛擬資料夾沒有 Folder.Self，或拿到的是 ::{GUID}，交給 PathCandidates 判斷
        private static string? GetSelfPath(dynamic item)
        {
            try
            {
                return (string?)item.Document.Folder.Self.Path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // 分頁的視窗：IServiceProvider → SID_STopLevelBrowser → IShellBrowser → IOleWindow.GetWindow
        private static IntPtr GetTabWindow(object item)
        {
            if (item is not IComServiceProvider provider)
                return IntPtr.Zero;

            Guid service = SidTopLevelBrowser, iid = IidShellBrowser;
            if (provider.QueryService(ref service, ref iid, out IntPtr browserPtr) != 0 || browserPtr == IntPtr.Zero)
                return IntPtr.Zero;
            try
            {
                IShellBrowserWindow browser = (IShellBrowserWindow)Marshal.GetObjectForIUnknown(browserPtr);
                return browser.GetWindow(out IntPtr tab) == 0 ? tab : IntPtr.Zero;
            }
            finally
            {
                Marshal.Release(browserPtr);
            }
        }
        #endregion

        #region Member Function : Native
        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IComServiceProvider
        {
            [PreserveSig]
            int QueryService(ref Guid service, ref Guid riid, out IntPtr ppv);
        }

        // 只宣告 IShellBrowser 開頭繼承自 IOleWindow 的 GetWindow，後面的方法用不到
        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowserWindow
        {
            [PreserveSig]
            int GetWindow(out IntPtr hwnd);
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);
        #endregion
    }
}
