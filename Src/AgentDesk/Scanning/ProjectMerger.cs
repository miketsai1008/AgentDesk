using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AgentDesk.Scanning
{
    /// <summary>合併後的一個專案（一個工作目錄）。LastCli、LastUsed 與 Title 都來自最近的那個 session。</summary>
    public record ProjectInfo(
        string Name,
        string? Worktree,
        string Path,
        EmCli LastCli,
        DateTimeOffset LastUsed,
        string Title,
        bool IsMissing,
        IReadOnlyList<EmCli> UsedClis);

    /// <summary>把各 CLI 的 session 依工作目錄合併成專案清單，最近使用的排在最前面。</summary>
    public static class ProjectMerger
    {
        #region Define Field
        private const string WorktreesSuffix = "-worktrees";
        private const string GitSuffix = "_GIT";
        private const int MaxTitleLength = 200;
        #endregion

        #region Member Function : Merge
        public static List<ProjectInfo> Merge(IEnumerable<SessionInfo> sessions, IEnumerable<string> tempRoots, Func<string, bool> directoryExists)
        {
            List<string> roots = tempRoots.Select(NormalizePath).OfType<string>().ToList();

            return sessions
                .Select(s => (Session: s, Path: NormalizePath(s.Cwd)))
                .Where(x => x.Path != null && !roots.Any(root => IsSameOrUnder(x.Path, root)))
                .GroupBy(x => x.Path!, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var last = g.MaxBy(x => x.Session.LastUsed);
                    string path = last.Path!;
                    (string name, string? worktree) = GetDisplayName(path);
                    return new ProjectInfo(
                        name, worktree, path, last.Session.Cli, last.Session.LastUsed, ToSingleLine(last.Session.Title),
                        !directoryExists(path), g.Select(x => x.Session.Cli).Distinct().Order().ToList());
                })
                .OrderByDescending(p => p.LastUsed)
                .ToList();
        }
        #endregion

        #region Member Function : Format
        /// <summary>統一路徑寫法；不是完整的 Windows 路徑時回傳 null。</summary>
        private static string? NormalizePath(string path)
        {
            path = path.Trim().Replace('/', '\\');

            // Codex 會記成 \\?\D:\... 的延伸路徑
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                path = @"\\" + path.Substring(8);
            else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                path = path.Substring(4);

            return Path.IsPathFullyQualified(path) ? Path.TrimEndingDirectorySeparator(path) : null;
        }

        private static bool IsSameOrUnder(string path, string root)
        {
            return path.Equals(root, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>...\Foo_GIT-worktrees\feature-x 顯示成專案 Foo 的 worktree feature-x，其他用資料夾名稱。</summary>
        private static (string Name, string? Worktree) GetDisplayName(string path)
        {
            string leaf = Path.GetFileName(path);
            if (leaf.Length == 0)
                return (path, null);        // 磁碟根目錄

            string parent = Path.GetFileName(Path.GetDirectoryName(path)) ?? string.Empty;
            if (!parent.EndsWith(WorktreesSuffix, StringComparison.OrdinalIgnoreCase) || parent.Length == WorktreesSuffix.Length)
                return (leaf, null);

            string repo = parent.Substring(0, parent.Length - WorktreesSuffix.Length);
            if (repo.EndsWith(GitSuffix, StringComparison.OrdinalIgnoreCase) && repo.Length > GitSuffix.Length)
                repo = repo.Substring(0, repo.Length - GitSuffix.Length);
            return (repo, leaf);
        }

        // Codex 的標題可能是整段多行的第一則訊息
        private static string ToSingleLine(string title)
        {
            string line = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return line.Length <= MaxTitleLength ? line : line.Substring(0, MaxTitleLength) + "…";
        }
        #endregion
    }
}
