using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AgentDesk.Scanning
{
    /// <summary>
    /// 讀 ~/.gemini/antigravity-cli。沒有單一檔案同時記錄工作目錄、時間與標題，所以合併三處：
    /// history.jsonl（工作目錄 + 時間）、cache/last_conversations.json（工作目錄 → 最後一個對話 ID）、
    /// conversation_summaries.db（對話 ID → 時間與標題）。
    /// </summary>
    public class AntigravityScanner
    {
        #region Define Field
        // title 目前都是空的，preview 是 Antigravity 自己產生的摘要
        private const string Sql = """
            SELECT conversation_id, last_modified_time, COALESCE(NULLIF(TRIM(title), ''), preview)
            FROM conversation_summaries
            """;

        private readonly string _agyDir;
        private readonly string _workDir;
        #endregion

        #region Constructor / Destructor
        public AntigravityScanner(string agyDir, string workDir)
        {
            _agyDir = agyDir;
            _workDir = workDir;
        }
        #endregion

        #region Member Function : Scan
        public List<SessionInfo> Scan()
        {
            string historyPath = Path.Combine(_agyDir, "history.jsonl");
            string lastPath = Path.Combine(_agyDir, "cache", "last_conversations.json");
            List<SessionInfo> sessions = new List<SessionInfo>();

            if (File.Exists(historyPath))
                AddHistory(sessions, historyPath);
            if (File.Exists(lastPath))
                AddLastConversations(sessions, lastPath);

            string conversationsDir = Path.Combine(_agyDir, "conversations");
            if (sessions.Count == 0 && Directory.Exists(conversationsDir) && Directory.EnumerateFiles(conversationsDir).Any())
                throw new InvalidDataException("有 Antigravity 的對話，但讀不出任何工作目錄，格式可能變了");
            return sessions;
        }

        private static void AddHistory(List<SessionInfo> sessions, string path)
        {
            try
            {
                using StreamReader reader = new StreamReader(CliFile.OpenRead(path));
                while (reader.ReadLine() is string line)
                {
                    if (line.Length > 0)
                        AddHistoryLine(sessions, line);
                }
            }
            catch (IOException ex)
            {
                AppLog.Error($"Antigravity 的 {path} 讀取失敗", ex);
            }
        }

        private static void AddHistoryLine(List<SessionInfo> sessions, string line)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                string? workspace = doc.RootElement.GetProperty("workspace").GetString();
                long timestamp = doc.RootElement.GetProperty("timestamp").GetInt64();
                if (!string.IsNullOrEmpty(workspace))
                    sessions.Add(new SessionInfo(EmCli.Antigravity, workspace, DateTimeOffset.FromUnixTimeMilliseconds(timestamp), string.Empty, null));
            }
            catch (Exception ex)
            {
                AppLog.Error("略過 Antigravity history.jsonl 的一行", ex);
            }
        }

        private void AddLastConversations(List<SessionInfo> sessions, string path)
        {
            try
            {
                using FileStream stream = CliFile.OpenRead(path);
                Dictionary<string, string> lastByWorkspace = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;

                Dictionary<string, (DateTimeOffset Time, string Title)> summaries = new Dictionary<string, (DateTimeOffset, string)>();
                CliFile.QueryCopy(Path.Combine(_agyDir, "conversation_summaries.db"), _workDir, Sql, row =>
                    summaries[row.GetString(0)] = (DateTimeOffset.Parse(row.GetString(1), CultureInfo.InvariantCulture), row.GetString(2)));

                foreach ((string workspace, string id) in lastByWorkspace)
                {
                    if (summaries.TryGetValue(id, out (DateTimeOffset Time, string Title) summary))
                        sessions.Add(new SessionInfo(EmCli.Antigravity, workspace, summary.Time, summary.Title, id));
                }
            }
            catch (Exception ex)
            {
                // history.jsonl 仍然可用，只是少了標題
                AppLog.Error("Antigravity 的對話摘要讀取失敗", ex);
            }
        }
        #endregion
    }
}
