using System.Runtime.InteropServices;
using System.Text;
using NetEngine.Core.Models;

namespace NetEngine.Core.Interop;

/// <summary>Fast process enumeration using Toolhelp32, with full image path and creation time when accessible.</summary>
public class ProcessMonitor
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, [Out] StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr hProcess, out FILETIME lpCreationTime, out FILETIME lpExitTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public virtual IReadOnlyList<ProcessInfo> Scan()
    {
        var result = new List<ProcessInfo>(256);
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == InvalidHandleValue || snapshot == IntPtr.Zero)
        {
            return result;
        }

        try
        {
            var entry = new PROCESSENTRY32W
            {
                dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>(),
                szExeFile = string.Empty,
            };

            if (!Process32FirstW(snapshot, ref entry))
            {
                return result;
            }

            do
            {
                var pid = (int)entry.th32ProcessID;
                if (pid <= 0)
                {
                    continue;
                }

                var name = entry.szExeFile ?? string.Empty;
                var path = string.Empty;
                var accessible = false;
                long creation = 0;

                var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (handle != IntPtr.Zero)
                {
                    try
                    {
                        var buffer = new StringBuilder(1024);
                        var size = buffer.Capacity;
                        if (QueryFullProcessImageNameW(handle, 0, buffer, ref size))
                        {
                            path = buffer.ToString(0, size);
                            accessible = true;
                        }

                        if (GetProcessTimes(handle, out var creationTime, out _, out _, out _))
                        {
                            creation = ((long)creationTime.dwHighDateTime << 32) | creationTime.dwLowDateTime;
                        }
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }

                result.Add(new ProcessInfo
                {
                    Pid = pid,
                    ParentPid = (int)entry.th32ParentProcessID,
                    Name = name,
                    Path = path,
                    PathAccessible = accessible,
                    CreationTimeFileTime = creation,
                });
            }
            while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return result;
    }
}
