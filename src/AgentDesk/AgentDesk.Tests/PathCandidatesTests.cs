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

        #region Distinct
        // 檔案總管與剪貼簿常是同一個資料夾，列兩筆一模一樣的會讓人以為是不同的東西；排在前面的來源優先
        [Fact]
        public void SameFolderFromTwoSources_IsListedOnce_KeepingTheFirst()
        {
            PathCandidate first = new PathCandidate(EmPathSource.Clipboard, @"D:\Work\App");

            Assert.Equal(new[] { first, new PathCandidate(EmPathSource.Clipboard, @"D:\Work") },
                PathCandidates.Distinct(new[] { first, new PathCandidate(EmPathSource.Clipboard, @"d:\work\app"), new PathCandidate(EmPathSource.Clipboard, @"D:\Work") }));
        }
        #endregion
    }
}
