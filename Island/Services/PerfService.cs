using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace AI_Island.Services;

// A sampling session belongs to one open panel. No background timer or system service.
public sealed class PerfService : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Memory
    {
        public uint Size, Load;
        public ulong Total, Available, TotalPage, FreePage, TotalVirtual, FreeVirtual, Extended;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Power
    {
        public byte Ac, Flags, Percent, Saver;
        public uint Remaining, Full;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Power p);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);

    readonly object gate = new();
    readonly AdapterMeters adapters = new();
    WindowsMeters? meters;
    bool closed;
    ulong previousTotal, previousIdle;
    Dictionary<string,(long down,long up)> prev = new();
    long lastTime;
    long nextDisk;
    Task<PerfSnapshot>? storage;
    PerfSnapshot? lastDisk;

    internal static uint? MemoryLoad()
    {
        var m = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
        return GlobalMemoryStatusEx(ref m) ? m.Load : null;
    }

    public PerfSnapshot Snapshot()
    {
        lock (gate)
        {
            var s = new PerfSnapshot();
            if (closed) return s;
            long now = Environment.TickCount64;
            var m = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
            if (GlobalMemoryStatusEx(ref m) && m.Total > 0)
            {
                s.MemPct = m.Load;
                s.MemTotalGb = Math.Round(m.Total / 1073741824d,1);
                s.MemUsedGb = Math.Round((m.Total-m.Available) / 1073741824d,1);
            }
            if (GetSystemPowerStatus(out var p) && p.Flags != 255 && (p.Flags & 128)==0 && p.Percent<=100)
            {
                s.BatteryPct = p.Percent;
                s.BatteryOnAc = p.Ac == 1;
            }
            if (GetSystemTimes(out var idle,out var kernel,out var user))
            {
                ulong total=kernel+user;
                if(previousTotal!=0 && total>previousTotal && idle>=previousIdle)
                    s.CpuPct=Math.Round(Math.Clamp(100d-100d*(idle-previousIdle)/(total-previousTotal),0,100));
                previousIdle=idle;
                previousTotal=total;
            }

            bool available=false;
            try { meters??=new WindowsMeters(); available=meters.Sample(s); }
            catch(Exception e) { Report("计数器",e); }
            try { adapters.Read(s,available ? meters : null); }
            catch(Exception e) { Report("GPU",e); }
            try { Network(s,now); }
            catch(Exception e) { Report("网络",e); }
            try { Disks(s,now); }
            catch(Exception e) { Report("存储",e); }
            return s;
        }
    }

    readonly HashSet<string> reported = new();
    void Report(string source,Exception ex)
    {
        if(reported.Add(source)) App.Log($"perf: {source} {ex.GetType().Name}");
    }

    void Network(PerfSnapshot s,long now)
    {
        var current = new Dictionary<string,(long down,long up)>();
        long down=0, up=0;
        bool matched=false;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(nic.OperationalStatus!=OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel ||
                nic.Name.StartsWith("vEthernet",StringComparison.OrdinalIgnoreCase) ||
                nic.Description.Contains("WireGuard",StringComparison.OrdinalIgnoreCase) ||
                nic.Description.Contains("Tailscale",StringComparison.OrdinalIgnoreCase) ||
                nic.Description.Contains("ZeroTier",StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var stats=nic.GetIPStatistics();
                current[nic.Id]=(stats.BytesReceived,stats.BytesSent);
                if(!prev.TryGetValue(nic.Id,out var prior)) continue;
                down+=Math.Max(0,stats.BytesReceived-prior.down);
                up+=Math.Max(0,stats.BytesSent-prior.up);
                matched=true;
            }
            catch(NetworkInformationException) { }
        }
        if(matched && now>lastTime)
        {
            double divisor=(now-lastTime)*1.024;
            s.NetDownKbs=Math.Round(down/divisor);
            s.NetUpKbs=Math.Round(up/divisor);
        }
        lastTime=now;
        prev=current;
    }

    // Isolate slow/denied storage provider calls. No overlapping probes even on rapid reopen.
    static readonly object diskGate = new();
    static Task<PerfSnapshot>? shared;
    static long started;
    static Task<PerfSnapshot> Probe(long now)
    {
        lock(diskGate)
        {
            if(shared==null || (shared.IsCompleted && now-started>=60000))
            {
                started=now;
                shared=Task.Run(() =>
                {
                    try { return DriveMeters.Read(); }
                    catch(Exception e) { return new PerfSnapshot { SmartStatus="存储传感器不可用："+e.GetType().Name }; }
                });
            }
            return shared;
        }
    }

    void Disks(PerfSnapshot s,long now)
    {
        foreach(var d in DriveInfo.GetDrives())
        {
            try
            {
                if(d.DriveType!=DriveType.Fixed) continue;
                long total=d.TotalSize, free=d.AvailableFreeSpace;
                if(total>0) s.Disks.Add((d.Name[..2],Math.Round(100d*(total-free)/total),Math.Round(free/1073741824d,1)));
            }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if(now>=nextDisk)
        {
            storage=Probe(now);
            nextDisk=now+60000;
        }
        if(storage is { IsCompletedSuccessfully:true }) lastDisk=storage.Result;
        if(lastDisk!=null)
        {
            s.SmartDisks.AddRange(lastDisk.SmartDisks);
            s.SmartLifePct=lastDisk.SmartLifePct;
            s.SmartStatus=lastDisk.SmartStatus;
        }
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(closed) return;
            closed=true;
            meters?.Dispose();
            adapters.Dispose();
        }
    }
}
