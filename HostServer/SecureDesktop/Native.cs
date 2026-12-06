using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RemoteGameStreamer.Host.SecureDesktop;

/// <summary>Windows calls for desktops, sessions, services and child processes, kept in one place.</summary>
internal static class Native
{
    public const uint DesktopReadObjects = 0x0001, DesktopSwitchDesktop = 0x0100, GenericAll = 0x10000000;
    private const int UoiName = 2;

    /// <summary>
    /// Name of the desktop that receives input now: "Default" normally, "Winlogon" for UAC prompts and the
    /// lock screen. Null when Windows won't say, which for a normal app means the secure desktop is up.
    /// </summary>
    public static string? InputDesktopName()
    {
        IntPtr desk = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desk == IntPtr.Zero) return null;
        try
        {
            var name = new byte[256];
            return GetUserObjectInformationW(desk, UoiName, name, name.Length, out int needed) && needed > 2
                ? Encoding.Unicode.GetString(name, 0, needed - 2)
                : null;
        }
        finally
        {
            CloseDesktop(desk);
        }
    }

    /// <summary>
    /// True when this (non-SYSTEM) process is refused the input desktop, which is how Windows hides the
    /// secure desktop from normal apps. Other failures don't count, so a quirk can't stall streaming.
    /// </summary>
    public static bool InputDesktopBlocked()
    {
        const int AccessDenied = 5;
        IntPtr desk = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desk != IntPtr.Zero)
        {
            CloseDesktop(desk);
            return false;
        }
        return Marshal.GetLastWin32Error() == AccessDenied;
    }

    /// <summary>Moves the calling thread onto whatever desktop has input now (SYSTEM only on the secure desktop).</summary>
    public static IntPtr AttachToInputDesktop()
    {
        IntPtr desk = OpenInputDesktop(0, false, GenericAll);
        if (desk != IntPtr.Zero && !SetThreadDesktop(desk))
        {
            CloseDesktop(desk);
            return IntPtr.Zero;
        }
        return desk;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetThreadDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetUserObjectInformationW(IntPtr obj, int index, byte[] info, int length, out int needed);

    // ---------------- Sessions and processes ----------------

    public const uint NoSession = 0xFFFFFFFF;

    [DllImport("kernel32.dll")]
    public static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);


    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);

    /// <summary>Full path of a running process's program file, or null if Windows won't say.</summary>
    public static string? ProcessImagePath(uint processId)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            var name = new StringBuilder(1024);
            int size = name.Capacity;
            return QueryFullProcessImageNameW(process, 0, name, ref size) ? name.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    public static uint SessionOf(uint processId) => ProcessIdToSessionId(processId, out uint session) ? session : NoSession;

    public static uint CurrentSession => SessionOf((uint)Environment.ProcessId);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public uint dwProcessId, dwThreadId;
    }

    public const uint CreateNoWindow = 0x08000000, CreateUnicodeEnvironment = 0x00000400, CreateSuspended = 0x00000004;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref STARTUPINFO startup, out PROCESS_INFORMATION info);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcessAsUserW(IntPtr token, string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref STARTUPINFO startup, out PROCESS_INFORMATION info);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    // ---------------- Integrity: windows that run as administrator ----------------

    /// <summary>Windows' integrity levels: normal apps run at Medium, "Run as administrator" at High.</summary>
    public const int MediumIntegrity = 0x2000, HighIntegrity = 0x3000;
    private const int TokenIntegrityLevelClass = 25;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int needed);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    private static int? _ownIntegrity;

    /// <summary>This process's integrity level.</summary>
    public static int OwnIntegrity => _ownIntegrity ??= TokenIntegrity(GetCurrentProcess()) ?? MediumIntegrity;

    /// <summary>
    /// The highest integrity level among the windows that would get input now: the focused window and the
    /// one under the mouse. A window whose process can't even be looked at counts as higher than anything,
    /// since that's how an administrator's process looks to a normal one. 0 when there is no window.
    /// </summary>
    public static int TargetIntegrity()
    {
        int level = 0;
        IntPtr foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero) level = Math.Max(level, WindowIntegrity(foreground));
        if (GetCursorPos(out var cursor) && WindowFromPoint(cursor) is var under && under != IntPtr.Zero && under != foreground)
            level = Math.Max(level, WindowIntegrity(under));
        return level;
    }

    private static int WindowIntegrity(IntPtr window)
    {
        if (GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0) return 0;
        if (pid == (uint)Environment.ProcessId) return OwnIntegrity;
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return int.MaxValue;
        try
        {
            return TokenIntegrity(process) ?? int.MaxValue;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static int? TokenIntegrity(IntPtr process)
    {
        if (!OpenProcessToken(process, TokenQuery, out IntPtr token)) return null;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            GetTokenInformation(token, TokenIntegrityLevelClass, IntPtr.Zero, 0, out int needed);
            if (needed <= 0) return null;
            buffer = Marshal.AllocHGlobal(needed);
            if (!GetTokenInformation(token, TokenIntegrityLevelClass, buffer, needed, out _)) return null;
            IntPtr sid = Marshal.ReadIntPtr(buffer); // TOKEN_MANDATORY_LABEL.Label.Sid
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count == 0 ? null : Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            CloseHandle(token);
        }
    }

    // ---------------- Tokens ----------------

    public const uint TokenAssignPrimary = 0x0001, TokenDuplicate = 0x0002, TokenQuery = 0x0008, TokenAdjustDefault = 0x0080, TokenAdjustSessionId = 0x0100;
    public const uint MaximumAllowed = 0x02000000;
    public const int TokenSessionIdClass = 12, SecurityImpersonation = 2, TokenPrimary = 1;

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int impersonationLevel, int tokenType, out IntPtr newToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool SetTokenInformation(IntPtr token, int infoClass, ref uint info, int length);

    // ---------------- Job objects: children die with their parent ----------------

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    /// <summary>A job that kills everything in it when its last handle closes (including when this process dies).</summary>
    public static IntPtr CreateKillOnCloseJob()
    {
        IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = { LimitFlags = JobObjectLimitKillOnJobClose } };
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            CloseHandle(job);
            throw new Win32Exception();
        }
        return job;
    }

    // ---------------- Service control ----------------

    public const uint ScManagerConnect = 0x0001, ServiceQueryStatus = 0x0004;
    public const uint ServiceWin32OwnProcess = 0x10;
    public const uint ServiceStopped = 1, ServiceStartPending = 2, ServiceStopPending = 3, ServiceRunning = 4;
    public const uint ServiceAcceptStop = 0x1, ServiceAcceptShutdown = 0x4, ServiceAcceptSessionChange = 0x80;
    public const uint ServiceControlStop = 1, ServiceControlInterrogate = 4, ServiceControlShutdown = 5, ServiceControlSessionChange = 14;

    [StructLayout(LayoutKind.Sequential)]
    public struct SERVICE_STATUS
    {
        public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SERVICE_TABLE_ENTRY
    {
        public string? lpServiceName;
        public IntPtr lpServiceProc;
    }

    public delegate void ServiceMain(int argc, IntPtr argv);
    public delegate uint ServiceControlHandler(uint control, uint eventType, IntPtr eventData, IntPtr context);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool StartServiceCtrlDispatcherW(SERVICE_TABLE_ENTRY[] table);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr RegisterServiceCtrlHandlerExW(string name, ServiceControlHandler handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool SetServiceStatus(IntPtr handle, ref SERVICE_STATUS status);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr OpenServiceW(IntPtr manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool QueryServiceStatus(IntPtr service, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool CloseServiceHandle(IntPtr handle);

    /// <summary>The service's state (Running, Stopped…), or null if it isn't installed.</summary>
    public static uint? ServiceState(string name)
    {
        IntPtr manager = OpenSCManagerW(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero) return null;
        try
        {
            IntPtr service = OpenServiceW(manager, name, ServiceQueryStatus);
            if (service == IntPtr.Zero) return null;
            try
            {
                return QueryServiceStatus(service, out var status) ? status.dwCurrentState : null;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }
}
