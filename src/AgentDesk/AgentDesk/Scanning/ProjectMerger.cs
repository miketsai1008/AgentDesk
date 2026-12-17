using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AgentDesk.Scanning
{
    /// <summary>
    /// 合併後的一個專案（一個工作目錄）。Sessions 是每個用過的 CLI 各自最近的 session，最近的排在最前面；
    /// 手動加入、還沒用過 CLI 的專案沒有 session。
    /// </summary>
    public record ProjectInfo(string Name, string? Worktree, string Path, bool IsMissing, IReadOnlyList<SessionInfo> Sessions)
    {
        /// <summary>在暫存目錄底下。只有手動加入的才要顯示，所以留到套用使用者設定時才過濾。</summary>
        public bool IsTemp { get; init; }

        // 以下由 ProjectStore 填入，掃描時一律是預設值
        public bool IsPinned { get; init; }
        public bool IsHidden { get; init; }
        public string? Alias { get; init; }
        public DateTimeOffset? AddedAt { get; init; }
    }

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
                .Where(x => x.Path != null)
                .GroupBy(x => x.Path!, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    string path = g.MaxBy(x => x.Session.LastUsed).Path!;
                    (string name, string? worktree) = GetDisplayName(path);
                    List<SessionInfo> latest = g.Select(x => x.Session)
                        .OrderByDescending(s => s.LastUsed)
                        .DistinctBy(s => s.Cli)
                        .Select(s => s with { Title = ToSingleLine(s.Title) })
                        .ToList();
                    return new ProjectInfo(name, worktree, path, !directoryExists(path), latest) { IsTemp = roots.Any(root => IsSameOrUnder(path, root)) };
                })
                .OrderByDescending(p => p.Sessions[0].LastUsed)
                .ToList();
        }
        #endregion

        #region Member Function : Format
        /// <summary>統一路徑寫法；不是完整的 Windows 路徑時回傳 null。</summary>
        public static string? NormalizePath(string path)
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
        public static (string Name, string? Worktree) GetDisplayName(string path)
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
