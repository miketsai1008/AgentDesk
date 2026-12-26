using System;
using System.Collections.Generic;
using System.Linq;

namespace AgentDesk.Ark
{
    /// <summary>
    /// 決定方舟該不該顯示：有 session 時自動出現，全部結束後自動隱藏。
    /// 使用者手動隱藏只管這一次，直到出現沒看過的 session；這個狀態不存檔。
    /// </summary>
    public class ArkVisibility
    {
        #region Define Field
        /// <summary>持續這麼久都沒有 session 才算全部結束，重開 session 或偵測偶爾失敗時才不會閃一下。</summary>
        public static readonly TimeSpan HideDelay = TimeSpan.FromSeconds(10);

        private readonly HashSet<int> _seen = new HashSet<int>();       // 看過的 session（PID）
        private bool _isHiddenByUser;
        private bool _hadSessions;      // 這次顯示之後有過 session；沒有過就是使用者在沒有 session 時打開的，不自動隱藏
        private DateTimeOffset? _emptySince;
        #endregion

        #region Define Property
        /// <summary>有 session 時自動顯示；關掉就只能手動打開。</summary>
        public bool IsAutoShow { get; set; }

        public bool IsShown { get; private set; }
        #endregion

        #region Constructor / Destructor
        public ArkVisibility(bool isAutoShow)
        {
            IsAutoShow = isAutoShow;
        }
        #endregion

        #region Member Function : Control
        /// <summary>使用者手動顯示或隱藏。顯示時不管有沒有 session，按了才看得到反應。</summary>
        public void Toggle()
        {
            _isHiddenByUser = IsShown;
            IsShown = !IsShown;
            _hadSessions = false;
        }

        /// <summary>session 有變化時呼叫；顯示期間也要定時呼叫，才知道 HideDelay 到了沒。</summary>
        public void Update(IReadOnlyCollection<int> pids, DateTimeOffset now)
        {
            if (pids.Count == 0)
            {
                _emptySince ??= now;
                if (IsShown && _hadSessions && IsEmptyForLong(now))
                    IsShown = false;
                return;
            }

            if (IsEmptyForLong(now))
                _seen.Clear();      // 先前的都結束了；PID 會重複使用，不能一直記著
            _emptySince = null;

            bool hasNew = pids.Any(pid => !_seen.Contains(pid));
            _seen.UnionWith(pids);
            if (IsAutoShow && !IsShown && (hasNew || !_isHiddenByUser))
            {
                IsShown = true;
                _isHiddenByUser = false;
            }
            _hadSessions = IsShown;
        }

        private bool IsEmptyForLong(DateTimeOffset now) => _emptySince is DateTimeOffset since && now - since >= HideDelay;
        #endregion
    }
}
