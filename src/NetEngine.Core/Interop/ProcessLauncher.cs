using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace NetEngine.Core.Interop;

/// <summary>Creates a process suspended so a shim can be injected before its first instruction runs.</summary>
public static class ProcessLauncher
{
    private const uint CREATE_SUSPENDED = 0x00000004;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOW lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr hProcess, out FILETIME lpCreationTime, out FILETIME lpExitTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    public sealed class SuspendedProcess : IDisposable
    {
        public int Pid { get; init; }
        public long CreationTimeFileTime { get; init; }
        internal IntPtr ProcessHandle { get; init; }
        internal IntPtr ThreadHandle { get; init; }
        private bool _resumed;
        private bool _disposed;

        public void Resume()
        {
            if (_resumed || _disposed)
            {
                return;
            }

            _resumed = true;
            if (ResumeThread(ThreadHandle) == uint.MaxValue)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось запустить процесс (ResumeThread).");
            }
        }

        /// <summary>Waits for the process (which must already be resumed) and returns its exit code, or -1 on timeout.</summary>
        public int WaitForExit(int timeoutMs)
        {
            if (_disposed)
            {
                return -1;
            }

            if (WaitForSingleObject(ProcessHandle, (uint)Math.Max(0, timeoutMs)) != 0)
            {
                return -1;
            }

            return GetExitCodeProcess(ProcessHandle, out var code) ? unchecked((int)code) : -1;
        }

        public void Terminate()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                TerminateProcess(ProcessHandle, 1);
            }
            catch
            {
                // Best effort.
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (ProcessHandle != IntPtr.Zero)
            {
                CloseHandle(ProcessHandle);
            }

            if (ThreadHandle != IntPtr.Zero)
            {
                CloseHandle(ThreadHandle);
            }
        }
    }

    /// <summary>Starts the process suspended. Caller must either Resume() or Terminate()+Dispose() it.</summary>
    public static SuspendedProcess StartSuspended(string executablePath, string arguments, string? workingDirectory)
    {
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException("Исполняемый файл не найден.", executablePath);
        }

        var cwd = string.IsNullOrWhiteSpace(workingDirectory) ? Path.GetDirectoryName(executablePath) : workingDirectory;
        if (string.IsNullOrWhiteSpace(cwd) || !Directory.Exists(cwd))
        {
            cwd = Path.GetDirectoryName(executablePath);
        }

        var commandLine = new StringBuilder();
        commandLine.Append('"').Append(executablePath).Append('"');
        if (!string.IsNullOrWhiteSpace(arguments))
        {
            commandLine.Append(' ').Append(arguments);
        }

        var startup = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>() };
        var flags = CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT;
        if (!CreateProcessW(executablePath, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, cwd, ref startup, out var info))
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"Не удалось запустить «{Path.GetFileName(executablePath)}»: {new Win32Exception(error).Message}");
        }

        long creation = 0;
        if (GetProcessTimes(info.hProcess, out var creationTime, out _, out _, out _))
        {
            creation = ((long)creationTime.dwHighDateTime << 32) | creationTime.dwLowDateTime;
        }

        return new SuspendedProcess
        {
            Pid = info.dwProcessId,
            CreationTimeFileTime = creation,
            ProcessHandle = info.hProcess,
            ThreadHandle = info.hThread,
        };
    }
}
