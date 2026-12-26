using System;
using System.Collections.Generic;
using System.Linq;
using AgentDesk.Scanning;

namespace AgentDesk.Sessions
{
    /// <summary>從程序清單找出 Codex 與 Antigravity 的 CLI。Claude 改由它自己寫的 session 檔判斷（見 ClaudeSessionFiles）。</summary>
    public static class CliProcesses
    {
        #region Define Field
        private static readonly Dictionary<string, EmCli> _exes = new Dictionary<string, EmCli>(StringComparer.OrdinalIgnoreCase)
        {
            ["codex.exe"] = EmCli.Codex,
            ["agy.exe"] = EmCli.Antigravity,
        };
        #endregion

        #region Member Function : Find
        /// <summary>
        /// 每個執行中的 CLI 只取主程序：CLI 會開同名的子程序（沙箱、工具），父程序也是同一個 CLI 的就不算。
        /// 安裝在 \WindowsApps\ 的 codex.exe 是桌面 App，不是 CLI。
        /// getCreated 用來防 PID 重用：父程序比子程序晚建立，表示原本的父程序已經結束、PID 被別的程序拿走了。
        /// </summary>
        public static List<(ProcessEntry Process, EmCli Cli)> FindMain(IReadOnlyList<ProcessEntry> all, Func<int, long?> getCreated, Func<int, string?> getImagePath)
        {
            Dictionary<int, ProcessEntry> byPid = all.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
            List<(ProcessEntry, EmCli)> found = new List<(ProcessEntry, EmCli)>();
            foreach (ProcessEntry p in all)
            {
                if (!_exes.TryGetValue(p.Exe, out EmCli cli))
                    continue;
                if (byPid.TryGetValue(p.ParentPid, out ProcessEntry? parent) && parent.Exe.Equals(p.Exe, StringComparison.OrdinalIgnoreCase)
                    && !(getCreated(parent.Pid) > getCreated(p.Pid)))
                    continue;
                if (getImagePath(p.Pid)?.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) == true)
                    continue;
                found.Add((p, cli));
            }
            return found;
        }
        #endregion
    }
}
