using System;
using System.IO;
using Xunit;

namespace AgentDesk.Tests
{
    [Collection("AppDataDir")]      // AppLog.AppDataDir 是共用的，不能和其他會改它的測試同時跑
    public sealed class AppSettingsTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("AgentDeskTests-").FullName;

        public AppSettingsTests()
        {
            AppLog.AppDataDir = _root;
        }

        public void Dispose() => Directory.Delete(_root, true);

        // 從舊版升級的人設定檔裡沒有快捷鍵，要直接能用；自己停用的人則不可以在重開後又被打開
        [Fact]
        public void Hotkey_DefaultsForOldFile_ButStaysOffWhenDisabled()
        {
            File.WriteAllText(Path.Combine(_root, "settings.json"), """{"MinimizeAfterLaunch":false,"AlwaysOnTop":true}""");
            AppSettings settings = AppSettings.Load();
            Assert.Equal("Alt+`", settings.Hotkey?.Name);

            settings.Hotkey = null;
            settings.Save();
            Assert.Null(AppSettings.Load().Hotkey);
        }

        // 換過的快捷鍵重開後要用同一組鍵註冊，只存名稱的話按了不會有反應
        [Fact]
        public void ChangedHotkey_SurvivesRestart()
        {
            HotkeySetting hotkey = new HotkeySetting(2, 0x77, "Ctrl+F8");
            new AppSettings { Hotkey = hotkey }.Save();

            Assert.Equal(hotkey, AppSettings.Load().Hotkey);
        }
    }
}
