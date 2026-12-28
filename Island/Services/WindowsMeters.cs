using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AI_Island.Services;

// One English PDH query per visible panel. No helper processes or per-PID counter handles.
internal sealed class WindowsMeters : IDisposable
{
    const uint Double = 0x200, NoCap = 0x8000, MoreData = 0x800007d2;
    readonly Dictionary<string, IntPtr> counters = new();
    IntPtr query, buffer;
    uint capacity;
    bool primed;

    [DllImport("pdh.dll", CharSet=CharSet.Unicode)]
    static extern uint PdhOpenQueryW(string? source, IntPtr context, out IntPtr query);
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr context, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll", ExactSpelling=true)]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr values);
    [DllImport("pdh.dll")]
    static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out Value result);
    [StructLayout(LayoutKind.Sequential)] struct Value { public uint Status; public double Number; }

    internal WindowsMeters()
    {
        if (PdhOpenQueryW(null, 0, out query) != 0) { query = 0; return; }
        Add("cpu", @"\Processor Information(_Total)\% Processor Time");
        Add("mhz", @"\Processor Information(_Total)\Actual Frequency");
        Add("clock", @"\Processor Information(_Total)\Processor Frequency");
        Add("thermal", @"\Thermal Zone Information(*)\High Precision Temperature");
        Add("power", @"\Energy Meter(*)\Power");
        Add("gpu", @"\GPU Engine(*)\Utilization Percentage");
        Add("dedicated", @"\GPU Adapter Memory(*)\Dedicated Usage");
        Add("shared", @"\GPU Adapter Memory(*)\Shared Usage");
        Add("apps", @"\Process(*)\% Processor Time");
    }

    void Add(string id, string path)
    {
        if (PdhAddEnglishCounterW(query, path, 0, out var c) == 0) counters[id] = c;
    }

    double? Scalar(string id) =>
        counters.TryGetValue(id, out var c) &&
        PdhGetFormattedCounterValue(c, Double, 0, out var v) == 0 &&
        v.Status <= 1 && double.IsFinite(v.Number) ? v.Number : null;

    // PDH_FMT_COUNTERVALUE_ITEM_W on win-x64: name pointer, padded status, double.
    internal IEnumerable<(string Name, double Number)> Values(string id)
    {
        if (!counters.TryGetValue(id, out var c) || IntPtr.Size != 8) yield break;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint bytes = capacity;
            uint rc = PdhGetFormattedCounterArrayW(c, Double | NoCap, ref bytes, out var count, buffer);
            if (rc == MoreData && bytes is > 0 and <= 8388608)
            {
                var next = Marshal.AllocHGlobal((int)bytes + 4096);
                Marshal.FreeHGlobal(buffer);
                buffer = next;
                capacity = bytes + 4096;
                continue;
            }
            if (rc != 0 || count > capacity / 24) yield break;
            for (int j = 0; j < count; j++)
            {
                var ptr = buffer + 24 * j;
                if (Marshal.ReadInt32(ptr, 8) is not (0 or 1)) continue;
                double n = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(ptr, 16));
                if (n < 0 || !double.IsFinite(n)) continue;
                if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr)) is { Length: >0 } name)
                    yield return (name,n);
            }
            yield break;
        }
    }

    internal bool Sample(PerfSnapshot s)
    {
        if (query == 0 || PdhCollectQueryData(query) != 0) return false;
        if (primed && Scalar("cpu") is double pct) s.CpuPct = Math.Round(Math.Clamp(pct,0,100));
        var mhz = Scalar("mhz");
        if (!(mhz > 0)) mhz = Scalar("clock");
        if (mhz is > 0 and < 20000) s.CpuFreqGhz = Math.Round(mhz.Value / 1000, 2);
        foreach (var (name, raw) in Values("thermal"))
        {
            var c = Math.Round(raw * .1 - 273.15);
            if (c is <= 0 or > 125) continue;
            if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase))
                s.CpuTemp = Math.Max(c, s.CpuTemp ?? 0);
            else s.SystemZoneTemp = Math.Max(c, s.SystemZoneTemp ?? 0);
        }
        if (primed)
        {
            s.CpuPower = PackageWatts(Values("power"));
            s.TopApps = Values("apps")
                .Where(x => x.Name is not ("_Total" or "Idle") && !x.Name.StartsWith("svchost", StringComparison.OrdinalIgnoreCase))
                .Select(x => (name:x.Name, pct:Math.Round(Math.Min(100, x.Number / Environment.ProcessorCount),1)))
                .Where(x => x.pct >= .1).OrderByDescending(x => x.pct).Take(6).ToList();
        }
        primed = true;
        return true;
    }

    internal static double? PackageWatts(IEnumerable<(string Name,double Number)> samples)
    {
        // The Power counter is in mW. Exclude overlapping core, graphics, DRAM and system rails.
        var total = samples.Where(v => v.Name.StartsWith("RAPL_Package", StringComparison.OrdinalIgnoreCase)
            && v.Name.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Number);
        return total is > 0 and < 4000000 ? Math.Round(total / 1000, 1) : null;
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        query = 0;
        Marshal.FreeHGlobal(buffer);
        buffer = 0;
        capacity = 0;
        counters.Clear();
    }
}
