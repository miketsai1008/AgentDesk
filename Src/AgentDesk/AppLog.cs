using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace AgentDesk
{
    /// <summary>寫到 %LOCALAPPDATA%\MCW\AgentDesk\Log，一天一個檔案。</summary>
    public static class AppLog
    {
        private static readonly object _lock = new object();

        /// <summary>log、快取與 WebView2 資料共用的根資料夾；測試會換成暫存資料夾。</summary>
        public static string AppDataDir { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MCW", "AgentDesk");

        #region Member Function : Write
        public static void Info(string message) => Write("INFO", message);

        public static void Error(string message, Exception ex) => Write("ERROR", $"{message}{Environment.NewLine}{ex}");

        private static void Write(string level, string message)
        {
            DateTime now = DateTime.Now;
            string line = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            try
            {
                string dir = Path.Combine(AppDataDir, "Log");
                lock (_lock)
                {
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log"), line);
                }
            }
            catch (Exception ex)
            {
                // log 寫不進去不該讓程式停下來
                Trace.WriteLine($"{line}{ex}");
            }
        }
        #endregion
    }
}
