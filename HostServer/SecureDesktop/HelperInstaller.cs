using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace RemoteGameStreamer.Host.SecureDesktop;

/// <summary>
/// Installs, repairs and removes the helper. These run in an elevated copy of OmniDeck that Windows
/// asks the user to approve (the normal app never runs as administrator). Windows' UAC settings,
/// including "switch to the secure desktop when prompting", are left exactly as they are.
/// </summary>
public static class HelperInstaller
{
    public const int Ok = 0, NotAdmin = 5, Failed = 1, Cancelled = 1223;

    /// <summary>Copies OmniDeck to the helper folder, registers the service, approves the calling OmniDeck and starts the service.</summary>
    public static int Install()
    {
        if (!IsAdmin()) return NotAdmin;
        try
        {
            string source = AppContext.BaseDirectory;
            string client = Environment.ProcessPath ?? throw new InvalidOperationException("Couldn't find OmniDeck.exe.");
            string target = HelperProtocol.HelperFolder;
            HelperLog.Write($"Install: from {source}");

            StopService();
            CopyApp(source, target);
            string ffmpeg = Path.Combine(target, "ffmpeg.exe");
            if (!File.Exists(ffmpeg) && HostEngine.FindFfmpeg(null) is { } found) File.Copy(found, ffmpeg, overwrite: true);
            if (!File.Exists(ffmpeg)) HelperLog.Write("Install: ffmpeg.exe not found; the helper can type on the secure desktop but not show it.");

            string exe = Path.Combine(target, "OmniDeck.exe");
            string bin = CommandLine.Join(new[] { exe, HelperProtocol.ServiceArgument });
            bool exists = Native.ServiceState(HelperProtocol.ServiceName) != null;
            Sc(exists ? "config" : "create", HelperProtocol.ServiceName, "binPath=", bin, "start=", "auto", "obj=", "LocalSystem", "DisplayName=", HelperProtocol.ServiceDisplayName);
            Sc("description", HelperProtocol.ServiceName, "Lets OmniDeck show and answer Windows security prompts (UAC) and the lock screen from your phone. Only the approved OmniDeck can use it.");
            Sc("failure", HelperProtocol.ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/5000/restart/60000");

            var approved = TrustedClient.Describe(client) ?? throw new InvalidOperationException("Couldn't read OmniDeck's files to approve them.");
            approved.SaveAsApproved();
            Sc("start", HelperProtocol.ServiceName);
            HelperLog.Write($"Install: done; approved {approved.ExePath}.");
            return Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            HelperLog.Write($"Install failed: {ex.Message}");
            return Failed;
        }
    }

    public static int Remove()
    {
        if (!IsAdmin()) return NotAdmin;
        try
        {
            StopService();
            if (Native.ServiceState(HelperProtocol.ServiceName) != null) Sc("delete", HelperProtocol.ServiceName);
            TrustedClient.ForgetApproved();
            DeleteFolder(HelperProtocol.HelperFolder);
            HelperLog.Write("Remove: done.");
            return Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            HelperLog.Write($"Remove failed: {ex.Message}");
            return Failed;
        }
    }

    /// <summary>
    /// Runs this OmniDeck elevated with <paramref name="argument"/>. Windows shows its normal UAC prompt.
    /// Returns the exit code, or <see cref="Cancelled"/> if the user said no.
    /// </summary>
    public static Task<int> RunElevatedAsync(string argument) => Task.Run(() =>
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Couldn't find OmniDeck.exe.");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, argument) { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory })
                ?? throw new InvalidOperationException("Windows didn't start the installer.");
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Cancelled)
        {
            return Cancelled;
        }
    });

    public static string Describe(int exitCode) => exitCode switch
    {
        Ok => "Done.",
        Cancelled => "Cancelled: Windows didn't get administrator approval.",
        NotAdmin => "This needs administrator approval.",
        _ => $"It didn't work. Details are in {HelperLog.PathName}.",
    };

    private static bool IsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void StopService()
    {
        if (Native.ServiceState(HelperProtocol.ServiceName) is not { } state || state == Native.ServiceStopped) return;
        Sc("stop", HelperProtocol.ServiceName, allowFailure: true);
        for (int i = 0; i < 50 && Native.ServiceState(HelperProtocol.ServiceName) is { } s && s != Native.ServiceStopped; i++) Thread.Sleep(200);
    }

    private static void CopyApp(string source, string target)
    {
        source = Path.GetFullPath(source).TrimEnd('\\');
        target = Path.GetFullPath(target).TrimEnd('\\');
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return;
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            string dest = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            Retry(() => File.Copy(file, dest, overwrite: true));
        }

        // An exact copy: files left from an older OmniDeck would mix two builds. A self-contained build's
        // runtime files (hostfxr.dll…) next to a build that uses the installed .NET stop it from starting.
        foreach (string file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).ToList())
        {
            string relative = Path.GetRelativePath(target, file);
            if (string.Equals(relative, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase)) continue; // added by Install
            if (!File.Exists(Path.Combine(source, relative))) Retry(() => File.Delete(file));
        }
    }

    private static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        Retry(() => Directory.Delete(folder, recursive: true));
    }

    /// <summary>Files can stay locked for a moment after the service stops.</summary>
    private static void Retry(Action action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(300);
            }
        }
    }

    private static void Sc(params string[] args) => Sc(args, allowFailure: false);

    private static void Sc(string verb, string name, bool allowFailure) => Sc(new[] { verb, name }, allowFailure);

    private static void Sc(string[] args, bool allowFailure)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't run sc.exe.");
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 && !allowFailure)
            throw new InvalidOperationException($"sc {args[0]} failed ({p.ExitCode}): {output.Trim()}");
    }
}
