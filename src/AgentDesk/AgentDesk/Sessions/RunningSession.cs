using System;
using AgentDesk.Scanning;

namespace AgentDesk.Sessions
{
    /// <summary>執行中 session 的狀態。Unknown 表示 CLI 沒有可靠的狀態可讀（Antigravity、沒在寫記錄的 Codex）。</summary>
    public enum EmRunStatus
    {
        Busy,
        Idle,
        Unknown,
    }

    /// <summary>
    /// session 所在的 Windows Terminal 分頁。ShellIndex 是這個分頁的 shell 在同一個視窗裡依建立順序排第幾、ShellCount 是共有幾個，
    /// 比對分頁標題失敗時才拿來對分頁順序（使用者拖曳重排過就會錯）。
    /// </summary>
    public record TerminalTab(IntPtr Window, int ShellPid, int ShellIndex, int ShellCount);

    /// <summary>
    /// 一個執行中的 CLI，Pid 是它的主程序。Name 是 CLI 提供的 session 名稱，沒有時為空字串；
    /// SessionId 用來查對話標題，查不到時為 null。Since 是目前狀態從何時開始。
    /// </summary>
    public record RunningSession(int Pid, EmCli Cli, string Cwd, string Name, string? SessionId, EmRunStatus Status, DateTimeOffset Since)
    {
        /// <summary>null 表示不在 Windows Terminal 裡，無法叫到前景。</summary>
        public TerminalTab? Terminal { get; init; }

        /// <summary>CLI 明確說在等使用者回覆（選擇題、權限、計畫確認）。只是停下來時為 false，那可能是做完了。</summary>
        public bool NeedsReply { get; init; }
    }
}
