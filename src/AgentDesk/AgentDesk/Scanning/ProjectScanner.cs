using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace AgentDesk.Scanning
{
    public record ScanResult(IReadOnlyList<ProjectInfo> Projects, IReadOnlyList<EmCli> FailedClis);

    /// <summary>掃描三個 CLI 並合併。一個 CLI 讀取失敗不影響其他兩個，會列在 FailedClis 讓畫面說明。</summary>
    public static class ProjectScanner
    {
        #region Member Function : Scan
        public static ScanResult Scan()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            ClaudeScanner claude = new ClaudeScanner(
                Path.Combine(home, ".claude", "projects"), Path.Combine(AppLog.AppDataDir, "claude-cache.json"));
            CodexScanner codex = new CodexScanner(Path.Combine(home, ".codex"), AppLog.AppDataDir);
            AntigravityScanner antigravity = new AntigravityScanner(Path.Combine(home, ".gemini", "antigravity-cli"), AppLog.AppDataDir);

            Stopwatch watch = Stopwatch.StartNew();
            List<SessionInfo> sessions = new List<SessionInfo>();
            List<EmCli> failedClis = new List<EmCli>();
            Run(EmCli.Claude, claude.Scan);
            Run(EmCli.Codex, codex.Scan);
            Run(EmCli.Antigravity, antigravity.Scan);

            string[] tempRoots =
            {
                Path.GetTempPath(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"),
            };
            List<ProjectInfo> projects = ProjectMerger.Merge(sessions, tempRoots, Directory.Exists);
            AppLog.Info($"掃描完成：{projects.Count(p => !p.IsTemp)} 個專案，{watch.ElapsedMilliseconds} ms（重讀 {claude.ReadFileCount} 個 Claude 記錄）");
            return new ScanResult(projects, failedClis);

            void Run(EmCli cli, Func<List<SessionInfo>> scan)
            {
                try
                {
                    sessions.AddRange(scan());
                }
                catch (Exception ex)
                {
                    AppLog.Error($"{cli} 的記錄讀取失敗", ex);
                    failedClis.Add(cli);
                }
            }
        }
        #endregion
    }
}
