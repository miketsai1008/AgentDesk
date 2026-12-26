using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using AgentDesk.Scanning;

namespace AgentDesk.Sessions
{
    /// <summary>~/.claude/sessions/&lt;pid&gt;.json 的內容。缺的欄位是 null 或空字串。</summary>
    public record ClaudeSessionFile(int Pid, string Cwd, string? SessionId, string Name, string? Status,
        DateTimeOffset? StatusSince, DateTimeOffset? StartedAt, long? ProcStart);

    /// <summary>
    /// Claude Code 為每個執行中的 session 寫一個 ~/.claude/sessions/&lt;pid&gt;.json。這是非公開格式：
    /// 只要 pid 與 cwd 就能列出，其他欄位缺了照樣運作；結束後檔案可能留著，所以一定要確認程序還是同一個。
    /// </summary>
    public static class ClaudeSessionFiles
    {
        #region Define Field
        private const string WaitingStatus = "waiting";

        // procStart 與 GetProcessTimes 實測完全相同；放寬到 1 秒，萬一改成較粗的單位也認得
        private const long ProcStartTolerance = TimeSpan.TicksPerSecond;
        private static readonly TimeSpan StartedAtTolerance = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);
        #endregion

        #region Member Function : Read
        /// <summary>列出還在執行的 session。getCreated 回傳程序的建立時間（FILETIME），程序不在時回傳 null。</summary>
        public static List<RunningSession> Read(string dir, Func<int, long?> getCreated)
        {
            List<RunningSession> sessions = new List<RunningSession>();
            if (!Directory.Exists(dir))
                return sessions;

            foreach (string path in Directory.EnumerateFiles(dir, "*.json"))
            {
                // Claude 正在改寫的檔案可能讀到一半，隔一下再讀一次；還是不行就等下一輪
                ClaudeSessionFile? file = TryRead(path);
                if (file == null)
                {
                    Thread.Sleep(RetryDelay);
                    file = TryRead(path);
                }
                if (file == null)
                    continue;

                long? created = getCreated(file.Pid);
                if (!IsSameProcess(file, created))
                    continue;

                DateTimeOffset since = file.StatusSince ?? file.StartedAt ?? DateTimeOffset.FromFileTime(created!.Value);
                sessions.Add(new RunningSession(file.Pid, EmCli.Claude, file.Cwd, file.Name, file.SessionId, ToStatus(file.Status), since) { NeedsReply = file.Status == WaitingStatus });
            }
            return sessions;
        }

        private static ClaudeSessionFile? TryRead(string path)
        {
            try
            {
                using FileStream stream = CliFile.OpenRead(path);
                using StreamReader reader = new StreamReader(stream);
                return Parse(reader.ReadToEnd());
            }
            catch (IOException)
            {
                return null;        // 剛好被刪除或鎖住
            }
        }
        #endregion

        #region Member Function : Parse
        /// <summary>寬鬆解析：不是 JSON 物件、或缺 pid／cwd 時回傳 null，其他欄位缺了就留空。</summary>
        public static ClaudeSessionFile? Parse(string json)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                long? pid = GetLong(root, "pid");
                string? cwd = GetString(root, "cwd");
                if (pid is not (> 0 and <= int.MaxValue) || string.IsNullOrWhiteSpace(cwd))
                    return null;

                return new ClaudeSessionFile((int)pid, cwd, GetString(root, "sessionId"), GetString(root, "name")?.Trim() ?? string.Empty, GetString(root, "status"),
                    GetTime(root, "statusUpdatedAt") ?? GetTime(root, "updatedAt"), GetTime(root, "startedAt"), GetLong(root, "procStart"));
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string? GetString(JsonElement root, string name)
        {
            return root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        // procStart 寫成字串（數字超出 JavaScript 的精確範圍），pid 是數字；兩種都收
        private static long? GetLong(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out JsonElement value))
                return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
                return number;
            if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number))
                return number;
            return null;
        }

        // Unix 毫秒
        private static DateTimeOffset? GetTime(JsonElement root, string name)
        {
            long? ms = GetLong(root, name);
            return ms is > 0 and < 253402300799999 ? DateTimeOffset.FromUnixTimeMilliseconds(ms.Value) : null;
        }
        #endregion

        #region Member Function : Check
        /// <summary>
        /// 檔案裡的 PID 是否還是當初那個 Claude。PID 會被重複使用，只看程序在不在，會把已結束的 session 當成還在跑。
        /// 有 procStart 就比對建立時間；沒有時退而求其次，程序必須在 session 開始之前就存在。
        /// </summary>
        public static bool IsSameProcess(ClaudeSessionFile file, long? created)
        {
            if (created == null)
                return false;
            if (file.ProcStart != null)
                return Math.Abs(created.Value - file.ProcStart.Value) <= ProcStartTolerance;
            if (file.StartedAt != null)
                return DateTimeOffset.FromFileTime(created.Value) <= file.StartedAt.Value + StartedAtTolerance;
            return false;
        }

        /// <summary>只認得 busy、shell、idle 與 waiting，其他值（將來新增的狀態）當作不明，不猜。</summary>
        public static EmRunStatus ToStatus(string? status)
        {
            return status switch
            {
                "busy" => EmRunStatus.Busy,
                "shell" => EmRunStatus.Busy,      // 正在執行 shell 指令，還沒做完
                "idle" => EmRunStatus.Idle,
                WaitingStatus => EmRunStatus.Idle,    // 停在選擇題、權限或計畫確認，要使用者回覆才會繼續
                _ => EmRunStatus.Unknown,
            };
        }
        #endregion
    }
}
