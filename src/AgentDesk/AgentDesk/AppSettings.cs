using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentDesk
{
    [JsonConverter(typeof(JsonStringEnumConverter<EmTheme>))]
    public enum EmTheme
    {
        System,
        Light,
        Dark,
    }

    /// <summary>全域快捷鍵。Modifiers 與 Key 是 RegisterHotKey 的旗標與虛擬鍵碼，Name 是顯示用的名稱。</summary>
    public record HotkeySetting(uint Modifiers, uint Key, string Name);

    /// <summary>使用者偏好，存在 %LOCALAPPDATA%\MCW\AgentDesk\settings.json。</summary>
    public class AppSettings
    {
        #region Define Property
        /// <summary>成功啟動 CLI 後把視窗收到系統匣。</summary>
        public bool MinimizeAfterLaunch { get; set; } = true;

        /// <summary>啟動 CLI 時開新的終端機視窗，而不是在最近用過的視窗開新分頁。</summary>
        public bool OpenInNewWindow { get; set; }

        /// <summary>精簡畫面維持在其他視窗上面；展開後不受影響。</summary>
        public bool AlwaysOnTop { get; set; }

        /// <summary>畫面用淺色或深色；預設跟隨 Windows。</summary>
        public EmTheme Theme { get; set; }

        /// <summary>叫出視窗的快捷鍵；null 表示使用者選擇不用。</summary>
        public HotkeySetting? Hotkey { get; set; } = new HotkeySetting(1, 0xC0, "Alt+`");

        private static string FilePath => Path.Combine(AppLog.AppDataDir, "settings.json");
        #endregion

        #region Member Function : File
        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(FilePath)) ?? new AppSettings();
            }
            catch (Exception ex)
            {
                AppLog.Error("設定讀取失敗，改用預設值", ex);
            }
            return new AppSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(AppLog.AppDataDir);
            string temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp, FilePath, true);
        }
        #endregion
    }
}
