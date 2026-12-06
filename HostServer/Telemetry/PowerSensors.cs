using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteGameStreamer.Host.Telemetry;

/// <summary>
/// CPU and GPU power draw, in watts, from sources that need no kernel driver of OmniDeck's own (anti-cheat
/// systems block those): the GPU makers' own driver libraries, Windows' energy meter, and HWiNFO's shared
/// memory when the user runs HWiNFO. Anything that isn't available reads as null, never a guess.
/// </summary>
public sealed class PowerSensors : IDisposable
{
    private readonly AmdGpuPower? _amd = AmdGpuPower.TryOpen();
    private readonly NvidiaGpuPower? _nvidia = NvidiaGpuPower.TryOpen();
    private readonly Pdh? _energyMeter = Pdh.TryOpen(@"\Energy Meter(*)\Power");
    private readonly HwInfoReader _hwinfo = new();

    /// <summary>Package power of the CPU: Windows' energy meter (Intel RAPL, some AMD), else HWiNFO.</summary>
    public double? CpuWatts()
    {
        if (_energyMeter?.Read() is { Count: > 0 } meters)
        {
            // RAPL_Package0_PKG is the whole package; PP0 (cores), PP1 (graphics) and DRAM are parts of it or beside it.
            double mw = meters.Where(m => m.Name.Contains("PKG", StringComparison.OrdinalIgnoreCase)).Sum(m => m.Value);
            if (mw > 0) return Math.Round(mw / 1000, 1);
        }
        return _hwinfo.Read("CPU Package Power") ?? _hwinfo.Read("CPU PPT");
    }

    /// <summary>
    /// CPU temperature from HWiNFO, for PCs where Windows has none (most AMD Ryzen desktops). Tctl/Tdie is the
    /// Ryzen reading fan curves use; CPU Package is Intel's.
    /// </summary>
    public double? CpuTemperatureC()
    {
        var t = _hwinfo.Read("CPU (Tctl/Tdie)", HwInfoReader.TemperatureType) ?? _hwinfo.Read("CPU Package", HwInfoReader.TemperatureType);
        return t is > 5 and < 125 ? t : null;
    }

    /// <summary>The card's power, by adapter name (as DXGI reports it) and vendor.</summary>
    public double? GpuWatts(string adapterName, string vendor) => vendor switch
    {
        "AMD" => _amd?.Watts(adapterName),
        "NVIDIA" => _nvidia?.Watts(adapterName),
        _ => null,
    } ?? _hwinfo.Read("GPU Power") ?? _hwinfo.Read("Total Board Power");

    public void Dispose()
    {
        _amd?.Dispose();
        _nvidia?.Dispose();
        _energyMeter?.Dispose();
        _hwinfo.Dispose();
    }
}

/// <summary>AMD Radeon power through ADL (atiadlxx.dll), the library AMD's own driver and Adrenalin use.</summary>
internal sealed class AmdGpuPower : IDisposable
{
    private const int AdapterInfoSize = 1572; // AdapterInfo, as laid out in adl_structures.h
    private const int MaxSensors = 256;       // ADL_PMLOG_MAX_SENSORS
    private const int OutputSize = 4 + MaxSensors * 8;
    // PMLog sensor ids. Total board power on current cards (seen on an RX 9070 XT tracking load); ASIC power on
    // older ones; graphics-core power as a last resort.
    private static readonly int[] PowerSensors = { 73, 23, 30 };

    private delegate IntPtr Malloc(int size);
    private static readonly Malloc Allocate = size => Marshal.AllocHGlobal(size); // kept alive: ADL holds on to it

    private IntPtr _context;
    private readonly List<(int Index, string Name)> _adapters = new();
    private readonly IntPtr _output = Marshal.AllocHGlobal(OutputSize);

    private AmdGpuPower() { }

