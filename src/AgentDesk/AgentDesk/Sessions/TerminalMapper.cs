using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentDesk.Sessions
{
    /// <summary>
    /// CLI 程序 → 分頁的 shell → Windows Terminal 視窗 → 分頁。
    /// Windows Terminal 每個分頁有一個 PseudoConsoleWindow：它的程序是該分頁的 shell（WT 的直接子程序），擁有者是所屬的 WT 視窗。
    /// </summary>
    public static class TerminalMapper
    {
        #region Define Field
        private const string TerminalExe = "WindowsTerminal.exe";
        private const string PseudoConsoleClass = "PseudoConsoleWindow";
        private const int MaxDepth = 10;
        #endregion

        #region Member Function : Process
        /// <summary>
        /// 往上找到 Windows Terminal 的直接子程序（分頁的 shell）；不在 Windows Terminal 裡回傳 null。
        /// 父程序比子程序晚建立表示 PID 已被重用，鏈在那裡就斷了。
        /// </summary>
        public static int? FindShell(int pid, IReadOnlyDictionary<int, ProcessEntry> byPid, Func<int, long?> getCreated)
        {
            int current = pid;
            for (int i = 0; i < MaxDepth; i++)
            {
                if (!byPid.TryGetValue(current, out ProcessEntry? entry) || !byPid.TryGetValue(entry.ParentPid, out ProcessEntry? parent))
                    return null;
                if (getCreated(parent.Pid) > getCreated(current))
                    return null;
                if (parent.Exe.Equals(TerminalExe, StringComparison.OrdinalIgnoreCase))
                    return current;
                current = parent.Pid;
            }
            return null;
        }

        /// <summary>
        /// 找出 CLI 所在的分頁。同一個視窗的 shell 依建立時間排序，就是開分頁的順序，
        /// 比對分頁標題失敗時拿來對分頁位置。
        /// </summary>
        public static TerminalTab? Locate(int pid, IReadOnlyDictionary<int, ProcessEntry> byPid, Func<int, long?> getCreated, IReadOnlyDictionary<int, IntPtr> consoleOwners)
        {
            int? shell = FindShell(pid, byPid, getCreated);
            if (shell == null || !consoleOwners.TryGetValue(shell.Value, out IntPtr window) || window == IntPtr.Zero)
                return null;

            List<int> siblings = consoleOwners.Where(kv => kv.Value == window).Select(kv => kv.Key)
                .OrderBy(p => getCreated(p) ?? long.MaxValue).ThenBy(p => p).ToList();
            return new TerminalTab(window, shell.Value, siblings.IndexOf(shell.Value), siblings.Count);
        }
        #endregion

        #region Member Function : Window
        /// <summary>shell 的 PID → 所屬的 Windows Terminal 視窗。</summary>
        public static Dictionary<int, IntPtr> GetConsoleOwners()
        {
            Dictionary<int, IntPtr> owners = new Dictionary<int, IntPtr>();
            StringBuilder name = new StringBuilder(64);
            EnumWindows((hwnd, _) =>
            {
                name.Clear();
                GetClassName(hwnd, name, name.Capacity);
                if (name.ToString() == PseudoConsoleClass && GetWindowThreadProcessId(hwnd, out uint pid) != 0)
                    owners[(int)pid] = GetWindow(hwnd, GwOwner);
                return true;
            }, IntPtr.Zero);
            return owners;
        }
        #endregion

        #region Member Function : Tab
        /// <summary>
        /// 從分頁標題挑出 session 的分頁，挑不出來回傳 null（只能叫出視窗）。
        /// 先用名稱比對（Claude 的分頁標題是「狀態符號 + 空格 + session 名稱」）；
        /// 沒有名稱、對不到或重名時，才用 shell 的建立順序對分頁位置，而且分頁數要和 shell 數相同（分割窗格會讓兩者對不上）。
        /// </summary>
        public static int? PickTab(IReadOnlyList<string> tabNames, string name, int shellIndex, int shellCount)
        {
            if (tabNames.Count == 1)
                return 0;

            List<int> matched = name.Length == 0 ? new List<int>()
                : Enumerable.Range(0, tabNames.Count).Where(i => StripStatus(tabNames[i]) == name).ToList();
            if (matched.Count == 1)
                return matched[0];

            bool isOrderUsable = shellCount == tabNames.Count && shellIndex >= 0 && shellIndex < tabNames.Count;
            if (isOrderUsable && (matched.Count == 0 || matched.Contains(shellIndex)))
                return shellIndex;
            return matched.Count > 0 ? matched[0] : null;       // 重名但順序對不上：至少是同名的分頁
        }

        /// <summary>拿掉 Claude 放在標題前面的狀態符號（✳ 閒置、◐ 運作中等）。</summary>
        public static string StripStatus(string title)
        {
            title = title.Trim();
            return title.Length >= 2 && title[1] == ' ' && !char.IsLetterOrDigit(title[0]) ? title.Substring(2).Trim() : title;
        }
        #endregion

        #region Member Function : Native
        private const uint GwOwner = 4;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        #endregion
    }
}
