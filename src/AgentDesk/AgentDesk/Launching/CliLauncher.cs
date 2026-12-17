using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AgentDesk.Scanning;

namespace AgentDesk.Launching
{
    public enum EmLaunchAction
    {
        Resume,
        Pick,
        New,
    }

    /// <summary>在 Windows Terminal 的新分頁啟動 CLI。失敗時丟出的例外訊息會直接顯示給使用者。</summary>
    public static class CliLauncher
    {
        #region Define Field
        private const string CodexSkipPermissions = "--dangerously-bypass-approvals-and-sandbox";
        private const string SkipPermissions = "--dangerously-skip-permissions";

        // Windows Terminal 內建設定檔，每台機器的 GUID 都相同。一定要指定：不指定時 wt 會拿指令開頭去比對使用者的設定檔，
        // 對到「以系統管理員身分執行」的那個，CLI 就會在跳過權限確認的同時拿到系統管理員權限
        private const string PowerShellProfile = "{574e775e-4f2a-5b96-ac1e-a2962a402336}";           // PowerShell 7
        private const string WindowsPowerShellProfile = "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}";

        // 跟 PowerShell 找指令的順序一致；npm 裝的 CLI 用 .ps1，按 Ctrl+C 離開時才不會多問「終止批次工作」
        private static readonly string[] _extensions = { ".ps1", ".exe", ".cmd" };

        // 與 自訂的 Start-CodexSession.ps1 的 Repair-CodexSandboxHelper 同一份邏輯，改的時候兩邊都要改。
        // 官方安裝只把 codex.exe 放進 PATH 目錄，helper 留在版本化的 codex-resources 底下，codex 會找不到；每次更新都會再壞一次
        private const string RepairCodexHelper = """
            $resDir = Get-ChildItem "$env:USERPROFILE\.codex\packages\standalone\releases\*\codex-resources" -Directory -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if ($resDir) {
                foreach ($src in Get-ChildItem -LiteralPath $resDir.FullName -Filter *.exe) {
                    $dst = Join-Path (Split-Path -LiteralPath $cli) $src.Name
                    if ((Test-Path -LiteralPath $dst) -and (Get-Item -LiteralPath $dst).Length -eq $src.Length) { continue }
                    try {
                        Copy-Item -LiteralPath $src.FullName -Destination $dst -Force -ErrorAction Stop
                        Write-Host "已補上 codex helper：$($src.Name)" -ForegroundColor DarkGray
                    } catch {
                        Write-Warning "補 codex helper 失敗（$($src.Name)）：$($_.Exception.Message)"
                    }
                }
            }

            """;
        #endregion

        #region Member Function : Launch
        public static async Task LaunchAsync(EmCli cli, EmLaunchAction action, string path, string? sessionId, bool isNewWindow)
        {
            if (!Directory.Exists(path))
                throw new DirectoryNotFoundException($"找不到資料夾 {path}");

            string command = cli switch { EmCli.Claude => "claude", EmCli.Codex => "codex", _ => "agy" };
            string wtPath = FindOnPath("wt") ?? throw new FileNotFoundException("找不到 Windows Terminal（wt），請先安裝");
            string cliPath = FindOnPath(command) ?? throw new FileNotFoundException($"找不到 {command}，請確認 {cli} 已安裝，裝好後重開 AgentDesk");
            string shell = FindOnPath("pwsh") != null ? "pwsh.exe" : "powershell.exe";

            ProcessStartInfo info = new ProcessStartInfo(wtPath) { UseShellExecute = false };
            foreach (string arg in BuildTerminalArguments(shell, BuildScript(cli, cliPath, path, BuildCliArguments(cli, action, sessionId)), isNewWindow))
                info.ArgumentList.Add(arg);

            // wt 把工作交給終端機視窗後就會結束，通常不到一秒
            using Process process = Process.Start(info)!;
            using CancellationTokenSource timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;     // 還在執行表示終端機視窗就是它自己開的
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Windows Terminal 無法開啟新分頁（代碼 {process.ExitCode}）");
        }
        #endregion

