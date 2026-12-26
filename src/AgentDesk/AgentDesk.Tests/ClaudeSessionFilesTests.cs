using System;
using System.IO;
using AgentDesk.Sessions;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>sessions/&lt;pid&gt;.json 是 Claude Code 的非公開格式，隨時可能增減欄位，所以要測寬鬆解析與 PID 重用的判斷。</summary>
    public sealed class ClaudeSessionFilesTests
    {
        // 2026-12-26 從真實檔案節錄
        private const string Sample = """
            {"pid":52332,"sessionId":"b21b12a7-6387-499b-8f4c-ff51dc146306","cwd":"D:\\_AI_\\Projects\\AgentDesk","startedAt":1798248325851,
             "procStart":"134427219254402245","version":"2.1.358","kind":"interactive","name":"AgentDesk","nameSource":"user",
             "updatedAt":1798255003573,"status":"busy","statusUpdatedAt":1798255003573}
            """;
        private const long ProcStart = 134427219254402245;

        #region Parse
        // 名稱、狀態與狀態起始時間都要讀到，畫面才能顯示「運作 3 分」
        [Fact]
        public void FullFile_ReadsEveryField()
        {
            ClaudeSessionFile file = ClaudeSessionFiles.Parse(Sample)!;

            Assert.Equal(52332, file.Pid);
            Assert.Equal(@"D:\_AI_\Projects\AgentDesk", file.Cwd);
            Assert.Equal("b21b12a7-6387-499b-8f4c-ff51dc146306", file.SessionId);
            Assert.Equal("AgentDesk", file.Name);
            Assert.Equal("busy", file.Status);
            Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798255003573), file.StatusSince);
            Assert.Equal(ProcStart, file.ProcStart);
        }

        // 舊版或改版後少了欄位，仍要列得出來，不能讓整個「執行中」畫面消失
        [Fact]
        public void OnlyPidAndCwd_StillParses()
        {
            ClaudeSessionFile file = ClaudeSessionFiles.Parse("""{"pid":"123","cwd":"D:\\Work","extra":{"x":1}}""")!;

            Assert.Equal(123, file.Pid);
            Assert.Equal(string.Empty, file.Name);
            Assert.Null(file.Status);
            Assert.Null(file.StatusSince);
            Assert.Null(file.ProcStart);
        }

        // 寫到一半的檔案或不認得的格式只略過這一個，不可以丟例外讓其他 session 也列不出來
        [Theory]
        [InlineData("")]
        [InlineData("{\"pid\":123,\"cwd\":\"D:\\\\Wo")]
        [InlineData("[1,2]")]
        [InlineData("{\"cwd\":\"D:\\\\Work\"}")]
        [InlineData("{\"pid\":123}")]
        [InlineData("{\"pid\":-1,\"cwd\":\"D:\\\\Work\"}")]
        public void BrokenOrIncomplete_ReturnsNull(string json)
        {
            Assert.Null(ClaudeSessionFiles.Parse(json));
        }

        // 將來新增的狀態不知道是在忙還是在等，猜錯會讓使用者漏看要回覆的 session，所以標成不明
        [Theory]
        [InlineData("busy", EmRunStatus.Busy)]
        [InlineData("idle", EmRunStatus.Idle)]
        [InlineData("shell", EmRunStatus.Busy)]      // 正在跑 shell 指令也算還沒做完
        [InlineData("waiting", EmRunStatus.Idle)]    // 停在選擇題或權限確認，最需要顯示成「等你」
        [InlineData("compacting", EmRunStatus.Unknown)]
        [InlineData(null, EmRunStatus.Unknown)]
        public void Status_OnlyKnownValuesAreTrusted(string? status, EmRunStatus expected)
        {
            Assert.Equal(expected, ClaudeSessionFiles.ToStatus(status));
        }
        #endregion

        #region Read
        // 「等你」分成 CLI 明確說在等，和只是停下來（可能做完了）；方舟靠這個決定要不要一直舉紅旗
        [Theory]
        [InlineData("waiting", true)]
        [InlineData("idle", false)]
        [InlineData("busy", false)]
        public void NeedsReply_OnlyWhenCliSaysWaiting(string status, bool expected)
        {
            string dir = Directory.CreateTempSubdirectory("AgentDeskTests-").FullName;
            try
            {
                File.WriteAllText(Path.Combine(dir, "52332.json"), Sample.Replace("\"busy\"", $"\"{status}\""));

                RunningSession session = Assert.Single(ClaudeSessionFiles.Read(dir, _ => ProcStart));

                Assert.Equal(expected, session.NeedsReply);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
        #endregion

        #region IsSameProcess
        // Claude 結束後檔案可能留著，同一個 PID 又被別的程序拿走時，不可以當成 session 還在跑
        [Fact]
        public void ProcStart_MustMatchProcessCreationTime()
        {
            ClaudeSessionFile file = ClaudeSessionFiles.Parse(Sample)!;

            Assert.True(ClaudeSessionFiles.IsSameProcess(file, ProcStart));
            Assert.False(ClaudeSessionFiles.IsSameProcess(file, ProcStart + TimeSpan.TicksPerMinute));
            Assert.False(ClaudeSessionFiles.IsSameProcess(file, null));        // 程序已經不在
        }

        // 沒有 procStart 時退而求其次：重用 PID 的程序一定比 session 晚建立
        [Fact]
        public void NoProcStart_ProcessMustExistBeforeSessionStarted()
        {
            DateTimeOffset started = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);
            ClaudeSessionFile file = new ClaudeSessionFile(1, @"D:\Work", null, string.Empty, null, null, started, null);

            Assert.True(ClaudeSessionFiles.IsSameProcess(file, started.AddSeconds(-2).ToFileTime()));
            Assert.False(ClaudeSessionFiles.IsSameProcess(file, started.AddMinutes(5).ToFileTime()));
            Assert.False(ClaudeSessionFiles.IsSameProcess(file with { StartedAt = null }, started.ToFileTime()));      // 無從判斷就不列
        }
        #endregion
    }
}
