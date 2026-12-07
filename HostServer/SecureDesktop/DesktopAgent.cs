using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using RemoteGameStreamer.Host.Capture;
using RemoteGameStreamer.Host.Input;

namespace RemoteGameStreamer.Host.SecureDesktop;

/// <summary>
/// Runs as SYSTEM in the signed-in user's session (started by <see cref="HelperService"/>). It watches
/// which desktop has input and serves one approved OmniDeck over a local pipe. It captures and types
/// only while the secure desktop (UAC prompt, lock screen) is showing; the normal desktop is left to
/// OmniDeck itself, which runs as the user.
/// </summary>
public sealed class DesktopAgent
{
    private const int MaxEventsPerMessage = 256;

    private readonly uint _session = Native.CurrentSession;
    private readonly BlockingCollection<InjectedInput[]> _input = new(boundedCapacity: 64);
    private readonly object _writeLock = new();
    private readonly object _captureLock = new();
    private StreamWriter? _writer;
    private volatile string _desktop = "Default";
    private CaptureProcess? _capture;

    public static int Run()
    {
        using (var identity = WindowsIdentity.GetCurrent())
        {
            if (!identity.IsSystem)
            {
                HelperLog.Write("Agent: refused to start because it isn't running as SYSTEM.");
                return 5;
            }
        }
        HelperLog.Write($"Agent: started in session {Native.CurrentSession}.");
        new DesktopAgent().Serve();
        return 0;
    }

    private void Serve()
    {
        new Thread(WatchDesktop) { IsBackground = true, Name = "DesktopWatch" }.Start();
        new Thread(InjectLoop) { IsBackground = true, Name = "SecureInput" }.Start();

        while (true)
        {
            try
            {
                using var pipe = CreateServerPipe(HelperProtocol.PipeName(_session));
                pipe.WaitForConnection();
                if (!IsApprovedClient(pipe, out string? why))
                {
                    HelperLog.Write($"Agent: refused a client: {why}");
                    WriteLine(pipe, new HelperMessage { Type = HelperMessage.Refused, Error = why });
                    continue;
                }
                HelperLog.Write("Agent: OmniDeck connected.");
                Converse(pipe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
            {
                HelperLog.Write($"Agent: pipe error: {ex.Message}");
                Thread.Sleep(500);
            }
            finally
            {
                lock (_writeLock) _writer = null;
                StopCapture("client left");
            }
        }
    }

    /// <summary>
    /// The agent's end of the pipe. It must be overlapped (asynchronous): the agent reads OmniDeck's requests
    /// on one thread while another tells OmniDeck the desktop changed, and on a synchronous pipe handle
    /// Windows holds that write until the pending read finishes. OmniDeck then never heard that a UAC prompt
    /// was up and kept retrying its normal capture instead of switching to the helper.
    /// </summary>
    public static NamedPipeServerStream CreateServerPipe(string name)
    {
        // SYSTEM and administrators fully; the signed-in user may connect (the approval check comes next).
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 16 * 1024, 16 * 1024, security);
    }

    private bool IsApprovedClient(NamedPipeServerStream pipe, out string? why)
    {
        why = null;
        if (!Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid)) why = "couldn't identify the program";
        else if (Native.SessionOf(pid) != _session) why = "the program is in another Windows session";
        else if (Native.ProcessImagePath(pid) is not { } path) why = "couldn't find the program file";
        else if (TrustedClient.ReadApproved() is not { } approved) why = "no OmniDeck has been approved yet";
        else if (!approved.Matches(TrustedClient.Describe(path))) why = "this copy of OmniDeck changed since it was approved (approve it again in Settings)";
        return why == null;
    }

    private void Converse(NamedPipeServerStream pipe)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        lock (_writeLock) _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { NewLine = "\n" };
        SendDesktop(HelperMessage.Hello);

