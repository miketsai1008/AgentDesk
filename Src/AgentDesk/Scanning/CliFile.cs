using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace AgentDesk.Scanning
{
    /// <summary>讀取 CLI 的檔案。CLI 可能正在寫入，所以一律允許他人讀寫，而且絕不在 CLI 的資料夾留下任何東西。</summary>
    public static class CliFile
    {
        #region Member Function : Read
        public static FileStream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        /// <summary>
        /// 把 SQLite 資料庫複製到 workDir 再查詢。
        /// 直接開原檔的話，即使唯讀，WAL 模式也可能在旁邊建立 -shm／-wal。
        /// </summary>
        public static void QueryCopy(string dbPath, string workDir, string sql, Action<SqliteDataReader> onRow)
        {
            string dir = Path.Combine(workDir, "db-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string copy = Path.Combine(dir, "copy.db");
                Copy(dbPath, copy);
                if (File.Exists(dbPath + "-wal"))
                    Copy(dbPath + "-wal", copy + "-wal");

                string connStr = new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString();
                using SqliteConnection conn = new SqliteConnection(connStr);
                conn.Open();
                using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                using SqliteDataReader reader = cmd.ExecuteReader();
                while (reader.Read())
                    onRow(reader);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static void Copy(string from, string to)
        {
            using FileStream src = OpenRead(from);
            using FileStream dst = File.Create(to);
            src.CopyTo(dst);
        }
        #endregion
    }
}
