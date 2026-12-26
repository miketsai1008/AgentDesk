using System;
using AgentDesk.Launching;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>只測從分頁清單挑出作用中分頁的規則；實際讀檔案總管要靠 COM，無法在測試裡跑。</summary>
    public sealed class ExplorerWindowsTests
    {
        private static readonly IntPtr _window = new IntPtr(100);
        private static readonly IntPtr _other = new IntPtr(200);

        private static ExplorerTab Tab(IntPtr window, int tab, string path) => new ExplorerTab(window, new IntPtr(tab), path, null);

        #region PickActive
        // Windows 11 同一個視窗的分頁共用視窗代碼；只看視窗會拿到第一個分頁，而不是使用者正在看的那個
        [Fact]
        public void SeveralTabs_PicksTheActiveOne()
        {
            ExplorerTab active = Tab(_window, 2, @"D:\B");

            Assert.Equal(active, ExplorerWindows.PickActive(new[] { Tab(_window, 1, @"D:\A"), active }, _window, new IntPtr(2)));
        }

        // 找不到作用中分頁（舊版 Windows 沒有分頁、或讀分頁視窗失敗）時，至少給這個視窗的路徑，不能整個沒有
        [Fact]
        public void ActiveTabNotMatched_FallsBackToFirstTabOfTheWindow()
        {
            ExplorerTab first = Tab(_window, 1, @"D:\A");

            Assert.Equal(first, ExplorerWindows.PickActive(new[] { Tab(_other, 9, @"D:\X"), first, Tab(_window, 2, @"D:\B") }, _window, new IntPtr(7)));
            Assert.Equal(first, ExplorerWindows.PickActive(new[] { first, Tab(_window, 2, @"D:\B") }, _window, IntPtr.Zero));
        }

        // 別的檔案總管視窗剛好有相同的分頁代碼也不能拿：那不是使用者剛才在用的視窗
        [Fact]
        public void TabsOfOtherWindows_AreNeverPicked()
        {
            Assert.Null(ExplorerWindows.PickActive(new[] { Tab(_other, 2, @"D:\X") }, _window, new IntPtr(2)));
        }
        #endregion
    }
}
