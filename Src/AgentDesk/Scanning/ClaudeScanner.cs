using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AgentDesk.Scanning
{
    /// <summary>
    /// 一個 Claude session 檔到目前為止的解析結果。IsInteractive 為 false 表示由 Agent SDK 或 claude -p 建立。
    /// ParsedLength 是已讀完的完整行的長度，檔案變長時從這裡接著讀。
    /// </summary>
    public record ClaudeSession(string? Cwd, DateTimeOffset LastUsed, string CustomTitle, string AiTitle, bool IsInteractive, long ParsedLength)
    {
        public static readonly ClaudeSession Empty = new ClaudeSession(null, DateTimeOffset.MinValue, string.Empty, string.Empty, true, 0);

        // 使用者自己取的名稱優先
        public string Title => CustomTitle.Length > 0 ? CustomTitle : AiTitle;

        public bool IsValid => Cwd != null && LastUsed > DateTimeOffset.MinValue;
    }

    /// <summary>
    /// 讀 ~/.claude/projects/*/*.jsonl，一個檔案是一個 session。
    /// 記錄有數百 MB，所以解析結果會快取，只重讀大小或修改時間變了的檔案；
    /// 使用中的 session 可能超過 100 MB 而且一直變長，這時只讀新增的部分。
    /// </summary>
    public class ClaudeScanner
    {
        #region Define Field
        // 解析規則改變時要加 1，舊快取才會作廢
        private const int CacheVersion = 2;

        private readonly string _projectsDir;
        private readonly string _cachePath;
        #endregion

        #region Define Property
        /// <summary>最近一次掃描實際重讀的檔案數。</summary>
        public int ReadFileCount { get; private set; }
        #endregion

        #region Constructor / Destructor
        public ClaudeScanner(string projectsDir, string cachePath)
        {
            _projectsDir = projectsDir;
            _cachePath = cachePath;
        }
        #endregion

        #region Member Function : Scan
        public List<SessionInfo> Scan()
        {
            ReadFileCount = 0;
            if (!Directory.Exists(_projectsDir))
                return new List<SessionInfo>();     // 沒用過 Claude

            // 只看專案資料夾的第一層：更深的是 subagent 記錄，不是使用者的 session
            List<string> paths = Directory.EnumerateDirectories(_projectsDir)
                .SelectMany(dir => Directory.EnumerateFiles(dir, "*.jsonl"))
                .ToList();

            Dictionary<string, FileEntry> cache = LoadCache();
            ConcurrentDictionary<string, FileEntry> entries = new ConcurrentDictionary<string, FileEntry>();
            int readCount = 0;
            Parallel.ForEach(paths, path =>
            {
                try
                {
                    // 先記下大小與時間再讀，讀的途中又被寫入的話，下次掃描才會發現
                    FileInfo info = new FileInfo(path);
                    long size = info.Length;
                    long modified = info.LastWriteTimeUtc.Ticks;
                    if (!cache.TryGetValue(path, out FileEntry? entry) || entry.Size != size || entry.Modified != modified)
                    {
                        Interlocked.Increment(ref readCount);
                        ClaudeSession previous = entry != null && size > entry.Size ? entry.Session : ClaudeSession.Empty;
                        using FileStream stream = CliFile.OpenRead(path);
                        entry = new FileEntry(size, modified, Parse(stream, previous));
                    }
                    entries[path] = entry;
                }
                catch (Exception ex)
                {
                    AppLog.Error($"略過 Claude 記錄 {path}", ex);
                }
            });
            ReadFileCount = readCount;

            if (paths.Count > 0 && entries.Values.All(e => !e.Session.IsValid))
                throw new InvalidDataException($"{paths.Count} 個 Claude 記錄都讀不出工作目錄，格式可能變了");

            if (readCount > 0 || entries.Count != cache.Count)
                SaveCache(entries);

            // claude --continue 與歷史對話都會跳過非互動的 session，列出來也無法接續
            return entries
                .Where(e => e.Value.Session.IsValid && e.Value.Session.IsInteractive)
                .Select(e => new SessionInfo(EmCli.Claude, e.Value.Session.Cwd!, e.Value.Session.LastUsed, e.Value.Session.Title,
                    Path.GetFileNameWithoutExtension(e.Key)))     // 檔名就是 session ID
                .ToList();
        }
        #endregion

        #region Member Function : Parse
        /// <summary>從 previous 停下的地方接著解析；第一次解析時傳 ClaudeSession.Empty。</summary>
        public static ClaudeSession Parse(Stream stream, ClaudeSession previous)
        {
            (string? cwd, DateTimeOffset lastUsed, string customTitle, string aiTitle, bool isInteractive, long parsedLength) = previous;
            stream.Position = parsedLength;

            byte[] buffer = new byte[1 << 20];
            int length = 0;
            while (true)
            {
                int read = stream.Read(buffer, length, buffer.Length - length);
                length += read;

                int start = 0;
                int newline;
                while ((newline = buffer.AsSpan(start, length - start).IndexOf((byte)'\n')) >= 0)
                {
                    ParseLine(buffer.AsSpan(start, newline));
                    start += newline + 1;
                }
                parsedLength += start;

                if (read == 0)
                {
                    // 沒有換行的最後一行可能還沒寫完，不算進 parsedLength，下次會重讀
                    ParseLine(buffer.AsSpan(start, length - start));
                    break;
                }

                Buffer.BlockCopy(buffer, start, buffer, 0, length - start);
                length -= start;
                if (length == buffer.Length)
                    Array.Resize(ref buffer, buffer.Length * 2);
            }

            return new ClaudeSession(cwd, lastUsed, customTitle, aiTitle, isInteractive, parsedLength);

            void ParseLine(ReadOnlySpan<byte> line)
            {
                try
                {
                    Utf8JsonReader reader = new Utf8JsonReader(line);
                    if (line.IsEmpty || !reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                        return;

                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        // 只看最外層欄位，工具輸出裡同名的欄位不算
                        bool isCwd = cwd == null && reader.ValueTextEquals("cwd"u8);
                        bool isTimestamp = reader.ValueTextEquals("timestamp"u8);
                        bool isCustomTitle = reader.ValueTextEquals("customTitle"u8);
                        bool isAiTitle = reader.ValueTextEquals("aiTitle"u8);
                        bool isEntrypoint = reader.ValueTextEquals("entrypoint"u8);
                        reader.Read();

                        if (reader.TokenType != JsonTokenType.String)
                            reader.Skip();
                        else if (isCwd)
                            cwd = reader.GetString();
                        else if (isTimestamp && reader.TryGetDateTimeOffset(out DateTimeOffset time) && time > lastUsed)
                            lastUsed = time;
                        else if (isCustomTitle)
                            customTitle = reader.GetString()!.Trim();
                        else if (isAiTitle)
                            aiTitle = reader.GetString()!.Trim();
                        else if (isEntrypoint && reader.ValueSpan.StartsWith("sdk"u8))
                            isInteractive = false;
                    }
                }
                catch (JsonException)
                {
                    // CLI 還沒寫完的最後一行，或當機留下的壞行：只丟這一行，其他行照用。
                    // 所有檔案都讀不出來時由 Scan 回報
                }
            }
        }
        #endregion

        #region Member Function : Cache
        private Dictionary<string, FileEntry> LoadCache()
        {
            try
            {
                if (File.Exists(_cachePath))
                {
                    CacheFile? cache = JsonSerializer.Deserialize<CacheFile>(File.ReadAllBytes(_cachePath));
                    if (cache?.Version == CacheVersion && cache.Files != null)
                        return cache.Files;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("快取讀取失敗，改為全部重掃", ex);
            }
            return new Dictionary<string, FileEntry>();
        }

        private void SaveCache(IDictionary<string, FileEntry> entries)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
                string temp = _cachePath + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new CacheFile(CacheVersion, new Dictionary<string, FileEntry>(entries))));
                File.Move(temp, _cachePath, true);
            }
            catch (Exception ex)
            {
                AppLog.Error("快取寫入失敗，下次會重新掃描", ex);
            }
        }

        private record CacheFile(int Version, Dictionary<string, FileEntry> Files);

        private record FileEntry(long Size, long Modified, ClaudeSession Session);
        #endregion
    }
}
