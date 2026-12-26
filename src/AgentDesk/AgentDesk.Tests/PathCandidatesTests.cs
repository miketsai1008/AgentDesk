using System;
using System.Linq;
using AgentDesk.Launching;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>資料夾與檔案是否存在用假的判斷，測試不依賴這台機器的磁碟。</summary>
    public sealed class PathCandidatesTests
    {
        private static readonly string[] _folders = { @"D:\Work\App", @"D:\Work" };
        private static readonly string[] _files = { @"D:\Work\App\README.md" };

        private static string? ToFolder(string? text) => PathCandidates.ToFolder(
            text,
            path => _folders.Contains(path, StringComparer.OrdinalIgnoreCase),
            path => _files.Contains(path, StringComparer.OrdinalIgnoreCase));

        #region ToFolder
        // 從檔案總管「複製路徑」或終端機複製時常帶引號、空白與結尾的反斜線；認不出來的話，最常見的用法就失效了
        [Theory]
        [InlineData(@"D:\Work\App")]
        [InlineData("  \"D:\\Work\\App\"  ")]
        [InlineData(@"'D:\Work\App'")]
        [InlineData(@"D:\Work\App\")]
        [InlineData(@"D:/Work/App")]
        public void CopiedFolderPath_IsRecognized(string text)
        {
            // 結尾不可以留反斜線，否則跟清單裡的同一個專案比對不到，會重複加入
            Assert.Equal(@"D:\Work\App", ToFolder(text));
        }

        // 複製的常是某個檔案，使用者要的是在它所在的專案開 session
        [Fact]
        public void CopiedFilePath_UsesItsFolder()
        {
            Assert.Equal(@"D:\Work\App", ToFolder("\"D:\\Work\\App\\README.md\""));
        }

        // 剪貼簿裡多半是無關的文字；列出不存在或相對的路徑，按 Enter 就會開在錯的地方或失敗
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("隨便一段文字")]
        [InlineData(@"D:\Work\Gone")]
        [InlineData(@"Work\App")]
        [InlineData("\"D:\\Work\\App")]
        public void TextThatIsNotAnExistingPath_GivesNothing(string? text)
        {
            Assert.Null(ToFolder(text));
        }

        // 從編輯器複製多行時，第一行是路徑就該能用；後面的行不能讓整段變成無效
        [Fact]
        public void MultilineText_OnlyFirstLineCounts()
        {
            Assert.Equal(@"D:\Work\App", ToFolder("\r\n D:\\Work\\App\r\nD:\\Work\r\n"));
            Assert.Null(ToFolder("說明文字\nD:\\Work\\App"));
        }
        #endregion

        #region FromExplorer
        private static string? FromExplorer(string? selfPath, string? locationUrl) => PathCandidates.FromExplorer(
            new ExplorerTab(new IntPtr(1), new IntPtr(2), selfPath, locationUrl),
            path => _folders.Contains(path, StringComparer.OrdinalIgnoreCase));

        // Folder.Self.Path 已經是解碼好的實體路徑，比從網址轉回來可靠（# 和 % 不會被誤判）
        [Fact]
        public void ExplorerFolder_PrefersSelfPath()
        {
            Assert.Equal(@"D:\Work\App", FromExplorer(@"D:\Work\App", "file:///D:/Other"));
        }

        // 有些項目拿不到 Folder.Self，只剩網址；網址有跳脫字元時要還原，否則比對不到清單裡的專案
        [Theory]
        [InlineData("file:///D:/Work/App")]
        [InlineData("file:///D:/Work/App/")]
        [InlineData("file:///d:/work/app")]
        public void ExplorerFolder_FallsBackToFileUrl(string url)
        {
            Assert.Equal(@"D:\Work\App", FromExplorer(null, url), StringComparer.OrdinalIgnoreCase);
        }

        // 「本機」「資源回收筒」沒有實體路徑；列出來按 Enter 只會開在錯的地方或失敗
        [Theory]
        [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "")]
        [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}", null)]
        [InlineData(null, "https://example.com/")]
        [InlineData(@"D:\Work\Gone", "file:///D:/Work/Gone")]
        [InlineData(null, null)]
        public void ExplorerVirtualOrMissingFolder_GivesNothing(string? selfPath, string? url)
        {
            Assert.Null(FromExplorer(selfPath, url));
        }

        // 讀不到檔案總管時就是 null，面板要照第一階段只列剪貼簿
        [Fact]
        public void NoExplorerTab_GivesNothing()
        {
            Assert.Null(PathCandidates.FromExplorer(null, _ => true));
        }
        #endregion

        #region Distinct
        // 檔案總管與剪貼簿常是同一個資料夾，列兩筆一模一樣的會讓人以為是不同的東西；排在前面的來源優先
        [Fact]
        public void SameFolderFromTwoSources_IsListedOnce_KeepingTheFirst()
        {
            PathCandidate first = new PathCandidate(EmPathSource.Explorer, @"D:\Work\App");

            Assert.Equal(new[] { first, new PathCandidate(EmPathSource.Clipboard, @"D:\Work") },
                PathCandidates.Distinct(new[] { first, new PathCandidate(EmPathSource.Clipboard, @"d:\work\app"), new PathCandidate(EmPathSource.Clipboard, @"D:\Work") }));
        }
        #endregion
    }
}
