using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Platform;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Telemetry;

namespace RemoteGameStreamer.Host.Diagnostics;

/// <summary>
/// Builds one zip with what's needed to diagnose a problem: recent logs, settings, PC and network
/// details and the current stream health. The host's private identity key and the pairing PIN are
/// never included. The zip does contain local IP addresses and log lines, so share it only with
/// people you trust.
/// </summary>
public static class DiagnosticsExporter
{
    public static string DefaultFileName() => $"OmniDeck-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    public static void Export(string zipPath, HostEngine engine, GameLibrary library, TelemetrySnapshot? telemetry)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        if (Directory.Exists(AppLog.Folder))
        {
            foreach (var log in new DirectoryInfo(AppLog.Folder).GetFiles("*.log").OrderByDescending(f => f.LastWriteTime).Take(7))
                AddText(zip, $"logs/{log.Name}", ReadShared(log.FullName));
        }
        if (File.Exists(AppPaths.SettingsFile)) AddText(zip, "settings.json", ReadShared(AppPaths.SettingsFile));
        if (File.Exists(SecureDesktop.HelperLog.PathName)) AddText(zip, "logs/secure-desktop-helper.log", ReadShared(SecureDesktop.HelperLog.PathName));
        AddText(zip, "system.txt", SystemReport());
        AddText(zip, "stream.txt", StreamReport(engine, library, telemetry));
        AddText(zip, "network.txt", NetworkReport());
    }

    private static string SystemReport()
    {
        var s = new StringBuilder();
        s.AppendLine($"OmniDeck {AppUpdater.Current}");
        s.AppendLine($"Windows {Environment.OSVersion.Version}  ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})");
        s.AppendLine($".NET {Environment.Version}");
        s.AppendLine($"Running as administrator: {new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)}");
        s.AppendLine($"CPU: {Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "?")}  ({Environment.ProcessorCount} threads)");
        s.AppendLine($"Memory: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024 * 1024.0):0.0} GB");
        s.AppendLine();
        s.AppendLine("Graphics adapters:");
        foreach (var a in Dxgi.Adapters()) s.AppendLine($"  [{a.Index}] {a.Name}  {a.Vendor}  {a.DedicatedMemory / (1024 * 1024)} MB");
        s.AppendLine("Monitors (capture order):");
        foreach (var o in Dxgi.CaptureOutputs())
            s.AppendLine($"  [{o.Index}] {o.DeviceName}  {DisplayControl.MonitorName(o.DeviceName)}  {DisplayControl.Current(o.DeviceName)}  attached={o.Attached}");
        s.AppendLine($"Virtual display: {DisplayControl.FindVirtualDisplay().Describe()}");
        s.AppendLine();
        s.AppendLine("Sound outputs:");
        foreach (var d in AudioControl.OutputDevices()) s.AppendLine($"  {(d.IsDefault ? "*" : " ")} {d.Name}");
        s.AppendLine();
        s.AppendLine($"FFmpeg beside OmniDeck: {File.Exists(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"))}");
        s.AppendLine($"Secure Desktop Helper: {SecureDesktop.SecureDesktopClient.Current?.Status.ToString() ?? "not checked"}");
        s.AppendLine($"PresentMon: {PresentMonReader.Locate() ?? "not installed"}");
        s.AppendLine($"ViGEmBus: {(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\ViGEmBus", "Start", null) != null ? "installed" : "not found")}");
        return s.ToString();
    }

    private static string StreamReport(HostEngine engine, GameLibrary library, TelemetrySnapshot? t)
    {
        var s = new StringBuilder();
        var status = engine.Status;
        s.AppendLine($"State: {status.State}");
        if (status.Problem != null) s.AppendLine($"Problem: {status.Problem}");
        s.AppendLine($"Encoder: {status.EncoderName ?? "—"}");
        if (status.Session is { } session)
        {
            var p = session.Parameters;
            s.AppendLine($"Stream: {p.Width}x{p.Height} {p.Fps} FPS {p.BitrateMbps} Mbps {p.Codec} ({p.Profile}), asked for {p.RequestedCodec} {p.RequestedFps} FPS, output {p.OutputIndex}");
        }
        if (engine.Health is { } h)
            s.AppendLine($"Health: {h.ActualFps:0}/{h.TargetFps} FPS  {h.Mbps:0.0} Mbps  frames below target {h.FramesBelowTarget}  send errors {h.SendErrors}  phone silent {h.PhoneSilenceMs} ms  {h.Connection}  ({h.ProfileSource})");
        s.AppendLine($"Automation: {engine.Automation.Status}");
        if (t != null)
        {
            s.AppendLine($"CPU {t.Hardware.CpuUsagePercent:0}% {t.Hardware.CpuTemperatureC:0}°C");
            foreach (var g in t.Hardware.Gpus) s.AppendLine($"GPU {g.Name}: {g.UsagePercent:0}% {g.TemperatureC:0}°C");
            s.AppendLine($"Game FPS: {t.GameFpsStatus}");
        }
        var games = library.Snapshot();
        s.AppendLine($"Library: {games.Count} games ({string.Join(", ", games.GroupBy(g => g.Source).Select(g => $"{g.Key} {g.Count()}"))})");
        return s.ToString();
    }

    private static string NetworkReport()
    {
        var s = new StringBuilder();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            var v4 = n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            s.AppendLine($"{n.Name} ({n.NetworkInterfaceType}, {n.Speed / 1_000_000} Mbps): {string.Join(", ", v4.Select(a => a.Address))}");
        }
        s.AppendLine();
        // Firewall rules only allow "Private" networks, so a Wi-Fi marked "Public" is the most common reason a phone can't connect.
        s.AppendLine(RunPowerShell(
            "Get-NetConnectionProfile | Format-Table -AutoSize Name,InterfaceAlias,NetworkCategory | Out-String -Width 200; " +
            "Get-NetFirewallRule | Where-Object { $_.DisplayName -match 'OmniDeck|Remote Game Streamer' } | Format-Table -AutoSize DisplayName,Enabled,Profile,Action | Out-String -Width 200"));
        return s.ToString();
    }

    private static string RunPowerShell(string command)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", command }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(15000))
            {
                p.Kill();
                return "(PowerShell took too long)";
            }
            return output.Result;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"(Couldn't run PowerShell: {ex.Message})";
        }
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void AddText(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), Encoding.UTF8);
        writer.Write(text);
    }
}
