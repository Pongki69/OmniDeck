using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteGameStreamer.Host.SecureDesktop;

/// <summary>
/// The Windows service (LocalSystem). It does nothing but keep one <see cref="DesktopAgent"/> running in
/// the session at the physical console, restarting it after sign-in, user switching or a crash. Services
/// live in session 0 and can't see any desktop themselves, which is why the agent exists.
/// </summary>
public static class HelperService
{
    private static IntPtr _statusHandle;
    private static Native.SERVICE_STATUS _status;
    private static readonly ManualResetEventSlim Stop = new();
    private static readonly AutoResetEvent Wake = new(false);
    // Kept alive for as long as Windows may call them.
    private static readonly Native.ServiceMain MainDelegate = ServiceMain;
    private static readonly Native.ServiceControlHandler HandlerDelegate = Handler;

    public static int Run()
    {
        var table = new[]
        {
            new Native.SERVICE_TABLE_ENTRY { lpServiceName = HelperProtocol.ServiceName, lpServiceProc = Marshal.GetFunctionPointerForDelegate(MainDelegate) },
            new Native.SERVICE_TABLE_ENTRY(),
        };
        if (Native.StartServiceCtrlDispatcherW(table)) return 0;
        HelperLog.Write($"Service: must be started by Windows, not by hand ({new Win32Exception().Message}).");
        return 1;
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _statusHandle = Native.RegisterServiceCtrlHandlerExW(HelperProtocol.ServiceName, HandlerDelegate, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero) return;
        Report(Native.ServiceRunning);
        HelperLog.Write("Service: running.");

        AgentProcess? agent = null;
        int failures = 0;
        try
        {
            while (!Stop.IsSet)
            {
                uint session = Native.WTSGetActiveConsoleSessionId();
                if (agent != null && (agent.HasExited || agent.Session != session))
                {
                    HelperLog.Write(agent.HasExited ? $"Service: agent ended (exit code {agent.ExitCode})." : "Service: console session changed.");
                    if (agent.HasExited && agent.ExitCode != 0) failures++;
                    agent.Dispose();
                    agent = null;
                }
                if (agent == null && session != Native.NoSession)
                {
                    try
                    {
                        agent = AgentProcess.Start(session);
                        HelperLog.Write($"Service: started the agent in session {session}.");
                    }
                    catch (Win32Exception ex)
                    {
                        failures++;
                        HelperLog.Write($"Service: couldn't start the agent in session {session}: {ex.Message}");
                    }
                }
                else if (agent != null)
                {
                    failures = 0;
                }

                // Back off if the agent keeps failing, so a broken install can't spin the CPU.
                int wait = Math.Min(2000 * (1 << Math.Min(failures, 4)), 30_000);
                WaitHandle.WaitAny(new[] { Stop.WaitHandle, Wake }, wait);
            }
        }
        finally
        {
            agent?.Dispose();
            HelperLog.Write("Service: stopped.");
            Report(Native.ServiceStopped);
        }
    }

    private static uint Handler(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        switch (control)
        {
            case Native.ServiceControlStop:
            case Native.ServiceControlShutdown:
                Report(Native.ServiceStopPending);
                Stop.Set();
                return 0;
            case Native.ServiceControlSessionChange:
                Wake.Set(); // sign-in, sign-out, user switch: re-check straight away
                return 0;
            case Native.ServiceControlInterrogate:
                return 0;
            default:
                return 120; // ERROR_CALL_NOT_IMPLEMENTED
        }
    }

    private static void Report(uint state)
    {
        _status.dwServiceType = Native.ServiceWin32OwnProcess;
        _status.dwCurrentState = state;
        _status.dwControlsAccepted = state == Native.ServiceRunning
            ? Native.ServiceAcceptStop | Native.ServiceAcceptShutdown | Native.ServiceAcceptSessionChange
            : 0;
        _status.dwWin32ExitCode = 0;
        _status.dwWaitHint = state == Native.ServiceStopPending ? 5000u : 0u;
        _status.dwCheckPoint = state == Native.ServiceStopPending ? _status.dwCheckPoint + 1 : 0;
        Native.SetServiceStatus(_statusHandle, ref _status);
    }

    /// <summary>The agent: this same program, as SYSTEM, in the user's session, on the normal desktop.</summary>
    private sealed class AgentProcess : IDisposable
    {
        private readonly IntPtr _job, _process;
        public uint Session { get; }

        private AgentProcess(IntPtr job, IntPtr process, uint session)
        {
            _job = job;
            _process = process;
            Session = session;
        }

        public bool HasExited => Native.WaitForSingleObject(_process, 0) == 0;
        public uint ExitCode => Native.GetExitCodeProcess(_process, out uint code) ? code : 0;

        public static AgentProcess Start(uint session)
        {
            string exe = Environment.ProcessPath ?? throw new Win32Exception(2);
            IntPtr own = IntPtr.Zero, token = IntPtr.Zero, job = IntPtr.Zero;
            try
            {
                if (!Native.OpenProcessToken(Native.GetCurrentProcess(), Native.TokenDuplicate | Native.TokenQuery | Native.TokenAssignPrimary | Native.TokenAdjustDefault | Native.TokenAdjustSessionId, out own))
                    throw new Win32Exception();
                if (!Native.DuplicateTokenEx(own, Native.MaximumAllowed, IntPtr.Zero, Native.SecurityImpersonation, Native.TokenPrimary, out token))
                    throw new Win32Exception();
                if (!Native.SetTokenInformation(token, Native.TokenSessionIdClass, ref session, sizeof(uint)))
                    throw new Win32Exception();

                job = Native.CreateKillOnCloseJob();
                var startup = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\default" };
                var commandLine = new StringBuilder(CommandLine.Join(new[] { exe, HelperProtocol.AgentArgument }));
                if (!Native.CreateProcessAsUserW(token, exe, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                        Native.CreateNoWindow | Native.CreateSuspended | Native.CreateUnicodeEnvironment, IntPtr.Zero,
                        Path.GetDirectoryName(exe), ref startup, out var info))
                    throw new Win32Exception();

                Native.AssignProcessToJobObject(job, info.hProcess);
                Native.ResumeThread(info.hThread);
                Native.CloseHandle(info.hThread);
                var agent = new AgentProcess(job, info.hProcess, session);
                job = IntPtr.Zero;
                return agent;
            }
            finally
            {
                if (job != IntPtr.Zero) Native.CloseHandle(job);
                if (token != IntPtr.Zero) Native.CloseHandle(token);
                if (own != IntPtr.Zero) Native.CloseHandle(own);
            }
        }

        public void Dispose()
        {
            Native.TerminateProcess(_process, 0);
            Native.WaitForSingleObject(_process, 3000);
            Native.CloseHandle(_job);
            Native.CloseHandle(_process);
        }
    }
}
