using System;
using System.Collections.Generic;
using System.Linq;
using AgentDesk.Sessions;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>只測對應規則；實際列視窗與 UI Automation 要有 Windows Terminal 開著，無法在測試裡跑。</summary>
    public sealed class TerminalMapperTests
    {
        private static Dictionary<int, ProcessEntry> Tree(params ProcessEntry[] entries) => entries.ToDictionary(e => e.Pid);

        private static int? FindShell(int pid, Dictionary<int, ProcessEntry> tree, Dictionary<int, long>? created = null)
        {
            return TerminalMapper.FindShell(pid, tree, p => created != null && created.TryGetValue(p, out long t) ? t : 0);
        }

        #region FindShell
        // 一般情況 claude ← pwsh ← WindowsTerminal：分頁的 shell 是 pwsh，PseudoConsoleWindow 也屬於它
        [Fact]
        public void DirectShell_IsFound()
        {
            var tree = Tree(new ProcessEntry(1, 0, "WindowsTerminal.exe"), new ProcessEntry(2, 1, "pwsh.exe"), new ProcessEntry(3, 2, "claude.exe"));

            Assert.Equal(2, FindShell(3, tree));
        }

        // 在 shell 裡又開一層（cmd、node 包裝）時，要的仍是 Windows Terminal 的直接子程序
        [Fact]
        public void NestedShells_ReturnTheOuterMost()
        {
            var tree = Tree(new ProcessEntry(1, 0, "WindowsTerminal.exe"), new ProcessEntry(2, 1, "pwsh.exe"),
                new ProcessEntry(3, 2, "cmd.exe"), new ProcessEntry(4, 3, "node.exe"), new ProcessEntry(5, 4, "codex.exe"));

            Assert.Equal(2, FindShell(5, tree));
        }

        // VS Code 等其他終端機沒有 Windows Terminal 的分頁，要標成無法叫到前景，而不是叫錯視窗
        [Fact]
        public void NotInWindowsTerminal_ReturnsNull()
        {
            var tree = Tree(new ProcessEntry(1, 0, "Code.exe"), new ProcessEntry(2, 1, "pwsh.exe"), new ProcessEntry(3, 2, "claude.exe"));

            Assert.Null(FindShell(3, tree));
        }

        // shell 已關、PID 被別的程序拿走時，父子關係是假的，不可以順著它找到不相干的 Windows Terminal
        [Fact]
        public void ParentNewerThanChild_ChainIsBroken()
        {
            var tree = Tree(new ProcessEntry(1, 0, "WindowsTerminal.exe"), new ProcessEntry(2, 1, "pwsh.exe"), new ProcessEntry(3, 2, "claude.exe"));
            var created = new Dictionary<int, long> { [1] = 100, [2] = 900, [3] = 500 };

            Assert.Null(FindShell(3, tree, created));
        }
        #endregion

        #region Locate
        // 同一個視窗的 shell 依建立順序排，就是開分頁的順序；比對分頁標題失敗時靠它
        [Fact]
        public void ShellIndex_FollowsCreationOrderWithinTheWindow()
        {
            var tree = Tree(new ProcessEntry(1, 0, "WindowsTerminal.exe"),
                new ProcessEntry(20, 1, "pwsh.exe"), new ProcessEntry(10, 1, "pwsh.exe"), new ProcessEntry(30, 1, "pwsh.exe"),
                new ProcessEntry(21, 20, "claude.exe"));
            var created = new Dictionary<int, long> { [1] = 1, [10] = 100, [20] = 200, [30] = 300, [21] = 210 };
            IntPtr window = new IntPtr(0xA), other = new IntPtr(0xB);
            var owners = new Dictionary<int, IntPtr> { [10] = window, [20] = window, [30] = other };

            TerminalTab tab = TerminalMapper.Locate(21, tree, p => created[p], owners)!;

            Assert.Equal(new TerminalTab(window, 20, 1, 2), tab);       // 另一個視窗的 shell 不算
        }
        #endregion

        #region PickTab
        // Claude 的分頁標題是「狀態符號 + 名稱」，名稱唯一時直接對到，不受拖曳重排影響
        [Fact]
        public void UniqueName_MatchesRegardlessOfOrder()
        {
            string[] tabs = { "◐ AgentDesk", "✳ MCW-VISION", "PowerShell" };

            Assert.Equal(1, TerminalMapper.PickTab(tabs, "MCW-VISION", 0, 3));
        }

        // 兩個分頁同名（同一專案開兩個 session）時，名稱分不出來，改用建立順序
        [Fact]
        public void DuplicateNames_FallBackToShellOrder()
        {
            string[] tabs = { "✳ AgentDesk", "◐ AgentDesk" };

            Assert.Equal(1, TerminalMapper.PickTab(tabs, "AgentDesk", 1, 2));
        }

        // 重名而且分頁數與 shell 數對不上（有分割窗格）時，順序不可信，至少選一個同名的分頁
        [Fact]
        public void DuplicateNamesAndOrderUnusable_PicksFirstMatch()
        {
            string[] tabs = { "PowerShell", "✳ AgentDesk", "◐ AgentDesk" };

            Assert.Equal(1, TerminalMapper.PickTab(tabs, "AgentDesk", 0, 5));
        }

        // Codex、Antigravity 沒有名稱，或 Claude 還沒改標題：只能靠順序；連順序都不可信時寧可不選，免得切到別人的分頁
        [Fact]
        public void NoNameMatch_UsesOrderOnlyWhenCountsAgree()
        {
            string[] tabs = { "PowerShell", "codex", "PowerShell" };

            Assert.Equal(2, TerminalMapper.PickTab(tabs, string.Empty, 2, 3));
            Assert.Equal(1, TerminalMapper.PickTab(tabs, "Other", 1, 3));
            Assert.Null(TerminalMapper.PickTab(tabs, string.Empty, 2, 4));
        }

        // 只有一個分頁時一定是它，即使標題被 CLI 改成別的東西
        [Fact]
        public void SingleTab_IsAlwaysPicked()
        {
            Assert.Equal(0, TerminalMapper.PickTab(new[] { "anything" }, "AgentDesk", 0, 2));
        }

        // 狀態符號會一直變（✳、◐、◑），比對時要拿掉；名稱本身開頭是字母數字時不可以被切掉
        [Theory]
        [InlineData("✳ AgentDesk", "AgentDesk")]
        [InlineData("◑ MCW-VISION", "MCW-VISION")]
        [InlineData("A Project", "A Project")]
        [InlineData("PowerShell", "PowerShell")]
        public void StripStatus_RemovesOnlyTheLeadingSymbol(string title, string expected)
        {
            Assert.Equal(expected, TerminalMapper.StripStatus(title));
        }
        #endregion
    }
}
