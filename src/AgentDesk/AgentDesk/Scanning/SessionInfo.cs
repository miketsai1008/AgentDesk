using System;

namespace AgentDesk.Scanning
{
    /// <summary>支援的 AI CLI。</summary>
    public enum EmCli
    {
        Claude,
        Codex,
        Antigravity,
    }

    /// <summary>從某個 CLI 的記錄讀到的一筆使用紀錄。沒有可靠的標題時 Title 為空字串，查不到 session ID 時 Id 為 null。</summary>
    public record SessionInfo(EmCli Cli, string Cwd, DateTimeOffset LastUsed, string Title, string? Id);
}
