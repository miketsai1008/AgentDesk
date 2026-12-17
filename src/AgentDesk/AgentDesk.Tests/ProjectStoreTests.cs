using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentDesk.Scanning;
using Xunit;

namespace AgentDesk.Tests
{
    /// <summary>檔案一律放在暫存資料夾，不碰使用者真正的 projects.json。</summary>
    [Collection("AppDataDir")]      // AppLog.AppDataDir 是共用的，不能和其他會改它的測試同時跑
    public sealed class ProjectStoreTests : IDisposable
    {
        private static readonly DateTimeOffset _day1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private static readonly DateTimeOffset _day2 = _day1.AddDays(1);
        private static readonly DateTimeOffset _day3 = _day1.AddDays(2);

        private readonly string _root = Directory.CreateTempSubdirectory("AgentDeskTests-").FullName;
        private readonly string _file;

        public ProjectStoreTests()
        {
            AppLog.AppDataDir = _root;      // 測試故意製造的錯誤不要混進使用者真正的 log
            _file = Path.Combine(_root, "store", "projects.json");
        }

        public void Dispose() => Directory.Delete(_root, true);

        private static ProjectInfo Scanned(string path, DateTimeOffset lastUsed, bool isTemp = false)
        {
            return new ProjectInfo(Path.GetFileName(path), null, path, false, new[] { new SessionInfo(EmCli.Codex, path, lastUsed, "", null) }) { IsTemp = isTemp };
        }

        private static List<ProjectInfo> Apply(ProjectStore store, params ProjectInfo[] scanned) => store.Apply(scanned, new HashSet<string>());

        private void WriteFile(string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, content);
        }

        #region Apply
        // 存檔的目的：重開後設定要還在；CLI 寫的路徑大小寫與斜線可能跟上次不同，仍要認得是同一個專案
        [Fact]
        public void SavedPreferences_SurviveRestart_AndMatchPathWrittenDifferently()
        {
            ProjectStore store = new ProjectStore(_file);
            store.Update(@"\\?\D:\Work\App\", isPinned: true, alias: "我的專案");
            store.Update("d:/work/app", isHidden: true);
            store.Save();

            ProjectInfo project = Assert.Single(Apply(new ProjectStore(_file), Scanned(@"d:\WORK\app", _day1)));

            Assert.Equal((true, true, "我的專案"), (project.IsPinned, project.IsHidden, project.Alias));
        }

        // 網頁一次只送一個變更；蓋掉其他項目的話，釘選就會讓取好的名稱不見
        [Fact]
        public void Update_ChangesOnlyGivenValues_AndEmptyAliasRestoresDefaultName()
        {
            ProjectStore store = new ProjectStore(_file);
            store.Update(@"D:\App", alias: "別名");
            store.Update(@"D:\App", isPinned: true);
            Assert.Equal((true, "別名"), (Apply(store, Scanned(@"D:\App", _day1))[0].IsPinned, Apply(store, Scanned(@"D:\App", _day1))[0].Alias));

            store.Update(@"D:\App", alias: "");
            Assert.Equal((true, null), (Apply(store, Scanned(@"D:\App", _day1))[0].IsPinned, Apply(store, Scanned(@"D:\App", _day1))[0].Alias));
        }

        // 檔案只該記錄有設定過的專案，否則碰過的專案會永遠留在裡面；手動加入的沒有其他來源，移掉就從清單消失了
        [Fact]
        public void EntryBackToDefault_IsRemoved_UnlessAddedManually()
        {
            ProjectStore store = new ProjectStore(_file);
            store.Add(@"D:\Added", Array.Empty<ProjectInfo>(), _day1);
            foreach (string path in new[] { @"D:\Scanned", @"D:\Added" })
            {
                store.Update(path, isPinned: true);
                store.Update(path, isPinned: false);
            }
            store.Save();

            string json = File.ReadAllText(_file);
            Assert.DoesNotContain("Scanned", json);
            Assert.Contains("Added", json);
        }

        // 還沒用過 CLI 的專案沒有使用時間，剛加入的要排在前面才找得到
        [Fact]
        public void AddedFolderWithoutSession_IsListedByAddedTime()
        {
            ProjectStore store = new ProjectStore(_file);
            store.Add(@"D:\WS\Foo_GIT-worktrees\dev", Array.Empty<ProjectInfo>(), _day2);

            List<ProjectInfo> projects = Apply(store, Scanned(@"D:\New", _day3), Scanned(@"D:\Old", _day1));

            Assert.Equal(new[] { "New", "Foo", "Old" }, projects.Select(p => p.Name));
            Assert.Equal("dev", projects[1].Worktree);      // 名稱規則要跟掃描到的一致
            Assert.Empty(projects[1].Sessions);
        }

        // 加入之後用過 CLI，同一個專案不可以出現兩列，也要能接續
        [Fact]
        public void AddedFolder_UsedLater_BecomesNormalProject()
        {
            ProjectStore store = new ProjectStore(_file);
            store.Add(@"D:\App", Array.Empty<ProjectInfo>(), _day1);

            Assert.Single(Assert.Single(Apply(store, Scanned(@"d:\app", _day2))).Sessions);
        }

        // 暫存目錄預設不顯示，但使用者親手加入就是想看到它，用過 CLI 之後也不能又消失
        [Fact]
        public void TempFolder_IsShownOnlyWhenAddedManually()
        {
            ProjectInfo temp = Scanned(@"C:\Temp\Try", _day2, true);
            ProjectStore store = new ProjectStore(_file);
            Assert.Empty(Apply(store, temp));

            Assert.Equal(EmAddResult.Added, store.Add(temp.Path, new[] { temp }, _day1));

            Assert.Single(Assert.Single(Apply(store, temp)).Sessions);
        }

        // 手動加入的資料夾被刪掉後要看得出來，不能讓使用者按了才失敗
        [Fact]
        public void DeletedAddedFolder_IsMarkedMissing()
        {
            ProjectStore store = new ProjectStore(_file);
            store.Add(@"D:\Gone", Array.Empty<ProjectInfo>(), _day1);

            Assert.True(Assert.Single(store.Apply(Array.Empty<ProjectInfo>(), new HashSet<string> { @"D:\Gone" })).IsMissing);
        }
        #endregion

        #region Add
        // 提示文字要符合實際發生的事；已在清單的不能變成手動加入，否則之後永遠不會從檔案移除
        [Fact]
        public void Add_ListedProject_ChangesNothing_AndHiddenOneComesBack()
        {
            ProjectInfo[] scanned = { Scanned(@"D:\App", _day1) };
            ProjectStore store = new ProjectStore(_file);

            Assert.Equal(EmAddResult.Listed, store.Add(@"d:\app\", scanned, _day2));
            Assert.Empty(store.GetAddedPaths());

            store.Update(@"D:\App", isHidden: true);
            Assert.Equal(EmAddResult.Unhidden, store.Add(@"D:\App", scanned, _day2));
            Assert.False(Assert.Single(Apply(store, scanned)).IsHidden);
        }

        // 隱藏後 CLI 記錄又被清掉的專案，只取消隱藏不會出現在清單，使用者會以為加入失敗
        [Fact]
        public void Add_HiddenProjectWithoutRecords_IsAddedAgain()
        {
            ProjectStore store = new ProjectStore(_file);
            store.Update(@"D:\App", isHidden: true);

            Assert.Equal(EmAddResult.Added, store.Add(@"D:\App", Array.Empty<ProjectInfo>(), _day1));
            Assert.False(Assert.Single(Apply(store)).IsHidden);
        }
        #endregion

        #region File
        // 內容壞掉時原檔是唯一的救援機會，一定要留著，並且讓使用者知道設定為什麼不見
        [Theory]
        [InlineData("{ 壞掉")]
        [InlineData("")]
        [InlineData("null")]
        [InlineData("[null]")]
        [InlineData("""[{"Path":"D:\\App","IsPinned":true},{"Path":"relative"}]""")]
        public void CorruptFile_IsKeptAsBackup_AndUserIsWarned(string content)
        {
            WriteFile(content);

            ProjectStore store = new ProjectStore(_file);
            store.Update(@"D:\New", isPinned: true);
            store.Save();

            string backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_file)!, "projects.json.bad-*"));
            Assert.Equal(content, File.ReadAllText(backup));
            Assert.Contains(backup, store.TakeWarning());
            Assert.Null(store.TakeWarning());       // 每次掃描都跳一次會很煩
            Assert.Equal(new[] { @"D:\New" }, Apply(new ProjectStore(_file), Scanned(@"D:\New", _day1), Scanned(@"D:\App", _day1)).Where(p => p.IsPinned).Select(p => p.Path));
        }

