using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AgentDesk.Scanning;

namespace AgentDesk.Sessions
{
    /// <summary>
    /// 在背景定時列出執行中的 session，有變化才發出 Changed（在背景執行緒）。
    /// 每個來源各自失敗、各自記 log，不影響其他來源；同樣的錯誤只記一次，免得每輪洗版。
    /// </summary>
    public class SessionMonitor
    {
        #region Define Field
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan CodexBusyWindow = TimeSpan.FromSeconds(10);     // 這段時間內寫過記錄檔就算運作中

        private readonly string _claudeDir;
        private readonly CodexRollouts _codexRollouts;
        private readonly object _pollLock = new object();
        private readonly Dictionary<int, (EmRunStatus Status, DateTimeOffset Since)> _observed = new Dictionary<int, (EmRunStatus, DateTimeOffset)>();
        private readonly Dictionary<string, string> _lastErrors = new Dictionary<string, string>();

        private CancellationTokenSource? _cts;
        private IReadOnlyList<RunningSession> _current = Array.Empty<RunningSession>();
        #endregion

        #region Define Property
        /// <summary>最近一次列出的結果，已排序。</summary>
        public IReadOnlyList<RunningSession> Current => Volatile.Read(ref _current);
        #endregion

        #region Define Event
        public event Action<IReadOnlyList<RunningSession>>? Changed;
        #endregion

        #region Constructor / Destructor
        public SessionMonitor(string claudeSessionsDir, string codexSessionsDir)
        {
            _claudeDir = claudeSessionsDir;
            _codexRollouts = new CodexRollouts(codexSessionsDir);
        }
        #endregion

        #region Member Function : Control
        /// <summary>立刻列一次，之後每隔一段時間再列。已經在跑就不做事。只在 UI 執行緒呼叫。</summary>
        public void Start()
        {
            if (_cts != null)
                return;
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    Poll();
                    try
                    {
                        await Task.Delay(Interval, token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            });
        }

        /// <summary>停止輪詢；正在跑的那一輪會跑完。只在 UI 執行緒呼叫。</summary>
        public void Stop()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
        #endregion

        #region Member Function : Poll
        private void Poll()
        {
            // Stop 後馬上 Start 時，舊的那一輪可能還在跑
            lock (_pollLock)
            {
                Dictionary<int, long?> createdCache = new Dictionary<int, long?>();
                long? GetCreated(int pid)
                {
                    if (!createdCache.TryGetValue(pid, out long? created))
                        createdCache[pid] = created = NativeProcess.GetCreationTime(pid);
                    return created;
                }

                List<RunningSession> sessions = new List<RunningSession>();
                Run("Claude", () => sessions.AddRange(ClaudeSessionFiles.Read(_claudeDir, GetCreated)));

                List<ProcessEntry>? all = null;
                Run("程序清單", () => all = NativeProcess.Snapshot());
                if (all != null)
                {
                    Run("Codex／Antigravity", () => sessions.AddRange(ReadProcesses(all, GetCreated)));
                    Run("Windows Terminal", () =>
                    {
                        Dictionary<int, ProcessEntry> byPid = all.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
                        Dictionary<int, IntPtr> owners = TerminalMapper.GetConsoleOwners();
                        sessions = sessions.Select(s => s with { Terminal = TerminalMapper.Locate(s.Pid, byPid, GetCreated, owners) }).ToList();
                    });
                }

                List<RunningSession> sorted = Sort(sessions);
                if (sorted.SequenceEqual(Current))
                    return;
                Volatile.Write(ref _current, sorted);
                Changed?.Invoke(sorted);
            }
        }

        private List<RunningSession> ReadProcesses(List<ProcessEntry> all, Func<int, long?> getCreated)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            List<RunningSession> sessions = new List<RunningSession>();
            foreach ((ProcessEntry p, EmCli cli) in CliProcesses.FindMain(all, getCreated, NativeProcess.GetImagePath))
            {
                long? created = getCreated(p.Pid);
                string? cwd = NativeProcess.GetCurrentDirectory(p.Pid);
                if (created == null || cwd == null)
                    continue;       // 剛結束，或權限不足（例如以系統管理員執行）
                DateTimeOffset started = DateTimeOffset.FromFileTime(created.Value);

                CodexRollout? rollout = null;
                if (cli == EmCli.Codex)
                    Run("Codex 記錄", () => rollout = _codexRollouts.Find(cwd, started.UtcDateTime));
                EmRunStatus status = rollout != null && now - rollout.LastWriteUtc < CodexBusyWindow ? EmRunStatus.Busy : EmRunStatus.Unknown;
                sessions.Add(new RunningSession(p.Pid, cli, cwd, string.Empty, rollout?.Id, status, Track(p.Pid, status, started, now)));
            }

            foreach (int gone in _observed.Keys.Except(sessions.Select(s => s.Pid)).ToList())
                _observed.Remove(gone);
            return sessions;
        }

        // 狀態不明時從程序啟動算起；運作中則從第一次看到它在運作算起
        private DateTimeOffset Track(int pid, EmRunStatus status, DateTimeOffset started, DateTimeOffset now)
        {
            if (status == EmRunStatus.Unknown)
            {
                _observed.Remove(pid);
                return started;
            }
            if (!_observed.TryGetValue(pid, out (EmRunStatus Status, DateTimeOffset Since) seen) || seen.Status != status)
                _observed[pid] = seen = (status, now);
            return seen.Since;
        }

        private void Run(string source, Action read)
        {
            try
            {
                read();
                _lastErrors.Remove(source);
            }
            catch (Exception ex)
            {
                if (_lastErrors.TryGetValue(source, out string? last) && last == ex.Message)
                    return;
                _lastErrors[source] = ex.Message;
                AppLog.Error($"列出執行中的 session 失敗（{source}）", ex);
            }
        }
        #endregion

        #region Member Function : Compare
        /// <summary>
        /// 有沒有 session 剛停下來：做完，或等使用者回覆。剛開的不算，它本來就停著；
        /// 狀態不明的也不算（Codex 停止寫記錄可能只是在想）。
        /// </summary>
        public static bool HasJustStopped(IReadOnlyList<RunningSession> before, IReadOnlyList<RunningSession> after)
        {
            return after.Any(s => s.Status == EmRunStatus.Idle
                && before.Any(b => b.Pid == s.Pid && (b.Status == EmRunStatus.Busy || (s.NeedsReply && !b.NeedsReply))));
        }
        #endregion

        #region Member Function : Sort
        /// <summary>等你回覆的排最前面，再來是運作中、狀態不明；同一組裡等最久（或跑最久）的在前。</summary>
        public static List<RunningSession> Sort(IEnumerable<RunningSession> sessions)
        {
            return sessions
                .OrderBy(s => s.Status switch { EmRunStatus.Idle => 0, EmRunStatus.Busy => 1, _ => 2 })
                .ThenBy(s => s.Since)
                .ThenBy(s => s.Pid)
                .ToList();
        }
        #endregion
    }
}
