using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentDesk.Scanning;

namespace AgentDesk.Launching
{
    /// <summary>候選路徑的來源，依列出的順序排列。</summary>
    public enum EmPathSource
    {
        Explorer,
        Clipboard,
    }

    public record PathCandidate(EmPathSource Source, string Path);

    /// <summary>「開新 session」面板的候選路徑：把剪貼簿等來源的文字轉成存在的資料夾。</summary>
    public static class PathCandidates
    {
        #region Member Function : Parse
        /// <summary>只看第一行，去掉頭尾空白與引號；是資料夾就用，是檔案就用所在的資料夾，其他回傳 null。</summary>
        public static string? ToFolder(string? text, Func<string, bool> directoryExists, Func<string, bool> fileExists)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            string line = text.Trim().Split('\r', '\n')[0].Trim();
            // 檔案總管的「複製路徑」會加上雙引號
            if (line.Length >= 2 && (line[0] == '"' || line[0] == '\'') && line[^1] == line[0])
                line = line[1..^1].Trim();

            string? path = ProjectMerger.NormalizePath(line);
            if (path == null)
                return null;
            if (directoryExists(path))
                return path;
            return fileExists(path) ? ProjectMerger.NormalizePath(Path.GetDirectoryName(path) ?? string.Empty) : null;
        }

        /// <summary>
        /// 檔案總管分頁顯示的資料夾：優先用 Folder.Self.Path，不是實體路徑時再看 LocationURL（file:///）。
        /// 「本機」「資源回收筒」等虛擬資料夾與網址都回傳 null。
        /// </summary>
        public static string? FromExplorer(ExplorerTab? tab, Func<string, bool> directoryExists)
        {
            if (tab == null)
                return null;

            string? path = string.IsNullOrWhiteSpace(tab.SelfPath) ? null : ProjectMerger.NormalizePath(tab.SelfPath);
            if (path == null && Uri.TryCreate(tab.LocationUrl, UriKind.Absolute, out Uri? url) && url.IsFile)
                path = ProjectMerger.NormalizePath(url.LocalPath);
            return path != null && directoryExists(path) ? path : null;
        }

        /// <summary>同一個資料夾只留第一個來源；路徑大小寫不同也算同一個。</summary>
        public static List<PathCandidate> Distinct(IEnumerable<PathCandidate> candidates)
        {
            return candidates.DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }
        #endregion
    }
}
