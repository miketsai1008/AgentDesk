using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgentDesk.Scanning;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>用合成的記錄驗證三個 CLI 的解析規則；格式是實際查證過的，內容是假的。</summary>
    [Collection("AppDataDir")]      // AppLog.AppDataDir 是共用的，不能和其他會改它的測試同時跑
    public sealed class ScannerTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("AgentDeskTests-").FullName;

        // 測試故意製造的錯誤不要混進使用者真正的 log
        public ScannerTests() => AppLog.AppDataDir = _root;

        public void Dispose() => Directory.Delete(_root, true);

        private string WriteFile(string relativePath, params string[] lines)
        {
            string path = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, string.Join('\n', lines));
            return path;
        }

        private void CreateDb(string relativePath, string sql)
        {
            string path = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using SqliteConnection conn = new SqliteConnection($"Data Source={path};Pooling=False");
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static ClaudeSession ParseClaude(params string[] lines)
        {
            return ClaudeScanner.Parse(new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', lines))), ClaudeSession.Empty);
        }

        private ClaudeScanner CreateClaudeScanner() => new ClaudeScanner(Path.Combine(_root, "projects"), Path.Combine(_root, "cache.json"));

        #region Claude
        // 對話中切換目錄會讓 cwd 變動；取第一個才是使用者啟動 CLI 的專案。巢狀的 cwd 是工具輸出，不能當真
        [Fact]
        public void Claude_UsesFirstTopLevelCwdAndLatestTime()
        {
            ClaudeSession session = ParseClaude(
                """{"type":"user","toolUseResult":{"cwd":"D:\\Nested"},"timestamp":"2026-01-01T00:00:00Z"}""",
                """{"type":"user","cwd":"D:\\First","timestamp":"2026-01-03T00:00:00Z"}""",
                """{"type":"user","cwd":"D:\\Second","timestamp":"2026-01-02T00:00:00Z"}""");

            Assert.Equal(@"D:\First", session.Cwd);
            Assert.Equal(new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.Zero), session.LastUsed);
        }

        // 使用者自己取的名稱優先，即使自動標題寫在後面；同一種標題以最後一次為準
        [Fact]
        public void Claude_CustomTitleWinsOverAiTitle()
        {
            string user = """{"type":"user","cwd":"D:\\A","timestamp":"2026-01-01T00:00:00Z"}""";
            string custom1 = """{"type":"custom-title","customTitle":"舊名"}""";
            string custom2 = """{"type":"custom-title","customTitle":"新名"}""";
            string ai = """{"type":"ai-title","aiTitle":"自動"}""";

            Assert.Equal("新名", ParseClaude(user, custom1, custom2, ai).Title);
            Assert.Equal("自動", ParseClaude(user, ai).Title);
            Assert.Equal("", ParseClaude(user).Title);
        }

        // CLI 正在寫入時最後一行常常只有一半，不能因此丟掉整個 session
        [Fact]
        public void Claude_BrokenLine_OnlyLosesThatLine()
        {
            ClaudeSession session = ParseClaude(
                "not json",
                """{"type":"user","cwd":"D:\\A","timestamp":"2026-01-01T00:00:00Z"}""",
                """{"type":"user","cwd":"D:\\B","timest""");

            Assert.Equal(@"D:\A", session.Cwd);
        }

        // 單行常有數 MB（例如貼圖），超過讀取緩衝區時不能被切斷
        [Fact]
        public void Claude_LineLongerThanBuffer_IsParsed()
        {
            string big = new string('x', 3_000_000);

            Assert.Equal(@"D:\A", ParseClaude($$"""{"message":"{{big}}","cwd":"D:\\A","timestamp":"2026-01-01T00:00:00Z"}""").Cwd);
        }

        // claude --continue 會跳過 SDK 建立的 session，列出來使用者也接不回去
        [Fact]
        public void Claude_SdkSessions_AreNotListed()
        {
            WriteFile(@"projects\a\1.jsonl", """{"cwd":"D:\\Sdk","entrypoint":"sdk-ts","timestamp":"2026-01-01T00:00:00Z"}""");
            WriteFile(@"projects\a\2.jsonl", """{"cwd":"D:\\Cli","entrypoint":"cli","timestamp":"2026-01-01T00:00:00Z"}""");

            SessionInfo session = Assert.Single(CreateClaudeScanner().Scan());
            Assert.Equal((@"D:\Cli", "2"), (session.Cwd, session.Id));
        }

        // 記錄有數百 MB：沒變動的檔案不該重讀，變動的檔案一定要重讀，否則清單會停在舊資料
        [Fact]
        public void Claude_OnlyChangedFilesAreReadAgain()
        {
            WriteFile(@"projects\a\1.jsonl", """{"cwd":"D:\\A","timestamp":"2026-01-01T00:00:00Z"}""");
            string changing = WriteFile(@"projects\b\2.jsonl", """{"cwd":"D:\\B","timestamp":"2026-01-01T00:00:00Z"}""");
            ClaudeScanner scanner = CreateClaudeScanner();

            scanner.Scan();
            Assert.Equal(2, scanner.ReadFileCount);

            File.AppendAllText(changing, "\n" + """{"type":"custom-title","customTitle":"改名了"}""");
            List<SessionInfo> sessions = scanner.Scan();
            Assert.Equal(1, scanner.ReadFileCount);
            Assert.Equal("改名了", sessions.Single(s => s.Cwd == @"D:\B").Title);
        }

        // 使用中的 session 可能超過 100 MB，接著讀的結果必須跟整個重讀一樣，包括上次只寫到一半的那一行
        [Fact]
        public void Claude_GrowingFile_ContinuesWhereItStopped()
        {
            string first = """{"cwd":"D:\\A","timestamp":"2026-01-01T00:00:00Z"}""" + "\n";
            string second = """{"cwd":"D:\\B","timestamp":"2026-01-02T00:00:00Z"}""" + "\n";
            string title = """{"type":"custom-title","customTitle":"名稱"}""" + "\n";
            byte[] all = Encoding.UTF8.GetBytes(first + second + title);

            ClaudeSession partial = ClaudeScanner.Parse(new MemoryStream(all, 0, first.Length + 20), ClaudeSession.Empty);
            Assert.Equal(first.Length, partial.ParsedLength);

            Assert.Equal(ClaudeScanner.Parse(new MemoryStream(all), ClaudeSession.Empty), ClaudeScanner.Parse(new MemoryStream(all), partial));
        }

        // CLI 開著檔案寫入時也要讀得到；被獨占鎖住的單一檔案只略過它自己
        [Fact]
        public void Claude_FileInUse_DoesNotBreakTheList()
        {
            string writing = WriteFile(@"projects\a\1.jsonl", """{"cwd":"D:\\Writing","timestamp":"2026-01-01T00:00:00Z"}""");
            string locked = WriteFile(@"projects\a\2.jsonl", """{"cwd":"D:\\Locked","timestamp":"2026-01-01T00:00:00Z"}""");
            using FileStream writer = new FileStream(writing, FileMode.Append, FileAccess.Write, FileShare.Read);
            using FileStream exclusive = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            Assert.Equal(@"D:\Writing", Assert.Single(CreateClaudeScanner().Scan()).Cwd);
        }

        // 格式改版時所有檔案都會讀不出來；必須報錯讓畫面說明，不能默默顯示空清單
        [Fact]
        public void Claude_NothingReadable_Throws()
        {
            WriteFile(@"projects\a\1.jsonl", """{"directory":"D:\\A"}""");

            Assert.Throws<InvalidDataException>(() => CreateClaudeScanner().Scan());
        }
        #endregion

        #region Codex
        // 封存、subagent、codex exec 與空的對話都無法用 codex resume 接續，算進來會讓「用過的 CLI」出錯
        [Fact]
        public void Codex_ListsOnlyResumableThreads_FromNewestDatabase()
        {
            const string Schema = "CREATE TABLE threads(id TEXT, cwd TEXT, name TEXT, title TEXT, recency_at INTEGER, updated_at INTEGER, archived INTEGER, source TEXT, preview TEXT);";
            CreateDb(@"codex\state_9.sqlite", Schema + @"INSERT INTO threads VALUES('a', 'D:\Old', NULL, '', 1, 1, 0, 'cli', 'x');");
            CreateDb(@"codex\state_10.sqlite", Schema + """
                INSERT INTO threads VALUES
                    ('id-Named', '\\?\D:\Named',   '名稱', '第一則訊息', 100, 999, 0, 'vscode', 'x'),
                    ('id-Unnamed', '\\?\D:\Unnamed', NULL,   '第一則訊息', 0,   200, 0, 'cli',    'x'),
                    ('id-Archived', 'D:\Archived',    NULL,   '', 1, 1, 1, 'cli',  'x'),
                    ('id-Exec', 'D:\Exec',        NULL,   '', 1, 1, 0, 'exec', 'x'),
                    ('id-Subagent', 'D:\Subagent',    NULL,   '', 1, 1, 0, '{"subagent":{}}', 'x'),
                    ('id-Empty', 'D:\Empty',       NULL,   '', 1, 1, 0, 'cli',  '');
                """);

            List<SessionInfo> sessions = new CodexScanner(Path.Combine(_root, "codex"), _root).Scan();

            // updated_at 會被 Codex 的資料遷移改掉，所以有 recency_at 就用它
            Assert.Equal(
                new[] { ("id-Named", @"\\?\D:\Named", "名稱", 100L), ("id-Unnamed", @"\\?\D:\Unnamed", "第一則訊息", 200L) },
                sessions.Select(s => (s.Id!, s.Cwd, s.Title, s.LastUsed.ToUnixTimeSeconds())));
        }

        // 資料庫改名或搬走時不能當成「沒用過 Codex」
        [Fact]
        public void Codex_SessionsWithoutDatabase_Throws()
        {
            Directory.CreateDirectory(Path.Combine(_root, "codex", "sessions"));

            Assert.Throws<FileNotFoundException>(() => new CodexScanner(Path.Combine(_root, "codex"), _root).Scan());
        }
        #endregion

        #region Antigravity
        // 工作目錄、時間、標題分散在三個檔案；對不起來的要留白，不能猜
        [Fact]
        public void Antigravity_CombinesHistoryAndConversationSummaries()
        {
            WriteFile(@"agy\history.jsonl",
                """{"display":"hi","timestamp":1000,"workspace":"D:\\A"}""",
                "壞掉的一行",
                """{"display":"hi","timestamp":2000,"workspace":"D:\\NoConversation"}""");
            WriteFile(@"agy\cache\last_conversations.json", """{"D:\\A":"id-1","D:\\Unknown":"id-x"}""");
            CreateDb(@"agy\conversation_summaries.db", """
                CREATE TABLE conversation_summaries(conversation_id TEXT, title TEXT, preview TEXT, last_modified_time DATETIME);
                INSERT INTO conversation_summaries VALUES('id-1', '', '摘要', '2026-01-01 00:00:00.1234567+00:00');
                """);

            List<SessionInfo> sessions = new AntigravityScanner(Path.Combine(_root, "agy"), _root).Scan();

            Assert.Equal(
                new[] { (@"D:\A", "", null), (@"D:\NoConversation", "", null), (@"D:\A", "摘要", (string?)"id-1") },
                sessions.Select(s => (s.Cwd, s.Title, s.Id)));
            Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), sessions[2].LastUsed, TimeSpan.FromSeconds(1));
        }
        #endregion

        // 沒安裝的 CLI 是正常情況，不該在畫面上報錯
        [Fact]
        public void CliNeverInstalled_IsNotAnError()
        {
            string missing = Path.Combine(_root, "none");

            Assert.Empty(new ClaudeScanner(missing, Path.Combine(_root, "cache.json")).Scan());
            Assert.Empty(new CodexScanner(missing, _root).Scan());
            Assert.Empty(new AntigravityScanner(missing, _root).Scan());
        }
    }
}
