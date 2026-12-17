using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using AgentDesk.Scanning;

namespace AgentDesk
{
    /// <summary>使用者對一個專案的設定。AddedAt 有值表示是手動加入的。</summary>
    public record ProjectPreference(string Path, bool IsPinned = false, bool IsHidden = false, string? Alias = null, DateTimeOffset? AddedAt = null);

    public enum EmAddResult
    {
        Added,
        Listed,
        Unhidden,
    }

    /// <summary>
    /// 釘選、隱藏、顯示名稱與手動加入的資料夾。只存有設定過的專案。
    /// 原檔讀不到時拒絕任何變更，避免用空資料蓋掉使用者的設定。
    /// </summary>
    public class ProjectStore
    {
        #region Define Field
        private readonly string _filePath;
        private readonly Dictionary<string, ProjectPreference> _items = new Dictionary<string, ProjectPreference>(StringComparer.OrdinalIgnoreCase);
        private bool _isLoaded;
        private string? _warning;
        #endregion

        #region Constructor / Destructor
        public ProjectStore(string filePath)
        {
            _filePath = filePath;
            TryLoad();
        }
        #endregion

        #region Member Function : Query
        /// <summary>把設定套用到掃描結果，並補上還沒用過 CLI 的手動加入資料夾；最近使用（或加入）的排在最前面。</summary>
        public List<ProjectInfo> Apply(IReadOnlyList<ProjectInfo> scanned, IReadOnlySet<string> missingPaths)
        {
            TryLoad();      // 之前只是暫時讀不到的話，這裡會補讀

            HashSet<string> scannedPaths = scanned.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            IEnumerable<ProjectInfo> unused = _items.Values
                .Where(x => x.AddedAt != null && !scannedPaths.Contains(x.Path))
                .Select(x =>
                {
                    (string name, string? worktree) = ProjectMerger.GetDisplayName(x.Path);
                    return new ProjectInfo(name, worktree, x.Path, missingPaths.Contains(x.Path), Array.Empty<SessionInfo>());
                });

            return scanned.Concat(unused)
                .Select(p =>
                {
                    ProjectPreference x = Get(p.Path);
                    return p with { IsPinned = x.IsPinned, IsHidden = x.IsHidden, Alias = x.Alias, AddedAt = x.AddedAt };
                })
                .Where(p => !p.IsTemp || p.AddedAt != null)
                .OrderByDescending(p => p.Sessions.Count > 0 ? p.Sessions[0].LastUsed : p.AddedAt)
                .ToList();
        }

        public string[] GetAddedPaths() => _items.Values.Where(x => x.AddedAt != null).Select(x => x.Path).ToArray();

        /// <summary>取出要告訴使用者的讀取問題；同一個問題只回傳一次。</summary>
        public string? TakeWarning()
        {
            string? warning = _warning;
            _warning = null;
            return warning;
        }

        private ProjectPreference Get(string path) => _items.GetValueOrDefault(path) ?? new ProjectPreference(path);
        #endregion

        #region Member Function : Change
        /// <summary>只改有給值的項目；alias 給空字串表示還原成預設名稱。</summary>
        public void Update(string path, bool? isPinned = null, bool? isHidden = null, string? alias = null)
        {
            EnsureLoaded();
            ProjectPreference old = Get(Normalize(path));
            Set(old with
            {
                IsPinned = isPinned ?? old.IsPinned,
                IsHidden = isHidden ?? old.IsHidden,
                Alias = alias == null ? old.Alias : alias.Length == 0 ? null : alias,
            });
        }

        public EmAddResult Add(string path, IReadOnlyList<ProjectInfo> scanned, DateTimeOffset now)
        {
            EnsureLoaded();
            ProjectPreference old = Get(Normalize(path));
            bool isListed = old.AddedAt != null || scanned.Any(p => !p.IsTemp && p.Path.Equals(old.Path, StringComparison.OrdinalIgnoreCase));

            // 隱藏過、但 CLI 記錄已經不在的專案，只取消隱藏還是不會出現，所以也要算成新加入
            Set(old with { IsHidden = false, AddedAt = isListed ? old.AddedAt : now });
            return !isListed ? EmAddResult.Added : old.IsHidden ? EmAddResult.Unhidden : EmAddResult.Listed;
        }

        private void Set(ProjectPreference item)
        {
            if (item == new ProjectPreference(item.Path))
                _items.Remove(item.Path);
            else
                _items[item.Path] = item;
        }

        private static string Normalize(string path)
        {
            return ProjectMerger.NormalizePath(path) ?? throw new ArgumentException($"不是完整的資料夾路徑：{path}");
        }
        #endregion

        #region Member Function : File
        public void Save()
        {
            EnsureLoaded();
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            string temp = _filePath + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_items.Values));
            File.Move(temp, _filePath, true);
        }

        private void EnsureLoaded()
        {
            if (!TryLoad())
                throw new IOException($"目前讀不到 {Path.GetFileName(_filePath)}，為了不蓋掉原本的設定，這次的變更沒有套用");
        }

        private bool TryLoad()
        {
            if (_isLoaded)
                return true;

            _warning = null;
            try
            {
                try
                {
                    Read();
                }
                catch (JsonException ex)
                {
                    _items.Clear();
                    AppLog.Error("專案設定的內容壞了", ex);

                    // 改名失敗會落到外層，維持「沒讀到」的狀態，之後存檔才不會蓋掉它
                    string backup = _filePath + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    File.Move(_filePath, backup);
                    AppLog.Info($"壞掉的專案設定已改名為 {backup}");
                    _warning = $"釘選、隱藏等專案設定的檔案壞了，已先用空白設定繼續。原檔保留為 {backup}";
                }
                _isLoaded = true;
            }
            catch (Exception ex)
            {
                AppLog.Error("專案設定暫時讀不到", ex);
                _warning = "暫時讀不到釘選、隱藏等專案設定，清單先以預設方式顯示，下次叫出視窗時會再試一次。";
            }
            return _isLoaded;
        }

        private void Read()
        {
            byte[] json;
            try
            {
                json = File.ReadAllBytes(_filePath);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return;     // 還沒有存過任何設定
            }

            foreach (ProjectPreference? item in JsonSerializer.Deserialize<List<ProjectPreference?>>(json) ?? throw new JsonException("內容是 null"))
            {
                string path = ProjectMerger.NormalizePath(item?.Path ?? string.Empty) ?? throw new JsonException($"路徑不正確：{item?.Path}");
                _items[path] = item! with { Path = path };
            }
        }
        #endregion
    }
}
