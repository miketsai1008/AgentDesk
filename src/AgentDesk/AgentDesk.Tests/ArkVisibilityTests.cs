using System;
using AgentDesk.Ark;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>方舟自己出現與消失的時機；錯了會在使用者工作時亂跳出來，或沒東西看還佔著桌面。</summary>
    public sealed class ArkVisibilityTests
    {
        private static readonly int[] None = Array.Empty<int>();
        private readonly ArkVisibility _ark = new ArkVisibility(true);

        private static DateTimeOffset At(double seconds) => new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.Zero).AddSeconds(seconds);

        // 開機自動執行時通常還沒有 session，不要先放一艘空船；第一個 session 出現才顯示
        [Fact]
        public void NoSessionAtStart_WaitsForTheFirstOne()
        {
            _ark.Update(None, At(0));
            _ark.Update(None, At(300));
            Assert.False(_ark.IsShown);

            _ark.Update(new[] { 1 }, At(301));
            Assert.True(_ark.IsShown);
        }

        // 關掉再重開 session，或某一輪偵測失敗，船不可以閃一下；中間回來過就要重新計時
        [Fact]
        public void ShortGap_DoesNotHide()
        {
            _ark.Update(new[] { 1, 2 }, At(0));
            _ark.Update(None, At(1));
            _ark.Update(None, At(10));
            Assert.True(_ark.IsShown);

            _ark.Update(new[] { 1 }, At(10.5));
            _ark.Update(None, At(12));
            _ark.Update(None, At(21));
            Assert.True(_ark.IsShown);
        }

        // 沒有 session 就不佔桌面，下一個 session 要再出現
        [Fact]
        public void EmptyForLong_HidesUntilNextSession()
        {
            _ark.Update(new[] { 1 }, At(0));
            _ark.Update(None, At(1));
            _ark.Update(None, At(11));
            Assert.False(_ark.IsShown);

            _ark.Update(new[] { 1 }, At(3600));
            Assert.True(_ark.IsShown);
        }

        // 使用者剛把它收起來，同一批 session 換狀態、結束一個、或漏偵測一輪都不可以又跳出來
        [Fact]
        public void HiddenByUser_KnownSessionsDoNotBringItBack()
        {
            _ark.Update(new[] { 1, 2 }, At(0));
            _ark.Toggle();

            _ark.Update(new[] { 1, 2 }, At(5));
            _ark.Update(new[] { 1 }, At(6));
            _ark.Update(None, At(7));
            _ark.Update(new[] { 1, 2 }, At(8));

            Assert.False(_ark.IsShown);
        }

        // 隱藏只管這一次：開了新的 session 就是又要開始看了
        [Fact]
        public void HiddenByUser_NewSessionBringsItBack()
        {
            _ark.Update(new[] { 1 }, At(0));
            _ark.Toggle();
            _ark.Update(new[] { 1, 2 }, At(5));

            Assert.True(_ark.IsShown);
        }

        // 全部結束後再開的第一個一定是新的，就算 Windows 剛好給了同一個 PID
        [Fact]
        public void HiddenByUser_FirstSessionAfterAllEndedBringsItBack()
        {
            _ark.Update(new[] { 1 }, At(0));
            _ark.Toggle();
            _ark.Update(None, At(5));
            _ark.Update(new[] { 1 }, At(60));

            Assert.True(_ark.IsShown);
        }

        // 不要自動顯示的人只用按鈕打開；打開之後一樣在 session 全部結束時收起來
        [Fact]
        public void AutoShowOff_OnlyOpensByHand_ButStillHidesItself()
        {
            ArkVisibility ark = new ArkVisibility(false);
            ark.Update(new[] { 1 }, At(0));
            ark.Update(new[] { 1, 2 }, At(5));
            Assert.False(ark.IsShown);

            ark.Toggle();
            ark.Update(new[] { 1, 2 }, At(6));
            ark.Update(None, At(10));
            Assert.True(ark.IsShown);

            ark.Update(None, At(20));
            Assert.False(ark.IsShown);
        }

        // 沒有 session 時按按鈕也要立刻看到船，而且不會過 10 秒就消失；有過 session 之後才照規則隱藏
        [Fact]
        public void OpenedWithoutSession_StaysUntilSessionsComeAndGo()
        {
            _ark.Update(None, At(0));
            _ark.Toggle();
            _ark.Update(None, At(300));
            Assert.True(_ark.IsShown);

            _ark.Update(new[] { 1 }, At(301));
            _ark.Update(None, At(302));
            _ark.Update(None, At(312));
            Assert.False(_ark.IsShown);
        }
    }
}
