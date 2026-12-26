using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentDesk.Sessions
{
    /// <summary>程序快照的一筆。Exe 是執行檔名稱（不含路徑）。</summary>
    public record ProcessEntry(int Pid, int ParentPid, string Exe);

    /// <summary>讀其他程序的資訊。只讀，絕不修改或附加到其他程序；讀不到（權限不足、程序剛結束）一律回傳 null。</summary>
    public static class NativeProcess
    {
        #region Member Function : Snapshot
        public static List<ProcessEntry> Snapshot()
        {
            List<ProcessEntry> list = new List<ProcessEntry>();
            IntPtr snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
            if (snap == InvalidHandle)
                throw new InvalidOperationException($"無法取得程序清單（錯誤 {Marshal.GetLastWin32Error()}）");
            try
            {
                ProcessEntry32 entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
                if (Process32FirstW(snap, ref entry))
                {
                    do
                        list.Add(new ProcessEntry((int)entry.ProcessId, (int)entry.ParentProcessId, entry.ExeFile));
                    while (Process32NextW(snap, ref entry));
                }
            }
            finally
            {
                CloseHandle(snap);
            }
            return list;
        }
        #endregion

        #region Member Function : Details
        /// <summary>建立時間（FILETIME，UTC）。用來防 PID 重用：Claude 的 procStart 也是這個值。</summary>
        public static long? GetCreationTime(int pid)
        {
            IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
            if (h == IntPtr.Zero)
                return null;
            try
            {
                return GetProcessTimes(h, out long created, out _, out _, out _) ? created : null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static string? GetImagePath(int pid)
        {
            IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
            if (h == IntPtr.Zero)
                return null;
            try
            {
                StringBuilder path = new StringBuilder(1024);
                int size = path.Capacity;
                return QueryFullProcessImageNameW(h, 0, path, ref size) ? path.ToString() : null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        /// <summary>
        /// 從 PEB 讀目前的工作目錄。shell（pwsh）的 PEB 不會跟著 Set-Location 更新，所以要讀 CLI 程序本身的。
        /// 偏移量只適用於 64 位元程序。
        /// </summary>
        public static string? GetCurrentDirectory(int pid)
        {
            if (IntPtr.Size != 8)
                return null;

            IntPtr h = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, (uint)pid);
            if (h == IntPtr.Zero)
                return null;
            try
            {
                ProcessBasicInformation info = new ProcessBasicInformation();
                if (NtQueryInformationProcess(h, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0)
                    return null;
                IntPtr parameters = ReadPointer(h, info.PebBaseAddress + PebProcessParameters);
                return parameters == IntPtr.Zero ? null : ReadUnicodeString(h, parameters + ParametersCurrentDirectory);
            }
            finally
            {
                CloseHandle(h);
            }
        }

        private static IntPtr ReadPointer(IntPtr h, IntPtr address)
        {
            byte[] buffer = new byte[8];
            return ReadProcessMemory(h, address, buffer, (IntPtr)buffer.Length, out _) ? (IntPtr)BitConverter.ToInt64(buffer, 0) : IntPtr.Zero;
        }

        // UNICODE_STRING：Length（位元組）、MaximumLength、對齊、Buffer
        private static string? ReadUnicodeString(IntPtr h, IntPtr address)
        {
            byte[] header = new byte[16];
            if (!ReadProcessMemory(h, address, header, (IntPtr)header.Length, out _))
                return null;
            int length = BitConverter.ToUInt16(header, 0);
            IntPtr buffer = (IntPtr)BitConverter.ToInt64(header, 8);
            if (length == 0 || buffer == IntPtr.Zero)
                return null;

            byte[] text = new byte[length];
            return ReadProcessMemory(h, buffer, text, (IntPtr)length, out _) ? Encoding.Unicode.GetString(text) : null;
        }
        #endregion

        #region Member Function : Native
        private const uint Th32csSnapProcess = 0x00000002;
        private const uint ProcessQueryInformation = 0x0400;
        private const uint ProcessVmRead = 0x0010;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int PebProcessParameters = 0x20;          // PEB.ProcessParameters（x64）
        private const int ParametersCurrentDirectory = 0x38;    // RTL_USER_PROCESS_PARAMETERS.CurrentDirectory.DosPath（x64）
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry32
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int PriClassBase;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string ExeFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessBasicInformation
        {
            public IntPtr Reserved1;
            public IntPtr PebBaseAddress;
            public IntPtr Reserved2;
            public IntPtr Reserved3;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessBasicInformation info, int length, out int returned);

        [DllImport("kernel32.dll")]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);
        #endregion
    }
}
