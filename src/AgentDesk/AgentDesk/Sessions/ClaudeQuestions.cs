using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentDesk.Scanning;

namespace AgentDesk.Sessions
{
    /// <summary>
    /// 判斷停下來的 Claude 是不是在用文字問問題：這時狀態檔只寫 idle，要看對話紀錄最後一句是不是問句。
    /// 只讀檔案尾端，不保存也不記錄內容。
    /// </summary>
    public class ClaudeQuestions
    {
        #region Define Field
        private const int TailBytes = 1024 * 1024;

        // 問號後面可以有引號、括號、粗體記號或表情符號
        private static readonly Regex _endsWithQuestion = new Regex(@"[?？][\s""'”’」』）)*_`~\p{So}\p{Sk}\p{Cs}\uFE0F\u200D]*$");

        private readonly string _projectsDir;
        private readonly object _lock = new object();
        private readonly Dictionary<string, (long Length, bool IsAsking)> _cache = new Dictionary<string, (long, bool)>();
        #endregion

        #region Constructor / Destructor
        public ClaudeQuestions(string projectsDir)
        {
            _projectsDir = projectsDir;
        }
        #endregion

        #region Member Function : Read
        /// <summary>找不到或讀不到紀錄時回傳 false。會讀檔案，不要在 UI 執行緒呼叫。</summary>
        public bool IsAsking(string sessionId)
        {
            lock (_lock)
            {
                try
                {
                    string? path = Find(sessionId);
                    if (path == null)
                        return false;

                    long length = new FileInfo(path).Length;
                    if (!_cache.TryGetValue(path, out (long Length, bool IsAsking) cached) || cached.Length != length)
                        _cache[path] = cached = (length, EndsWithQuestion(ReadLastText(path)));
                    return cached.IsAsking;
                }
                catch (IOException)
                {
                    return false;       // 剛好被刪除或鎖住，下一次再看
                }
            }
        }

        public static bool EndsWithQuestion(string? text) => text != null && _endsWithQuestion.IsMatch(text);

        private string? Find(string sessionId)
        {
            foreach (string dir in Directory.EnumerateDirectories(_projectsDir))
            {
                string path = Path.Combine(dir, sessionId + ".jsonl");
                if (File.Exists(path))
                    return path;
            }
            return null;
        }

        // 最後說話的是使用者時（例如按 Esc 中斷）回傳 null
        private static string? ReadLastText(string path)
        {
            using FileStream stream = CliFile.OpenRead(path);
            stream.Seek(-Math.Min(TailBytes, stream.Length), SeekOrigin.End);
            using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
            string[] lines = reader.ReadToEnd().Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if (!lines[i].Contains("\"assistant\"") && !lines[i].Contains("\"user\""))
                    continue;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(lines[i]);
                    JsonElement root = doc.RootElement;
                    string? type = root.TryGetProperty("type", out JsonElement value) ? value.GetString() : null;
                    bool isSubagent = root.TryGetProperty("isSidechain", out JsonElement side) && side.ValueKind == JsonValueKind.True;
                    if (type is not ("assistant" or "user") || isSubagent)
                        continue;
                    if (type == "user")
                        return null;

                    foreach (JsonElement part in root.GetProperty("message").GetProperty("content").EnumerateArray())
                    {
                        if (part.GetProperty("type").GetString() == "text")
                            return part.GetProperty("text").GetString();
                    }
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
                {
                    // 從中間開始讀，第一行可能不完整；格式改了也只是認不出問句
                }
            }
            return null;
        }
        #endregion
    }
}
