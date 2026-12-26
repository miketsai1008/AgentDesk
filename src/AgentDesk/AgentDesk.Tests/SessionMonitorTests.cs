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
    }
}
