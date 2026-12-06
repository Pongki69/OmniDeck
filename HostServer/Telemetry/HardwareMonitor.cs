using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using RemoteGameStreamer.Host.Platform;

namespace RemoteGameStreamer.Host.Telemetry;

public sealed record GpuReading(string Name, string Vendor, double? UsagePercent, double? TemperatureC, double? PowerW = null);

public sealed record HardwareReading(double? CpuUsagePercent, double? CpuTemperatureC, IReadOnlyList<GpuReading> Gpus, double? CpuPowerW = null)
{
    public static readonly HardwareReading Empty = new(null, null, Array.Empty<GpuReading>());
}

/// <summary>
/// CPU and GPU load and temperature from what Windows itself exposes (performance counters and
/// the graphics-kernel adapter query Task Manager uses). No extra driver is installed: kernel
/// sensor drivers such as WinRing0 are blocked by anti-cheat systems, so they are deliberately not used.
/// A sensor Windows doesn't expose shows as unavailable instead of a guess.
/// </summary>
public sealed class HardwareMonitor : IDisposable
{
    private readonly Pdh? _gpuEngines = Pdh.TryOpen(@"\GPU Engine(*)\Utilization Percentage");
    private readonly Pdh? _thermal = Pdh.TryOpen(@"\Thermal Zone Information(*)\Temperature");
    private readonly IReadOnlyList<GpuAdapter> _adapters = Dxgi.Adapters();
    private readonly KernelGpu _kernel = new();
    private readonly PowerSensors _power = new();
    private long _idle, _kernelTime, _user;

    public HardwareMonitor()
    {
        GetSystemTimes(out _idle, out _kernelTime, out _user);
    }

    /// <summary>Takes a reading. Call about once a second: usage is measured since the previous call.</summary>
    public HardwareReading Sample()
    {
        double? cpu = null;
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = (kernel - _kernelTime) + (user - _user); // kernel time includes idle time
            if (total > 0) cpu = Math.Clamp(100.0 * (1 - (double)(idle - _idle) / total), 0, 100);
            (_idle, _kernelTime, _user) = (idle, kernel, user);
        }

        var usageByLuid = GpuUsageByLuid();
        var temps = _kernel.TemperaturesByLuid();
        var gpus = _adapters
            .Where(a => a.VendorId != 0x1414) // Microsoft Basic Render Driver
            .Select(a => new GpuReading(a.Name, a.Vendor,
                usageByLuid.TryGetValue(a.Luid, out var u) ? u : null,
                temps.TryGetValue(a.Luid, out var t) ? t : null,
                _power.GpuWatts(a.Name, a.Vendor)))
            .ToArray();

        return new HardwareReading(cpu, CpuTemperature(), gpus, _power.CpuWatts());
    }

    /// <summary>Like Task Manager: the busiest engine type (3D, video encode, copy…) of each adapter.</summary>
    private Dictionary<long, double> GpuUsageByLuid()
    {
        var result = new Dictionary<long, double>();
        if (_gpuEngines?.Read() is not { } items) return result;
        var perEngineType = new Dictionary<(long, string), double>();
        foreach (var (name, value) in items)
        {
            var m = EngineName().Match(name);
            if (!m.Success) continue;
            long luid = (long.Parse(m.Groups["hi"].Value, NumberStyles.HexNumber) << 32) | long.Parse(m.Groups["lo"].Value, NumberStyles.HexNumber);
            var key = (luid, m.Groups["type"].Value);
            perEngineType[key] = perEngineType.GetValueOrDefault(key) + value;
        }
        foreach (var ((luid, _), sum) in perEngineType)
            result[luid] = Math.Min(100, Math.Max(result.GetValueOrDefault(luid), sum));
        return result;
    }

    /// <summary>The warmest ACPI thermal zone, else HWiNFO's reading. Many desktop boards report a fixed or missing zone.</summary>
    private double? CpuTemperature()
    {
        if (_thermal?.Read() is not { Count: > 0 } zones) return _power.CpuTemperatureC();
        double kelvin = zones.Max(z => z.Value);
        double celsius = kelvin - 273.15;
        return celsius is > 5 and < 125 ? Math.Round(celsius, 1) : _power.CpuTemperatureC();
    }

    private static readonly Regex EngineNameRegex = new(@"luid_0x(?<hi>[0-9A-Fa-f]+)_0x(?<lo>[0-9A-Fa-f]+).*engtype_(?<type>.+)$", RegexOptions.Compiled);
    private static Regex EngineName() => EngineNameRegex;

    public void Dispose()
    {
        _gpuEngines?.Dispose();
        _thermal?.Dispose();
        _kernel.Dispose();
        _power.Dispose();
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}