        while (reader.ReadLine() is { } line)
        {
            var message = HelperProtocol.Parse(line);
            switch (message?.Type)
            {
                case HelperMessage.Capture when message.Request is { } request:
                    StartCapture(request);
                    break;
                case HelperMessage.StopCapture:
                    StopCapture("OmniDeck asked");
                    break;
                case HelperMessage.Input when message.Events is { Length: > 0 and <= MaxEventsPerMessage } events && events.All(e => e.IsValid):
                    // To the secure desktop, or to a window running as administrator on the normal desktop
                    // (checked again just before sending). Never to the user's ordinary windows.
                    _input.TryAdd(events);
                    break;
            }
        }
        HelperLog.Write("Agent: OmniDeck disconnected.");
    }

    private void WatchDesktop()
    {
        while (true)
        {
            string name = Native.InputDesktopName() ?? "Winlogon"; // SYSTEM is only refused while Windows switches desktops
            if (!string.Equals(name, _desktop, StringComparison.OrdinalIgnoreCase))
            {
                _desktop = name;
                HelperLog.Write($"Agent: input desktop is now {name}.");
                if (!HelperMessage.IsSecure(name)) StopCapture("the normal desktop is back");
                SendDesktop(HelperMessage.Desktop);
            }
            Thread.Sleep(100);
        }
    }

    private void InjectLoop()
    {
        IntPtr attached = IntPtr.Zero;
        foreach (var events in _input.GetConsumingEnumerable())
        {
            bool secure = HelperMessage.IsSecure(_desktop);
            // The input desktop changes under us (UAC prompt, then lock screen...), so follow it each time.
            IntPtr desk = Native.AttachToInputDesktop();
            if (desk == IntPtr.Zero) continue;
            if (attached != IntPtr.Zero) Native.CloseDesktop(attached);
            attached = desk;
            // On the normal desktop, only for a window running as administrator: OmniDeck can reach the rest itself.
            if (!secure && Native.TargetIntegrity() < Native.HighIntegrity) continue;
            InputInjector.Send(events);
        }
    }

    private void SendDesktop(string type)
    {
        string name = _desktop;
        Send(new HelperMessage { Type = type, DesktopName = name, Secure = HelperMessage.IsSecure(name) });
    }

    private void Send(HelperMessage message)
    {
        lock (_writeLock)
        {
            if (_writer == null) return;
            try
            {
                _writer.WriteLine(HelperProtocol.Serialize(message));
                _writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _writer = null;
            }
        }
    }

    private static void WriteLine(Stream pipe, HelperMessage message)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(HelperProtocol.Serialize(message) + "\n");
            pipe.Write(bytes);
            pipe.Flush();
        }
        catch (IOException)
        {
            // The client went away; nothing to tell it.
        }
    }

    private void StartCapture(CaptureRequest request)
    {
        string? error = request.Problem;
        string ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (error == null && !HelperMessage.IsSecure(_desktop)) error = "the normal desktop is showing; OmniDeck captures that itself";
        if (error == null && !File.Exists(ffmpeg)) error = "ffmpeg.exe is missing from the helper folder (repair the helper in Settings)";
        if (error != null)
        {
            Send(new HelperMessage { Type = HelperMessage.CaptureEnded, Error = error });
            return;
        }

        lock (_captureLock)
        {
            _capture?.Dispose();
            try
            {
                // The agent builds the whole command itself; the request only carries numbers.
                var args = ScreenEncoder.BuildArguments(request.ToSettings(ffmpeg), request.Port);
                _capture = CaptureProcess.Start(ffmpeg, args, @"winsta0\Winlogon", OnCaptureExit);
                HelperLog.Write($"Agent: capturing the secure desktop ({request.Width}x{request.Height} at {request.Fps} fps).");
            }
            catch (Win32Exception ex)
            {
                _capture = null;
                HelperLog.Write($"Agent: couldn't start FFmpeg: {ex.Message}");
                Send(new HelperMessage { Type = HelperMessage.CaptureEnded, Error = $"couldn't start capture: {ex.Message}" });
            }
        }
    }

    private void OnCaptureExit(CaptureProcess process, uint exitCode)
    {
        lock (_captureLock)
        {
            if (_capture != process) return; // replaced or stopped on purpose
            _capture = null;
        }
        process.Dispose();
        HelperLog.Write($"Agent: FFmpeg ended (exit code {exitCode}).");
        Send(new HelperMessage { Type = HelperMessage.CaptureEnded, Error = exitCode == 0 ? null : $"capture stopped (FFmpeg exit code {exitCode})" });
    }

    private void StopCapture(string reason)
    {
        CaptureProcess? capture;
        lock (_captureLock)
        {
            capture = _capture;
            _capture = null;
        }
        if (capture == null) return;
        capture.Dispose();
        HelperLog.Write($"Agent: stopped capturing ({reason}).");
        Send(new HelperMessage { Type = HelperMessage.CaptureEnded });
    }
}

/// <summary>A child process on a chosen desktop, inside a job so it can't outlive whoever started it.</summary>
internal sealed class CaptureProcess : IDisposable
{
    private readonly IntPtr _job, _process;
    private int _disposed;

    private CaptureProcess(IntPtr job, IntPtr process)
    {
        _job = job;
        _process = process;
    }

    public static CaptureProcess Start(string exe, IEnumerable<string> args, string desktop, Action<CaptureProcess, uint> exited)
    {
        IntPtr job = Native.CreateKillOnCloseJob();
        var startup = new Native.STARTUPINFO { cb = System.Runtime.InteropServices.Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = desktop };
        var commandLine = new StringBuilder(CommandLine.Join(new[] { exe }.Concat(args)));
        if (!Native.CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                Native.CreateNoWindow | Native.CreateSuspended, IntPtr.Zero, Path.GetDirectoryName(exe), ref startup, out var info))
        {
            var error = new Win32Exception();
            Native.CloseHandle(job);
            throw error;
        }

        Native.AssignProcessToJobObject(job, info.hProcess);
        Native.ResumeThread(info.hThread);
        Native.CloseHandle(info.hThread);

        var capture = new CaptureProcess(job, info.hProcess);
        new Thread(() =>
        {
            Native.WaitForSingleObject(info.hProcess, 0xFFFFFFFF);
            if (Volatile.Read(ref capture._disposed) != 0) return;
            Native.GetExitCodeProcess(info.hProcess, out uint code);
            exited(capture, code);
        }) { IsBackground = true, Name = "CaptureWait" }.Start();
        return capture;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Native.TerminateProcess(_process, 0);
        Native.WaitForSingleObject(_process, 2000);
        Native.CloseHandle(_job); // kills anything FFmpeg started too
        Native.CloseHandle(_process);
    }
}
