using System.Runtime.InteropServices;

namespace RemoteGameStreamer.Host.Platform;

public sealed record GpuAdapter(int Index, string Name, uint VendorId, long Luid, ulong DedicatedMemory)
{
    public string Vendor => VendorId switch { 0x10DE => "NVIDIA", 0x1002 => "AMD", 0x8086 => "Intel", _ => "Other" };
}

/// <summary>One monitor as DXGI (and therefore FFmpeg's ddagrab) sees it.</summary>
public sealed record GpuOutput(int Index, string DeviceName, int Left, int Top, int Width, int Height, bool Attached);

/// <summary>Read-only DXGI queries: graphics adapters and the monitors attached to them.</summary>
public static class Dxgi
{
    private const int NotFound = unchecked((int)0x887A0002);
    private const uint SoftwareAdapter = 2;

    public static IReadOnlyList<GpuAdapter> Adapters()
    {
        var list = new List<GpuAdapter>();
        WithFactory(f =>
        {
            for (uint i = 0; f.EnumAdapters1(i, out var adapter) != NotFound; i++)
            {
                try
                {
                    if (adapter.GetDesc1(out var d) != 0 || (d.Flags & SoftwareAdapter) != 0) continue;
                    list.Add(new GpuAdapter((int)i, d.Description.Trim(), d.VendorId,
                        ((long)d.LuidHigh << 32) | d.LuidLow, (ulong)d.DedicatedVideoMemory));
                }
                finally
                {
                    Marshal.ReleaseComObject(adapter);
                }
            }
        });
        return list;
    }

    /// <summary>
    /// Monitors on the first graphics adapter, in the order FFmpeg's ddagrab numbers them
    /// (ddagrab captures from adapter 0, and output_idx is the position in this list).
    /// </summary>
    public static IReadOnlyList<GpuOutput> CaptureOutputs()
    {
        var list = new List<GpuOutput>();
        WithFactory(f =>
        {
            if (f.EnumAdapters1(0, out var adapter) == NotFound) return;
            try
            {
                for (uint i = 0; adapter.EnumOutputs(i, out var output) != NotFound; i++)
                {
                    try
                    {
                        if (output.GetDesc(out var d) != 0) continue;
                        list.Add(new GpuOutput((int)i, d.DeviceName, d.Left, d.Top, d.Right - d.Left, d.Bottom - d.Top, d.AttachedToDesktop != 0));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(output);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(adapter);
            }
        });
        return list;
    }

    private static void WithFactory(Action<IDXGIFactory1> use)
    {
        var iid = typeof(IDXGIFactory1).GUID;
        IDXGIFactory1? factory = null;
        try
        {
            if (CreateDXGIFactory1(ref iid, out factory) != 0) return;
            use(factory);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or DllNotFoundException)
        {
            AppLog.Warn($"Couldn't read graphics adapters: {ex.Message}");
        }
        finally
        {
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

    // Vtable order matters: unused slots are declared as placeholders and never called.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumOutputs(uint index, out IDXGIOutput output);
        void GetDesc(); void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out AdapterDesc1 desc);
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int GetDesc(out OutputDesc desc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }
}