        #region Member Function : Build
        /// <summary>
        /// 接續時指定 session ID，開的才會是畫面上顯示的那一個；
        /// --continue／--last 由 CLI 自己挑「最近」的，判斷方式不同，可能挑到別的。沒有 ID 時才退回用它們。
        /// </summary>
        public static string[] BuildCliArguments(EmCli cli, EmLaunchAction action, string? sessionId)
        {
            return (cli, action) switch
            {
                (EmCli.Claude, EmLaunchAction.New) => new[] { SkipPermissions },
                (EmCli.Claude, EmLaunchAction.Pick) => new[] { SkipPermissions, "--resume" },
                (EmCli.Claude, _) when sessionId == null => new[] { SkipPermissions, "--continue" },
                (EmCli.Claude, _) => new[] { SkipPermissions, "--resume", sessionId },

                (EmCli.Codex, EmLaunchAction.New) => new[] { CodexSkipPermissions },
                (EmCli.Codex, EmLaunchAction.Pick) => new[] { "resume", CodexSkipPermissions },
                (EmCli.Codex, _) => new[] { "resume", CodexSkipPermissions, sessionId ?? "--last" },

                (EmCli.Antigravity, EmLaunchAction.New) => new[] { SkipPermissions },
                (EmCli.Antigravity, EmLaunchAction.Resume) when sessionId == null => new[] { SkipPermissions, "--continue" },
                (EmCli.Antigravity, EmLaunchAction.Resume) => new[] { SkipPermissions, "--conversation", sessionId },
                _ => throw new NotSupportedException($"{cli} 沒有歷史對話選單"),
            };
        }

        /// <summary>切到專案目錄再執行 CLI；切不過去就停在錯誤訊息，不會在別的目錄啟動。</summary>
        public static string BuildScript(EmCli cli, string cliPath, string path, IEnumerable<string> cliArguments)
        {
            return $"$cli = {Quote(cliPath)}\n"
                + (cli == EmCli.Codex ? RepairCodexHelper : string.Empty)
                + $"Set-Location -LiteralPath {Quote(path)} -ErrorAction Stop\n"
                + $"& $cli {string.Join(' ', cliArguments.Select(Quote))}\n";
        }

        /// <summary>
        /// 整段指令編成 Base64：wt 會把分號當成命令分隔，PowerShell 與命令列又各有一套引號規則，
        /// 編碼後路徑裡有什麼字元都不受影響。-NoExit 讓分頁在 CLI 結束後留著。
        /// </summary>
        public static string[] BuildTerminalArguments(string shell, string script, bool isNewWindow = false)
        {
            return new[]
            {
                // 設定檔要跟實際執行的 shell 一致，分頁的名稱與圖示才不會誤導
                // -w 0 是最近用過的視窗（沒有才開新的），-1 是一律開新視窗
                "-w", isNewWindow ? "-1" : "0", "new-tab", "-p", shell == "pwsh.exe" ? PowerShellProfile : WindowsPowerShellProfile,
                shell, "-NoLogo", "-NoExit", "-ExecutionPolicy", "RemoteSigned",
                "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
            };
        }

        // PowerShell 把彎引號也當成單引號，所以都要重複一次
        private static string Quote(string text) => $"'{Regex.Replace(text, "['‘’‚‛]", "$0$0")}'";

        private static string? FindOnPath(string command) => FindOnPath(command, Environment.GetEnvironmentVariable("PATH") ?? string.Empty);

        public static string? FindOnPath(string command, string pathVariable)
        {
            return pathVariable.Split(Path.PathSeparator)
                .Select(dir => dir.Trim().Trim('"'))
                .Where(Path.IsPathFullyQualified)
                .SelectMany(dir => _extensions.Select(ext => Path.Combine(dir, command + ext)))
                .FirstOrDefault(File.Exists);
        }
        #endregion
    }
}
