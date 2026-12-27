using System;
using System.Linq;
using AgentDesk.Scanning;
using AgentDesk.Sessions;
using Xunit;

namespace AgentDesk.Tests
{
    public sealed class SessionMonitorTests
    {
        private static readonly DateTimeOffset _t0 = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

        private static RunningSession Session(int pid, EmRunStatus status, int minutes) =>
            new RunningSession(pid, EmCli.Claude, @"D:\Work", string.Empty, null, status, _t0.AddMinutes(minutes));

        #region Sort
        // 「執行中」畫面是用來找要回覆的 session：等你的排最前面、等最久的在最上面，按 Enter 就到最該處理的那個
        [Fact]
        public void IdleFirst_ThenBusy_ThenUnknown_OldestFirst()
        {
            RunningSession[] sessions =
            {
                Session(1, EmRunStatus.Unknown, 0),
                Session(2, EmRunStatus.Busy, 5),
                Session(3, EmRunStatus.Idle, 10),
                Session(4, EmRunStatus.Busy, 1),
                Session(5, EmRunStatus.Idle, 2),
            };

            Assert.Equal(new[] { 5, 3, 4, 2, 1 }, SessionMonitor.Sort(sessions).Select(s => s.Pid));
        }

        // 每輪都會重排；同時開始的順序若會跳動，畫面上的列會一直換位置
        [Fact]
        public void SameStatusAndSince_OrderIsStable()
        {
            RunningSession[] sessions = { Session(9, EmRunStatus.Idle, 0), Session(7, EmRunStatus.Idle, 0) };

            Assert.Equal(new[] { 7, 9 }, SessionMonitor.Sort(sessions).Select(s => s.Pid));
        }
        #endregion

        #region HasJustStopped
        // 音效是用來叫人回來看的：正在忙的停下來（做完或等回覆）就要響
        [Fact]
        public void BusyToIdle_Sounds()
        {
            Assert.True(SessionMonitor.HasJustStopped(
                new[] { Session(1, EmRunStatus.Busy, 0), Session(2, EmRunStatus.Busy, 0) },
                new[] { Session(1, EmRunStatus.Busy, 0), Session(2, EmRunStatus.Idle, 5) }));
        }

        // 停著的 session 又跳出權限或選擇題，不回覆就會卡住，也要響
        [Fact]
        public void IdleToNeedsReply_Sounds()
        {
            RunningSession idle = Session(1, EmRunStatus.Idle, 0);

            Assert.True(SessionMonitor.HasJustStopped(new[] { idle }, new[] { idle with { NeedsReply = true } }));
        }

        // 亂響會讓人想關掉：啟動時就停著的、剛開的、開始忙的、一直在等的、已經結束的都不響
        [Fact]
        public void NothingNewToLookAt_IsSilent()
        {
            RunningSession idle = Session(1, EmRunStatus.Idle, 0), busy = Session(1, EmRunStatus.Busy, 0), waiting = idle with { NeedsReply = true };

            Assert.False(SessionMonitor.HasJustStopped(Array.Empty<RunningSession>(), new[] { idle, Session(2, EmRunStatus.Idle, 0) }));
            Assert.False(SessionMonitor.HasJustStopped(new[] { idle }, new[] { busy }));
            Assert.False(SessionMonitor.HasJustStopped(new[] { waiting }, new[] { waiting with { Name = "改名" } }));
            Assert.False(SessionMonitor.HasJustStopped(new[] { waiting }, new[] { idle }));
            Assert.False(SessionMonitor.HasJustStopped(new[] { busy }, Array.Empty<RunningSession>()));
        }

        // Codex 一陣子沒寫記錄就變成狀態不明，不代表做完；思考時一直響會很煩
        [Fact]
        public void BusyToUnknown_IsSilent()
        {
            Assert.False(SessionMonitor.HasJustStopped(new[] { Session(1, EmRunStatus.Busy, 0) }, new[] { Session(1, EmRunStatus.Unknown, 0) }));
        }
        #endregion
    }
}
