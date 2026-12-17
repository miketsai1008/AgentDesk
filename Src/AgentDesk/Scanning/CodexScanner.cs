using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AgentDesk.Scanning
{
    /// <summary>
    /// 讀 ~/.codex/state_N.sqlite 的 threads 表。
    /// 不讀 session 檔：舊的會被壓成 .jsonl.zst，而且檔案時間與內容時間會被 Codex 的資料遷移改掉。
    /// </summary>
    public class CodexScanner
    {
        #region Define Field
        // 只取可以接續的對話：封存的、subagent、codex exec 與沒有任何訊息的都排除。
        // name 是 Codex 產生或使用者取的名稱；沒有時 title 是第一則訊息
        private const string Sql = """
            SELECT cwd,
                   COALESCE(NULLIF(TRIM(name), ''), title),
                   CASE WHEN recency_at > 0 THEN recency_at ELSE updated_at END,
                   id
            FROM threads
            WHERE archived = 0 AND source IN ('cli', 'vscode') AND preview <> ''
            """;

        private readonly string _codexDir;
        private readonly string _workDir;
        #endregion

        #region Constructor / Destructor
        public CodexScanner(string codexDir, string workDir)
        {
            _codexDir = codexDir;
            _workDir = workDir;
        }
        #endregion

        #region Member Function : Scan
        public List<SessionInfo> Scan()
        {
            List<SessionInfo> sessions = new List<SessionInfo>();
            if (!Directory.Exists(_codexDir))
                return sessions;        // 沒用過 Codex

            string? dbPath = Directory.EnumerateFiles(_codexDir, "state_*.sqlite").MaxBy(GetVersion);
            if (dbPath == null)
            {
                if (Directory.Exists(Path.Combine(_codexDir, "sessions")))
                    throw new FileNotFoundException("有 Codex 的 session，但找不到 state_N.sqlite，格式可能變了");
                return sessions;
            }

            CliFile.QueryCopy(dbPath, _workDir, Sql, row => sessions.Add(new SessionInfo(
                EmCli.Codex, row.GetString(0), DateTimeOffset.FromUnixTimeSeconds(row.GetInt64(2)), row.GetString(1), row.GetString(3))));
            return sessions;
        }

        private static int GetVersion(string path)
        {
            string number = Path.GetFileNameWithoutExtension(path).Substring("state_".Length);
            return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int version) ? version : -1;
        }
        #endregion
    }
}
