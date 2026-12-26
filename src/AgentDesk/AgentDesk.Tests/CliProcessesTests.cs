using System;
using System.Collections.Generic;
using System.Linq;
using AgentDesk.Scanning;
using AgentDesk.Sessions;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>程序清單、建立時間與執行檔路徑都用假的，測試不依賴這台機器正在跑什麼。</summary>
    public sealed class CliProcessesTests
    {
        private readonly Dictionary<int, long> _created = new Dictionary<int, long>();

        private List<int> FindMain(IReadOnlyList<ProcessEntry> all, Func<int, string?>? imagePath = null)
        {
            return CliProcesses.FindMain(all, pid => _created.TryGetValue(pid, out long t) ? t : 0, imagePath ?? (_ => @"C:\Tools\cli.exe"))
                .Select(x => x.Process.Pid).ToList();
        }

        #region FindMain
        // CLI 會開同名的子程序（沙箱、工具）；全部列出來的話，一個 session 會變成好幾列
        [Fact]
        public void ChildWithSameExe_IsNotListed()
        {
            ProcessEntry[] all =
            {
                new ProcessEntry(10, 1, "pwsh.exe"),
                new ProcessEntry(20, 10, "codex.exe"),
                new ProcessEntry(30, 20, "codex.exe"),
                new ProcessEntry(40, 10, "agy.exe"),
            };

            Assert.Equal(new[] { 20, 40 }, FindMain(all));
        }

        // Codex 桌面 App 也叫 codex.exe，但它不是終端機裡的 session，叫不到前景也沒有分頁
        [Fact]
        public void DesktopApp_IsNotListed()
        {
            ProcessEntry[] all = { new ProcessEntry(20, 10, "codex.exe") };

            Assert.Empty(FindMain(all, _ => @"C:\Program Files\WindowsApps\OpenAI.Codex_1.0\app\codex.exe"));
        }

        // 原本的父程序結束、PID 被另一個比較晚啟動的 codex 拿走時，這個 codex 其實是獨立的 session，不能被吃掉
        [Fact]
        public void ParentPidReusedByNewerSameExe_StillListed()
        {
            _created[50] = 2000;
            _created[60] = 1000;
            ProcessEntry[] all = { new ProcessEntry(50, 1, "codex.exe"), new ProcessEntry(60, 50, "codex.exe") };

            Assert.Equal(new[] { 50, 60 }, FindMain(all));
        }

        // 其他程序（包括 Claude、node）不由這裡判斷
        [Fact]
        public void OtherExes_AreIgnored()
        {
            ProcessEntry[] all = { new ProcessEntry(70, 1, "claude.exe"), new ProcessEntry(80, 1, "node.exe") };

            Assert.Empty(FindMain(all));
        }
        #endregion

        #region CodexRollouts
        // 記錄檔第一行要讀得出工作目錄與對話 ID，才能對到是哪個專案、查出標題
        [Fact]
        public void SessionMeta_ReadsCwdAndId()
        {
            Assert.Equal<(string, string)?>((@"D:\Work", "01a27a1c"), CodexRollouts.ParseMeta("""{"timestamp":"x","type":"session_meta","payload":{"id":"01a27a1c","cwd":"D:\\Work"}}"""));
        }

        // 格式不同或寫到一半時當作沒找到，狀態顯示不明，不可以丟例外
        [Theory]
        [InlineData("""{"type":"response_item","payload":{"id":"a","cwd":"D:\\Work"}}""")]
        [InlineData("""{"type":"session_meta","payload":{"id":"a"}}""")]
        [InlineData("""{"type":"session_meta","payl""")]
        public void OtherLines_ReturnNull(string line)
        {
            Assert.Null(CodexRollouts.ParseMeta(line));
        }
        #endregion
    }
}
