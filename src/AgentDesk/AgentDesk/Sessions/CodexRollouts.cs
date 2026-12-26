using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AgentDesk.Scanning;

namespace AgentDesk.Sessions
{
    /// <summary>執行中的 Codex 正在寫的記錄檔。Id 是對話 ID，用來查標題。</summary>
    public record CodexRollout(string Id, DateTime LastWriteUtc);

    /// <summary>
    /// 找出執行中的 Codex 正在寫的 ~/.codex/sessions/**/rollout-*.jsonl。Codex 沒有對外的狀態，只能看記錄檔最近有沒有寫入。
    /// 第一行是 session_meta（含 cwd 與對話 ID），解析結果依檔案快取，不必每輪重讀；壓縮過的 .jsonl.zst 是已結束的舊對話，不看。
    /// </summary>
    public class CodexRollouts
    {
        #region Define Field
        private const int MaxFirstLine = 1 << 20;       // session_meta 含整段系統提示，可能有幾十 KB

        private readonly string _sessionsDir;
        private readonly Dictionary<string, (string Cwd, string Id)> _meta = new Dictionary<string, (string Cwd, string Id)>(StringComparer.OrdinalIgnoreCase);
        #endregion

        #region Constructor / Destructor
        public CodexRollouts(string sessionsDir)
        {
            _sessionsDir = sessionsDir;
        }
        #endregion

        #region Member Function : Find
        /// <summary>這個工作目錄在 startedUtc 之後寫過、最近寫入的記錄檔；找不到回傳 null。</summary>
        public CodexRollout? Find(string cwd, DateTime startedUtc)
        {
            if (!Directory.Exists(_sessionsDir))
                return null;

            string? target = ProjectMerger.NormalizePath(cwd);
            CodexRollout? best = null;
            foreach (string path in Directory.EnumerateFiles(_sessionsDir, "rollout-*.jsonl", SearchOption.AllDirectories))
            {
                if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                    continue;
                DateTime written = File.GetLastWriteTimeUtc(path);
                if (written < startedUtc || (best != null && written <= best.LastWriteUtc))
                    continue;

                // 讀不出來的不快取：剛建立的檔案可能還沒寫完第一行
                if (!_meta.TryGetValue(path, out (string Cwd, string Id) meta))
                {
                    if (ReadMeta(path) is not { } read)
                        continue;
                    _meta[path] = meta = read;
                }
                if (string.Equals(ProjectMerger.NormalizePath(meta.Cwd), target, StringComparison.OrdinalIgnoreCase))
                    best = new CodexRollout(meta.Id, written);
            }
            return best;
        }

        private static (string Cwd, string Id)? ReadMeta(string path)
        {
            try
            {
                using FileStream stream = CliFile.OpenRead(path);
                byte[] buffer = new byte[(int)Math.Min(stream.Length, MaxFirstLine)];
                int length = stream.ReadAtLeast(buffer, buffer.Length, false);
                int newline = Array.IndexOf(buffer, (byte)'\n', 0, length);
                return ParseMeta(Encoding.UTF8.GetString(buffer, 0, newline >= 0 ? newline : length));
            }
            catch (IOException)
            {
                return null;
            }
        }

        /// <summary>{"type":"session_meta","payload":{"id":…,"cwd":…}}；不是這個格式就回傳 null。</summary>
        public static (string Cwd, string Id)? ParseMeta(string line)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String
                    || type.GetString() != "session_meta" || !root.TryGetProperty("payload", out JsonElement payload) || payload.ValueKind != JsonValueKind.Object)
                    return null;

                string? cwd = payload.TryGetProperty("cwd", out JsonElement c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                string? id = payload.TryGetProperty("id", out JsonElement i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
                return string.IsNullOrEmpty(cwd) || string.IsNullOrEmpty(id) ? null : (cwd, id);
            }
            catch (JsonException)
            {
                return null;
            }
        }
        #endregion
    }
}