        // 檔案只是被別的程式鎖住時，用空資料存檔會洗掉全部設定；解鎖後要自動恢復，不必重開程式
        [Fact]
        public void LockedFile_RefusesChanges_AndRecoversAfterUnlock()
        {
            WriteFile("""[{"Path":"D:\\App","IsPinned":true}]""");
            ProjectInfo scanned = Scanned(@"D:\App", _day1);
            ProjectStore store;
            using (File.Open(_file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store = new ProjectStore(_file);
                Assert.Throws<IOException>(() => store.Update(@"D:\App", alias: "別名"));
                Assert.Throws<IOException>(store.Save);
                Assert.False(Assert.Single(Apply(store, scanned)).IsPinned);
                Assert.NotNull(store.TakeWarning());
            }

            Assert.True(Assert.Single(Apply(store, scanned)).IsPinned);
            Assert.Null(store.TakeWarning());
        }

        // 第一次使用沒有檔案是正常的，不該嚇到使用者
        [Fact]
        public void MissingFile_StartsEmptyWithoutWarning()
        {
            ProjectStore store = new ProjectStore(_file);

            Assert.Empty(Apply(store));
            Assert.Null(store.TakeWarning());
        }

        // 存檔失敗要丟出來讓畫面顯示；原檔保持完整，而且之後再存一次就會補上
        [Fact]
        public void FailedSave_Throws_KeepsOriginal_AndNextSaveIncludesTheChange()
        {
            WriteFile("""[{"Path":"D:\\Old","IsPinned":true}]""");
            ProjectStore store = new ProjectStore(_file);
            store.Update(@"D:\New", isPinned: true);
            using (File.Open(_file, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.ThrowsAny<Exception>(store.Save);
            Assert.DoesNotContain("New", File.ReadAllText(_file));

            store.Save();

            Assert.All(Apply(new ProjectStore(_file), Scanned(@"D:\Old", _day1), Scanned(@"D:\New", _day1)), p => Assert.True(p.IsPinned));
        }
        #endregion
    }
}
