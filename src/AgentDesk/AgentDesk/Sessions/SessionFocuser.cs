using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace AgentDesk.Sessions
{
    /// <summary>
    /// 把 session 的 Windows Terminal 分頁叫到前景：UI Automation 選分頁（最小化也能選）→ 還原 → SetForegroundWindow。
    /// 不送任何按鍵，也不附加到終端機的主控台（在那個分頁按 Ctrl+C 會連帶結束 AgentDesk）。
    /// </summary>
    public static class SessionFocuser
    {
        #region Member Function : Tab
        /// <summary>
        /// 選取 session 的分頁，認不出是哪個分頁時回傳 false。
        /// Windows Terminal 沒回應時最多等 timeout，逾時丟 TimeoutException；要在 UI 執行緒以外呼叫。
        /// </summary>
        public static bool SelectTab(TerminalTab tab, string name, TimeSpan timeout)
        {
            return RunWithTimeout(() =>
            {
                List<AutomationElement> tabs = FindTabs(tab.Window);
                int? index = TerminalMapper.PickTab(tabs.Select(t => t.Current.Name).ToList(), name, tab.ShellIndex, tab.ShellCount);
                if (index == null)
                    return false;
                ((SelectionItemPattern)tabs[index.Value].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                return true;
            }, timeout);
        }

        /// <summary>只讀分頁標題，依畫面上的順序。</summary>
        public static List<string> GetTabNames(IntPtr window, TimeSpan timeout)
        {
            return RunWithTimeout(() => FindTabs(window).Select(t => t.Current.Name).ToList(), timeout);
        }

        /// <summary>
        /// 把鍵盤焦點移到作用中分頁的終端機內容，叫出來就能直接打字；
        /// 不然 UI Automation 選分頁後焦點會停在分頁標籤上。只有作用中的分頁才有 TermControl。
        /// </summary>
        public static bool FocusTerminal(IntPtr window, TimeSpan timeout)
        {
            return RunWithTimeout(() =>
            {
                AutomationElement root = AutomationElement.FromHandle(window);
                PropertyCondition isTerminal = new PropertyCondition(AutomationElement.ClassNameProperty, "TermControl");
                AutomationElement? terminal = root.FindAll(TreeScope.Descendants, isTerminal).Cast<AutomationElement>()
                    .FirstOrDefault(e => !e.Current.IsOffscreen);
                if (terminal == null)
                    return false;
                terminal.SetFocus();
                return true;
            }, timeout);
        }

        private static List<AutomationElement> FindTabs(IntPtr window)
        {
            AutomationElement root = AutomationElement.FromHandle(window);
            PropertyCondition isTab = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
            return root.FindAll(TreeScope.Descendants, isTab).Cast<AutomationElement>().ToList();
        }

        // 比照 ExplorerWindows：開一條專用的執行緒，逾時就丟著不管
        private static T RunWithTimeout<T>(Func<T> work, TimeSpan timeout)
        {
            T result = default!;
            Exception? error = null;
            Thread thread = new Thread(() =>
            {
                try
                {
                    result = work();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            })
            { IsBackground = true, Name = "SessionFocuser" };
            thread.Start();

            if (!thread.Join(timeout))
                throw new TimeoutException($"Windows Terminal {timeout.TotalSeconds} 秒內沒有回應");
            if (error != null)
                throw error;
            return result;
        }
        #endregion

        #region Member Function : Window
        public static bool IsAlive(IntPtr window) => IsWindow(window);

        /// <summary>
        /// 叫到最前面，成功時回傳 true。由使用者在 AgentDesk 裡點擊觸發時 Windows 會允許；
        /// 不允許時至少已經從最小化還原。
        /// </summary>
        public static bool BringToFront(IntPtr window)
        {
            if (IsIconic(window))
                ShowWindow(window, SwRestore);
            SetForegroundWindow(window);
            return GetForegroundWindow() == window;
        }
        #endregion

        #region Member Function : Native
        private const int SwRestore = 9;

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        #endregion
    }
}
