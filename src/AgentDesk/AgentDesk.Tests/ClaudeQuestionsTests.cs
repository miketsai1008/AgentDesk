using System;
using System.IO;
using AgentDesk.Sessions;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>Claude 用文字問問題時狀態檔只寫 idle，只能從對話紀錄猜；猜錯會漏掉要回覆的，或做完了還一直舉旗。</summary>
    public sealed class ClaudeQuestionsTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("AgentDeskTests-").FullName;
        private readonly ClaudeQuestions _questions;

        public ClaudeQuestionsTests()
        {
            Directory.CreateDirectory(Path.Combine(_root, "D--Work"));
            _questions = new ClaudeQuestions(_root);
        }

        public void Dispose() => Directory.Delete(_root, true);

        private void Write(params string[] lines) => File.WriteAllText(Path.Combine(_root, "D--Work", "s1.jsonl"), string.Join("\n", lines));

        private static string Said(string text) => $$$"""{"type":"assistant","message":{"content":[{"type":"text","text":"{{{text}}}"}]}}""";

        #region EndsWithQuestion
        // 問號後面常有引號、粗體或表情符號；問號在句子中間（自問自答、網址）則不是在等使用者
        [Theory]
        [InlineData("要開始嗎？", true)]
        [InlineData("**要換 A 嗎？** 🙂", true)]
        [InlineData("OK to go? \n", true)]
        [InlineData("（要不要繼續？）", true)]
        [InlineData("做完了。", false)]
        [InlineData("為什麼？因為比較快。", false)]
        [InlineData("看 a?b=1 就好", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Question_IsJudgedByTheEnd(string? text, bool expected)
        {
            Assert.Equal(expected, ClaudeQuestions.EndsWithQuestion(text));
        }
        #endregion

        #region IsAsking
        // Claude 會在最後一句話後面再寫入標題、統計等記錄，不能只看最後一行
        [Fact]
        public void TrailingRecords_AreSkipped()
        {
            Write(Said("要開始嗎？"), """{"type":"system","subtype":"turn_duration"}""", """{"type":"ai-title","aiTitle":"x"}""");

            Assert.True(_questions.IsAsking("s1"));
        }

        // 按 Esc 中斷後 Claude 也是閒置，但最後說話的是使用者，不是 Claude 在問
        [Fact]
        public void UserSpokeLast_IsNotAsking()
        {
            Write(Said("要開始嗎？"), """{"type":"user","message":{"content":"[Request interrupted by user]"}}""");

            Assert.False(_questions.IsAsking("s1"));
        }

        // 子代理的訊息也在同一個檔案，它的問句不是問使用者
        [Fact]
        public void SubagentQuestion_IsIgnored()
        {
            Write(Said("做完了。"), """{"type":"assistant","isSidechain":true,"message":{"content":[{"type":"text","text":"要繼續嗎？"}]}}""");

            Assert.False(_questions.IsAsking("s1"));
        }

        // 結果有快取；對話繼續後要重看，不然旗子會停在舊的狀態
        [Fact]
        public void GrownFile_IsReadAgain()
        {
            Write(Said("要開始嗎？"));
            Assert.True(_questions.IsAsking("s1"));

            Write(Said("要開始嗎？"), Said("做完了。"));
            Assert.False(_questions.IsAsking("s1"));
        }

        // 沒用過 Claude 或紀錄已刪除時，只是不舉旗，不可以讓整艘船更新失敗
        [Fact]
        public void MissingFolderOrFile_IsNotAsking()
        {
            Assert.False(_questions.IsAsking("nobody"));
            Assert.False(new ClaudeQuestions(Path.Combine(_root, "none")).IsAsking("s1"));
        }
        #endregion
    }
}
