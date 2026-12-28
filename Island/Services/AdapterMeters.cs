using System.Runtime.InteropServices;

namespace AI_Island.Services;

internal sealed class AdapterMeters : IDisposable
{
    internal sealed record Adapter(string Name, long Luid, uint Vendor, ulong Dedicated, ulong Shared)
    {
        public string Key => $"luid_0x{(uint)(Luid >> 32):x8}_0x{(uint)Luid:x8}_phys_0";
    }
    const double GiB = 1073741824d;
    List<Adapter> adapters = new();
    long nextScan;
    string? selected;
    bool nvInitialized, nvTried;
    IntPtr nvDevice;
    long nvLuid;

    // Sum processes on the same engine, not different engines or GPUs.
    internal static Dictionary<string,double> Usage(IEnumerable<(string Name, double Number)> rows)
    {
        var engines = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        var loads = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name,n) in rows)
        {
            int start = name.IndexOf("luid_",StringComparison.OrdinalIgnoreCase);
            int end = name.IndexOf("_eng_",StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end <= start) continue;
            var key = name[start..end];
            loads.TryAdd(key, 0);
            if (!(n > 0) || !double.IsFinite(n)) continue;
            var engine = name[start..];
            var busy = Math.Min(100, engines.GetValueOrDefault(engine) + n);
            engines[engine] = busy;
            loads[key] = Math.Max(loads[key], busy);
        }
        return loads;
    }

    internal static Adapter? Choose(List<Adapter> cards, Dictionary<string,double> usage, string? previous)
    {
        var best = cards.OrderByDescending(c => usage.GetValueOrDefault(c.Key))
            .ThenByDescending(c => c.Dedicated).FirstOrDefault();
        var last = cards.Find(c => c.Key == previous);
        if (last != null && best != null && usage.TryGetValue(last.Key, out double current) &&
            current + 3 >= usage.GetValueOrDefault(best.Key)) return last;
        return best;
    }

    internal void Read(PerfSnapshot s, WindowsMeters? meters)
    {
        if (Environment.TickCount64 >= nextScan)
        {
            nextScan = Environment.TickCount64 + 60000;
            adapters = Enumerate();
            ReleaseNv();
        }
        var loads = Usage(meters?.Values("gpu") ?? []);
        var card = Choose(adapters, loads, selected);
        if (card == null)
        {
            if (loads.Count > 0) s.GpuPct = Math.Round(loads.Values.Max(), 1);
            return;
        }
        selected = card.Key;
        s.GpuName = card.Name;
        if (loads.TryGetValue(selected, out var busy)) s.GpuPct = Math.Round(busy,1);
        // UMA GPUs with a small reserved aperture primarily use shared memory.
        bool shared = card.Dedicated < 1024UL * 1024 * 1024 && card.Shared > card.Dedicated;
        s.SharedGpuMemory = shared;
        double total = shared ? card.Shared : card.Dedicated;
        foreach (var row in meters?.Values(shared ? "shared" : "dedicated") ?? [])
        {
            if (row.Name.Equals(selected,StringComparison.OrdinalIgnoreCase))
            {
                s.GpuMemUsedGb = row.Number / GiB;
                break;
            }
        }
        if (total > 0) s.GpuMemTotalGb = total / GiB;
        try { DriverSensors(card, s); } catch (EntryPointNotFoundException) { }
        if (card.Vendor == 0x10de) ReadNv(card, s);
        else if (nvInitialized) ReleaseNv();
        if (s.GpuMemTotalGb > 0 && s.GpuMemUsedGb.HasValue)
            s.GpuMemPct = Math.Clamp(Math.Round(s.GpuMemUsedGb.Value * 100 / s.GpuMemTotalGb.Value), 0, 100);
    }

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Desc
    {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Name;
        public uint Vendor, Device, Subsystem, Revision;
        public ulong Dedicated, System, Shared;
        public long Luid;
        public uint Flags;
    }
    [DllImport("dxgi.dll", ExactSpelling=true)]
    static extern int CreateDXGIFactory1(in Guid id, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetDesc1(IntPtr adapter, out Desc desc);
    static T Slot<T>(IntPtr obj, int index) where T:Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),index * IntPtr.Size));

    internal static List<Adapter> Enumerate()
    {
        var result = new List<Adapter>();
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(in id, out var factory) < 0) return result;
        try
        {
            var next = Slot<EnumAdapters1>(factory, 12);
            for (uint j=0; j<32 && next(factory,j,out var adapter) == 0; j++)
            {
                try
                {
                    if (Slot<GetDesc1>(adapter,10)(adapter,out var d) == 0 && (d.Flags & 2) == 0)
                        result.Add(new(d.Name,d.Luid,d.Vendor,d.Dedicated,d.Shared));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)] struct Open { public long Luid; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)] struct Query { public uint Handle, Type; public IntPtr Data; public uint Size; }
    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref Open open);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query request);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
    static void DriverSensors(Adapter card, PerfSnapshot s)
    {
        var open = new Open { Luid=card.Luid };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return;
        var q = new Query { Handle=open.Handle, Type=62, Size=64 }; // D3DKMT_ADAPTER_PERFDATA
        try
        {
            q.Data = Marshal.AllocHGlobal(64);
            for(int j=0;j<64;j+=8) Marshal.WriteInt64(q.Data,j,0);
            if (D3DKMTQueryAdapterInfo(ref q) != 0) return;
            int heat = Marshal.ReadInt32(q.Data,56), power = Marshal.ReadInt32(q.Data,52);
            if (heat is > 0 and < 1500) s.GpuTemp = heat / 10d;
            if (power is > 0 and <= 3000) s.GpuPowerPercent = power / 10d; // NOT watts
        }
        finally { Marshal.FreeHGlobal(q.Data); D3DKMTCloseAdapter(ref open.Handle); }
    }

    // Only the driver-supplied DLL from System32, never resolve from PATH/current directory.
    const string Nv = "nvml.dll";
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlDeviceGetHandleByIndex_v2(uint i,out IntPtr d);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlDeviceGetLuid(IntPtr d,out long luid,out uint mask);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlDeviceGetPowerUsage(IntPtr d,out uint mw);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlDeviceGetTemperature(IntPtr d,uint sensor,out uint temp);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)] static extern int nvmlDeviceGetUtilizationRates(IntPtr d,out Rates rates);
    [StructLayout(LayoutKind.Sequential)] struct Rates { public uint Gpu, Memory; }

    void ReadNv(Adapter card, PerfSnapshot s)
    {
        try
        {
            if (nvTried && nvLuid != card.Luid) ReleaseNv();
            if (!nvTried)
            {
                nvTried = true;
                nvLuid = card.Luid;
                nvInitialized = nvmlInit_v2() == 0;
                if (!nvInitialized || nvmlDeviceGetCount_v2(out uint count) != 0) return;
                for(uint i=0;i<count;i++)
                {
                    if (nvmlDeviceGetHandleByIndex_v2(i,out var device) != 0) continue;
                    if ((count == 1 && adapters.Count(a=>a.Vendor==card.Vendor)==1) ||
                        (nvmlDeviceGetLuid(device,out var luid,out _) == 0 && luid == card.Luid))
                    { nvDevice = device; break; }
                }
            }
            if (nvDevice == 0) return;
            if (nvmlDeviceGetPowerUsage(nvDevice,out var mw)==0 && mw is >0 and <3000000) s.GpuPower = mw / 1000d;
            if (!s.GpuTemp.HasValue && nvmlDeviceGetTemperature(nvDevice,0,out var t)==0 && t is >0 and <150) s.GpuTemp=t;
            if (!s.GpuPct.HasValue && nvmlDeviceGetUtilizationRates(nvDevice,out var rates)==0 && rates.Gpu<=100) s.GpuPct=rates.Gpu;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { nvDevice = 0; }
    }

    void ReleaseNv()
    {
        if (nvInitialized) { try { nvmlShutdown(); } catch(EntryPointNotFoundException) { } }
        nvInitialized = nvTried = false;
        nvDevice = 0;
    }
    public void Dispose() => ReleaseNv();
}
