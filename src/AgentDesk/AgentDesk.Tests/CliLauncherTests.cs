using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using AgentDesk.Launching;
using AgentDesk.Scanning;
using Xunit;

namespace AgentDesk.Tests
{
    public sealed class CliLauncherTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("AgentDeskTests-").FullName;

        public void Dispose() => Directory.Delete(_root, true);

        // 指令組錯會接到別的 session，或在啟動時停下來問權限。參數順序依各 CLI 的 --help
        [Theory]
        [InlineData(EmCli.Claude, EmLaunchAction.Resume, "id", "--dangerously-skip-permissions --resume id")]
        [InlineData(EmCli.Claude, EmLaunchAction.Resume, null, "--dangerously-skip-permissions --continue")]
        [InlineData(EmCli.Claude, EmLaunchAction.Pick, null, "--dangerously-skip-permissions --resume")]
        [InlineData(EmCli.Claude, EmLaunchAction.New, null, "--dangerously-skip-permissions")]
        [InlineData(EmCli.Codex, EmLaunchAction.Resume, "id", "resume --dangerously-bypass-approvals-and-sandbox id")]
        [InlineData(EmCli.Codex, EmLaunchAction.Resume, null, "resume --dangerously-bypass-approvals-and-sandbox --last")]
        [InlineData(EmCli.Codex, EmLaunchAction.Pick, null, "resume --dangerously-bypass-approvals-and-sandbox")]
        [InlineData(EmCli.Codex, EmLaunchAction.New, null, "--dangerously-bypass-approvals-and-sandbox")]
        [InlineData(EmCli.Antigravity, EmLaunchAction.Resume, "id", "--dangerously-skip-permissions --conversation id")]
        [InlineData(EmCli.Antigravity, EmLaunchAction.Resume, null, "--dangerously-skip-permissions --continue")]
        [InlineData(EmCli.Antigravity, EmLaunchAction.New, null, "--dangerously-skip-permissions")]
        public void CliArguments(EmCli cli, EmLaunchAction action, string? sessionId, string expected)
        {
            Assert.Equal(expected, string.Join(' ', CliLauncher.BuildCliArguments(cli, action, sessionId)));
        }

        // agy 沒有歷史對話選單，不可以默默變成接續或新開
        [Fact]
        public void AntigravityHasNoPicker()
        {
            Assert.Throws<NotSupportedException>(() => CliLauncher.BuildCliArguments(EmCli.Antigravity, EmLaunchAction.Pick, null));
        }

        // 用真的 PowerShell 跑一次：路徑裡的特殊字元若被解讀，CLI 會在錯的目錄啟動，甚至執行到別的指令
        [Theory]
        [InlineData("有 空白 中文")]
        [InlineData("a;b & c")]
        [InlineData("it's (1) [x]")]
        [InlineData("‘彎’引號 $HOME `n %PATH% {0}")]
        public void SpecialPath_CliRunsInThatFolderWithExactArguments(string name)
        {
            string path = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
            string cliPath = Path.Combine(path, "fake.ps1");
            string output = Path.Combine(_root, "out.txt");
            File.WriteAllText(cliPath, $"[IO.File]::WriteAllLines('{output}', [string[]](@((Get-Location).ProviderPath) + $args))");

            RunScript(CliLauncher.BuildScript(EmCli.Claude, cliPath, path, new[] { "--resume", "id" }));

            Assert.Equal(new[] { path, "--resume", "id" }, File.ReadAllLines(output));
        }

        // 資料夾在按下按鈕後才消失時，不能改在別的目錄以跳過權限的方式啟動 CLI
        [Fact]
        public void MissingFolder_CliIsNotStarted()
        {
            string cliPath = Path.Combine(_root, "fake.ps1");
            string output = Path.Combine(_root, "out.txt");
            File.WriteAllText(cliPath, $"Set-Content -LiteralPath '{output}' started");

            RunScript(CliLauncher.BuildScript(EmCli.Claude, cliPath, Path.Combine(_root, "gone"), Array.Empty<string>()));

            Assert.False(File.Exists(output));
        }

        // wt 把分號當成命令分隔，空白與引號也會被再拆一次；任何一個參數都不能含有這些字元
        [Fact]
        public void TerminalArguments_AreSafeForWt()
        {
            string script = CliLauncher.BuildScript(EmCli.Codex, @"C:\x\codex.ps1", @"D:\a;b\""c", new[] { "resume" });

            string[] arguments = CliLauncher.BuildTerminalArguments("pwsh.exe", script);

            Assert.DoesNotContain(arguments, a => a.IndexOfAny(new[] { ';', ' ', '"', '\'' }) >= 0);
            Assert.Equal(script, Encoding.Unicode.GetString(Convert.FromBase64String(arguments.Last())));
            Assert.Contains("-NoExit", arguments);      // 分頁要留著才看得到錯誤
        }

        // 沒指定設定檔時，wt 會拿指令開頭比對使用者的設定檔，可能對到「以系統管理員身分執行」的那個；
        // 設定檔和 shell 不一致時，分頁會標成另一種 PowerShell，讓人誤會 CLI 是用什麼開的
        [Theory]
        [InlineData("pwsh.exe", "{574e775e-4f2a-5b96-ac1e-a2962a402336}")]
        [InlineData("powershell.exe", "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}")]
        public void TerminalArguments_PinProfileMatchingShell(string shell, string profile)
        {
            string[] arguments = CliLauncher.BuildTerminalArguments(shell, "x");

            Assert.Equal(new[] { "-p", profile, shell }, arguments.Skip(3).Take(3));
        }

        // 分頁或視窗是使用者選的；-w 的值給錯，wt 會開到別的地方而不會報錯
        [Theory]
        [InlineData(false, "0")]
        [InlineData(true, "-1")]
        public void TerminalArguments_OpenTabOrWindowAsChosen(bool isNewWindow, string target)
        {
            Assert.Equal(new[] { "-w", target, "new-tab" }, CliLauncher.BuildTerminalArguments("pwsh.exe", "x", isNewWindow).Take(3));
        }

        // PATH 前面的優先，跟在終端機直接打指令時開到的是同一個；相對路徑不算，免得執行到目前目錄裡的檔案
        [Fact]
        public void FindOnPath_FollowsPathOrder()
        {
            string first = Directory.CreateDirectory(Path.Combine(_root, "1")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(_root, "2")).FullName;
            File.WriteAllText(Path.Combine(first, "codex.cmd"), "");
            File.WriteAllText(Path.Combine(second, "codex.exe"), "");

            Assert.Equal(Path.Combine(first, "codex.cmd"), CliLauncher.FindOnPath("codex", $".;;\"{first}\";{second}"));
            Assert.Null(CliLauncher.FindOnPath("claude", $"{first};{second}"));
        }

        private static void RunScript(string script)
        {
            ProcessStartInfo info = new ProcessStartInfo("powershell.exe") { CreateNoWindow = true, UseShellExecute = false };
            foreach (string arg in CliLauncher.BuildTerminalArguments("powershell.exe", script)
                .SkipWhile(a => a != "powershell.exe").Skip(1).Where(a => a != "-NoExit"))
                info.ArgumentList.Add(arg);
            using Process process = Process.Start(info)!;
            Assert.True(process.WaitForExit(30_000));
        }
    }
}