    public static AmdGpuPower? TryOpen()
    {
        var amd = new AmdGpuPower();
        try
        {
            if (ADL2_Main_Control_Create(Allocate, 1, out amd._context) != 0 || ADL2_Adapter_NumberOfAdapters_Get(amd._context, out int count) != 0 || count <= 0)
            {
                amd.Dispose();
                return null;
            }
            IntPtr info = Marshal.AllocHGlobal(AdapterInfoSize * count);
            try
            {
                Zero(info, AdapterInfoSize * count);
                if (ADL2_Adapter_AdapterInfo_Get(amd._context, info, AdapterInfoSize * count) == 0)
                {
                    var seenBus = new HashSet<int>();
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr p = info + i * AdapterInfoSize;
                        int index = Marshal.ReadInt32(p, 4), bus = Marshal.ReadInt32(p, 264), vendor = Marshal.ReadInt32(p, 276);
                        // One entry per display output: keep the first of each physical card.
                        if (vendor != 1002 || !seenBus.Add(bus)) continue;
                        amd._adapters.Add((index, Marshal.PtrToStringAnsi(p + 280)?.Trim() ?? ""));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(info);
            }
            if (amd._adapters.Count > 0) return amd;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        amd.Dispose();
        return null;
    }

    public double? Watts(string adapterName)
    {
        // Match the DXGI adapter by name; with a single Radeon there's nothing to choose.
        var adapter = _adapters.FirstOrDefault(a => string.Equals(a.Name, adapterName, StringComparison.OrdinalIgnoreCase));
        if (adapter.Name == null && _adapters.Count == 1) adapter = _adapters[0];
        if (adapter.Name == null) return null;
        try
        {
            Zero(_output, OutputSize);
            Marshal.WriteInt32(_output, 0, OutputSize);
            if (ADL2_New_QueryPMLogData_Get(_context, adapter.Index, _output) != 0) return null;
            foreach (int sensor in PowerSensors)
            {
                bool supported = Marshal.ReadInt32(_output, 4 + sensor * 8) != 0;
                int value = Marshal.ReadInt32(_output, 8 + sensor * 8);
                if (supported && value is > 0 and < 2000) return value;
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or AccessViolationException) { }
        return null;
    }

    private static void Zero(IntPtr p, int size)
    {
        for (int i = 0; i < size; i += 4) Marshal.WriteInt32(p, i, 0);
    }

    public void Dispose()
    {
        if (_context != IntPtr.Zero)
        {
            try { ADL2_Main_Control_Destroy(_context); } catch (EntryPointNotFoundException) { }
            _context = IntPtr.Zero;
        }
        Marshal.FreeHGlobal(_output);
    }

    [DllImport("atiadlxx.dll")] private static extern int ADL2_Main_Control_Create(Malloc callback, int connectedOnly, out IntPtr context);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Main_Control_Destroy(IntPtr context);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context, IntPtr info, int size);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int adapterIndex, IntPtr output);
}

/// <summary>NVIDIA GeForce power through NVML (nvml.dll), which ships with the driver (nvidia-smi uses it).</summary>
internal sealed class NvidiaGpuPower : IDisposable
{
    private readonly List<(IntPtr Handle, string Name)> _devices = new();
    private bool _open;

    public static NvidiaGpuPower? TryOpen()
    {
        try
        {
            if (nvmlInit_v2() != 0) return null;
            var nv = new NvidiaGpuPower { _open = true };
            if (nvmlDeviceGetCount_v2(out uint count) == 0)
            {
                for (uint i = 0; i < count; i++)
                {
                    if (nvmlDeviceGetHandleByIndex_v2(i, out IntPtr handle) != 0) continue;
                    var name = new StringBuilder(96);
                    nvmlDeviceGetName(handle, name, (uint)name.Capacity);
                    nv._devices.Add((handle, name.ToString().Trim()));
                }
            }
            if (nv._devices.Count > 0) return nv;
            nv.Dispose();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        return null;
    }

    public double? Watts(string adapterName)
    {
        // DXGI says "NVIDIA GeForce RTX 4070", NVML may say the same or drop the "NVIDIA " prefix.
        var device = _devices.FirstOrDefault(d => adapterName.EndsWith(d.Name, StringComparison.OrdinalIgnoreCase) || d.Name.EndsWith(adapterName, StringComparison.OrdinalIgnoreCase));
        if (device.Name == null && _devices.Count == 1) device = _devices[0];
        if (device.Name == null) return null;
        try
        {
            return nvmlDeviceGetPowerUsage(device.Handle, out uint milliwatts) == 0 && milliwatts > 0 ? Math.Round(milliwatts / 1000.0, 1) : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (!_open) return;
        _open = false;
        try { nvmlShutdown(); } catch (EntryPointNotFoundException) { }
    }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll", CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
}

/// <summary>
/// Readings HWiNFO publishes when its "Shared Memory Support" option is on. Read-only and in user mode:
/// OmniDeck just looks at the named memory HWiNFO already shares. Silent when HWiNFO isn't running.
/// </summary>
internal sealed class HwInfoReader : IDisposable
{
    private const string MapName = @"Global\HWiNFO_SENS_SM2";
    private const uint Signature = 0x53695748; // "HWiS"
    private const int LabelOffset = 12, LabelSize = 128, UnitOffset = 12 + 128 + 128, ValueOffset = 12 + 128 + 128 + 16;
    public const uint TemperatureType = 1, PowerType = 5;

    private DateTime _nextTry;

    /// <summary>The current value of the first reading of <paramref name="type"/> (power unless told otherwise) whose original label is <paramref name="label"/>.</summary>
    public double? Read(string label, uint type = PowerType)
    {
        if (DateTime.UtcNow < _nextTry) return null;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != Signature) return null;
            // Header (packed): signature, version, revision, poll time (8), sensor offset/size/count, reading offset/size/count.
            uint readingOffset = view.ReadUInt32(32), readingSize = view.ReadUInt32(36), readings = view.ReadUInt32(40);
            var bytes = new byte[LabelSize];
            for (uint i = 0; i < Math.Min(readings, 4096u); i++)
            {
                long at = readingOffset + i * (long)readingSize;
                if (view.ReadUInt32(at) != type) continue;
                view.ReadArray(at + LabelOffset, bytes, 0, LabelSize);
                int end = Array.IndexOf(bytes, (byte)0);
                if (!string.Equals(Encoding.ASCII.GetString(bytes, 0, end < 0 ? LabelSize : end).Trim(), label, StringComparison.OrdinalIgnoreCase)) continue;
                double value = view.ReadDouble(at + ValueOffset);
                return value is > 0 and < 2000 ? Math.Round(value, 1) : null;
            }
            return null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _nextTry = DateTime.UtcNow.AddSeconds(10); // not running: look again now and then, not every second
            return null;
        }
    }

    public void Dispose() { }
}
