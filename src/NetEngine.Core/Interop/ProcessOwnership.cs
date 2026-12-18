using System.Runtime.InteropServices;

namespace NetEngine.Core.Interop;

/// <summary>Checks whether a process token belongs to the same Windows user as NetEngine.</summary>
public static class ProcessOwnership
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenUser = 1;

    private static readonly IntPtr CurrentUserSid = LoadCurrentUserSid();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern uint GetLengthSid(IntPtr pSid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EqualSid(IntPtr pSid1, IntPtr pSid2);

    public static bool IsCurrentUser(int pid)
    {
        if (CurrentUserSid == IntPtr.Zero)
        {
            return false;
        }

        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!OpenProcessToken(process, TOKEN_QUERY, out var token))
            {
                return false;
            }

            try
            {
                return TokenUserEquals(token, CurrentUserSid);
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool TokenUserEquals(IntPtr token, IntPtr expectedSid)
    {
        GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out var needed);
        if (needed <= 0)
        {
            return false;
        }

        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetTokenInformation(token, TokenUser, buffer, needed, out _))
            {
                return false;
            }

            var sid = Marshal.ReadIntPtr(buffer);
            return sid != IntPtr.Zero && EqualSid(sid, expectedSid);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IntPtr LoadCurrentUserSid()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out var token))
        {
            return IntPtr.Zero;
        }

        try
        {
            GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out var needed);
            if (needed <= 0)
            {
                return IntPtr.Zero;
            }

            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!GetTokenInformation(token, TokenUser, buffer, needed, out _))
                {
                    return IntPtr.Zero;
                }

                var sourceSid = Marshal.ReadIntPtr(buffer);
                if (sourceSid == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }

                var length = checked((int)GetLengthSid(sourceSid));
                var copy = Marshal.AllocHGlobal(length);
                var bytes = new byte[length];
                Marshal.Copy(sourceSid, bytes, 0, length);
                Marshal.Copy(bytes, 0, copy, length);
                return copy;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }
}