/// <summary>A Windows performance-counter query for one wildcard counter path.</summary>
internal sealed class Pdh : IDisposable
{
    private const uint MoreData = 0x800007D2;
    private const uint FormatDouble = 0x200, NoCap100 = 0x8000;

    private IntPtr _query, _counter;

    private Pdh(IntPtr query, IntPtr counter)
    {
        _query = query;
        _counter = counter;
        PdhCollectQueryData(_query); // rate counters need a first sample
    }

    public static Pdh? TryOpen(string path)
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out var q) != 0) return null;
        if (PdhAddEnglishCounter(q, path, IntPtr.Zero, out var c) != 0)
        {
            PdhCloseQuery(q);
            return null;
        }
        return new Pdh(q, c);
    }

    /// <summary>All instances' current values, or null if the counter couldn't be read.</summary>
    public List<(string Name, double Value)>? Read()
    {
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return null;
        uint size = 0;
        uint status = PdhGetFormattedCounterArray(_counter, FormatDouble | NoCap100, ref size, out _, IntPtr.Zero);
        if (status != MoreData || size == 0) return null;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(_counter, FormatDouble | NoCap100, ref size, out uint count, buffer) != 0) return null;
            // PDH_FMT_COUNTERVALUE_ITEM: name pointer, then { status u32, (padding), double }.
            int valueOffset = (IntPtr.Size + 4 + 7) & ~7;
            int itemSize = valueOffset + 8;
            var list = new List<(string, double)>((int)count);
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * itemSize;
                uint cstatus = (uint)Marshal.ReadInt32(item, IntPtr.Size);
                if (cstatus > 1) continue; // only "valid" and "new" data
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, valueOffset));
                list.Add((name, value));
            }
            return list;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = _counter = IntPtr.Zero;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}

/// <summary>
/// GPU temperature from the Windows graphics kernel (the source of Task Manager's "GPU temperature").
/// Works for NVIDIA and AMD dedicated GPUs on recent drivers; reports nothing when the driver doesn't.
/// </summary>
internal sealed class KernelGpu : IDisposable
{
    private const int AdapterPerfData = 62; // KMTQAITYPE_ADAPTERPERFDATA
    private const int PerfDataSize = 64;
    private const int TemperatureOffset = 56; // ULONG Temperature, in tenths of a degree Celsius

    private readonly List<(uint Handle, long Luid)> _adapters = new();

    public KernelGpu()
    {
        try
        {
            var e = new ENUMADAPTERS2();
            if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0) return;
            int itemSize = Marshal.SizeOf<ADAPTERINFO>();
            e.pAdapters = Marshal.AllocHGlobal(itemSize * (int)e.NumAdapters);
            try
            {
                if (D3DKMTEnumAdapters2(ref e) != 0) return;
                for (int i = 0; i < e.NumAdapters; i++)
                {
                    var info = Marshal.PtrToStructure<ADAPTERINFO>(e.pAdapters + i * itemSize);
                    _adapters.Add((info.hAdapter, ((long)info.LuidHigh << 32) | info.LuidLow));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(e.pAdapters);
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Windows older than 10 version 1803: no GPU temperatures.
        }
    }

    public Dictionary<long, double> TemperaturesByLuid()
    {
        var result = new Dictionary<long, double>();
        IntPtr data = Marshal.AllocHGlobal(PerfDataSize);
        try
        {
            foreach (var (handle, luid) in _adapters)
            {
                for (int i = 0; i < PerfDataSize; i++) Marshal.WriteByte(data, i, 0);
                var q = new QUERYADAPTERINFO { hAdapter = handle, Type = AdapterPerfData, pPrivateDriverData = data, PrivateDriverDataSize = PerfDataSize };
                if (D3DKMTQueryAdapterInfo(ref q) != 0) continue;
                uint deci = (uint)Marshal.ReadInt32(data, TemperatureOffset);
                if (deci is > 0 and < 1500) result[luid] = deci / 10.0;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
        return result;
    }

    public void Dispose()
    {
        foreach (var (handle, _) in _adapters)
        {
            var close = new CLOSEADAPTER { hAdapter = handle };
            D3DKMTCloseAdapter(ref close);
        }
        _adapters.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ADAPTERINFO { public uint hAdapter; public uint LuidLow; public int LuidHigh; public uint NumOfSources; public int bPrecisePresentRegionsPreferred; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pPrivateDriverData; public uint PrivateDriverDataSize; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CLOSEADAPTER { public uint hAdapter; }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 e);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO q);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER c);
}
