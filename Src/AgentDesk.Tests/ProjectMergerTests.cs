using System;
using System.Collections.Generic;
using System.Linq;
using AgentDesk.Scanning;
using Xunit;

namespace AgentDesk.Tests
{
    public class ProjectMergerTests
    {
        private static readonly DateTimeOffset _day1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private static readonly DateTimeOffset _day2 = _day1.AddDays(1);

        private static List<ProjectInfo> Merge(params SessionInfo[] sessions)
        {
            return ProjectMerger.Merge(sessions, new[] { @"C:\Temp\" }, path => !path.Contains("Deleted"));
        }

        // 三個 CLI 寫路徑的方式不同；沒合併的話同一個專案會出現好幾列，也不知道用過哪些 CLI
        [Fact]
        public void SameFolderWrittenDifferently_BecomesOneProjectWithAllUsedClis()
        {
            ProjectInfo project = Assert.Single(Merge(
                new SessionInfo(EmCli.Claude, @"D:\Work\App", _day1, "舊的"),
                new SessionInfo(EmCli.Codex, @"\\?\d:\work\app", _day2, "新的"),
                new SessionInfo(EmCli.Claude, "D:/Work/App/", _day1, "")));

            Assert.Equal(new[] { EmCli.Claude, EmCli.Codex }, project.UsedClis);
            // 「接續上次」要接到最近的那一個，CLI、時間、標題必須來自同一個 session
            Assert.Equal((EmCli.Codex, _day2, "新的"), (project.LastCli, project.LastUsed, project.Title));
        }

        // 排序決定哪一個專案會成為「接續上次」
        [Fact]
        public void MostRecentProjectComesFirst()
        {
            List<ProjectInfo> projects = Merge(
                new SessionInfo(EmCli.Claude, @"D:\Old", _day1, ""),
                new SessionInfo(EmCli.Claude, @"D:\New", _day2, ""));

            Assert.Equal(new[] { "New", "Old" }, projects.Select(p => p.Name));
        }

        // scratchpad 會產生大量一次性的 session，不濾掉會把真正的專案擠下去；名稱相近的正常資料夾不能被誤濾
        [Fact]
        public void TempFolders_AreHidden_ButSimilarNamesAreKept()
        {
            List<ProjectInfo> projects = Merge(
                new SessionInfo(EmCli.Claude, @"c:\temp\claude\scratchpad", _day2, ""),
                new SessionInfo(EmCli.Claude, @"C:\Temp", _day2, ""),
                new SessionInfo(EmCli.Claude, @"C:\Template", _day1, ""));

            Assert.Equal(@"C:\Template", Assert.Single(projects).Path);
        }

        // 畫面靠 IsMissing 顯示「找不到資料夾」，並避免把它當成「接續上次」
        [Fact]
        public void DeletedFolder_IsKeptAndMarkedMissing()
        {
            Assert.True(Assert.Single(Merge(new SessionInfo(EmCli.Claude, @"D:\Deleted", _day1, ""))).IsMissing);
        }

        // worktree 的資料夾名稱只有分支名，單獨顯示會看不出是哪個專案
        [Theory]
        [InlineData(@"D:\WS\Foo_GIT-worktrees\feature-x", "Foo", "feature-x")]
        [InlineData(@"D:\WS\Foo_GIT", "Foo_GIT", null)]
        [InlineData(@"D:\", @"D:\", null)]
        public void DisplayName_ShowsRepoAndWorktree(string path, string name, string? worktree)
        {
            ProjectInfo project = Assert.Single(Merge(new SessionInfo(EmCli.Claude, path, _day1, "")));

            Assert.Equal((name, worktree), (project.Name, project.Worktree));
        }
    }
}
