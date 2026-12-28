using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AI_Island.Services;

// Slow, independent path. Only fixed disks with mounted drive letters are probed.
// Open with zero desired access. No elevation, write commands or private drivers.
internal static class DriveMeters
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint ioctl, byte[]? input, int length,
        [Out] byte[] output, int size, out int returned, IntPtr overlapped);

    static SafeFileHandle Open(string path) => CreateFileW(@"\\.\" + path,0,3,0,3,0,0);
    static byte[] Property(SafeFileHandle h, int property, bool log=false)
    {
        byte[] request = new byte[log ? 560 : 12], response = new byte[1024];
        BitConverter.TryWriteBytes(request.AsSpan(),property);
        if (log)
        {
            // STORAGE_PROTOCOL_SPECIFIC_DATA: NVMe health log page 02h, 512 bytes
            request[8]=3; request[12]=2; request[16]=2;
            request[24]=40; request[29]=2;
        }
        if (!DeviceIoControl(h,0x2d1400,request,request.Length,response,response.Length,out int n,0)
            || n < 8 || n > response.Length) return [];
        return response[..n];
    }

    internal static (double? life, double? temp, int? hours) ParseHealth(byte[] data)
    {
        if (data.Length < 560 || BitConverter.ToUInt32(data,8)!=3 || BitConverter.ToUInt32(data,12)!=2)
            return default;
        uint offset = BitConverter.ToUInt32(data,24), size = BitConverter.ToUInt32(data,28);
        if (offset < 40 || offset > data.Length-520 || size < 512 || size > data.Length-8-offset) return default;
        var log = data.AsSpan(8+(int)offset,512);
        if (log.IndexOfAnyExcept((byte)0)<0 || log.IndexOfAnyExcept((byte)255)<0) return default;
        int temp=BitConverter.ToUInt16(log[1..])-273;
        ulong hours=BitConverter.ToUInt64(log[128..]);
        return (Math.Max(0,100-(int)log[5]),temp is >0 and <=125 ? temp : null,
            hours<=int.MaxValue && BitConverter.ToUInt64(log[136..])==0 ? (int)hours : null);
    }

    internal static PerfSnapshot Read()
    {
        var result = new PerfSnapshot();
        var labels = new Dictionary<int,string>();
        foreach(var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                string letter=drive.Name[..2];
                using var vol=Open(letter);
                var number=new byte[12];
                if(vol.IsInvalid || !DeviceIoControl(vol,0x2d1080,null,0,number,12,out int n,0) || n<12) continue;
                int id=BitConverter.ToInt32(number,4);
                if(id is <0 or >65535) continue;
                labels[id]=labels.TryGetValue(id,out var prev) ? prev+","+letter : letter;
            }
            catch(IOException) { }
        }
        var values=new Dictionary<int,(double? life,double? temp,int? hours)>();
        foreach(var id in labels.Keys)
        {
            using var disk=Open("PhysicalDrive"+id);
            if(disk.IsInvalid) continue;
            var device=Property(disk,0);
            bool nvme=device.Length>=32 && BitConverter.ToInt32(device,28)==17;
            (double? life,double? temp,int? hours) v=default;
            if(nvme)
            {
                v=ParseHealth(Property(disk,50,true));
                if(v==default) v=ParseHealth(Property(disk,49,true));
            }
            if(!v.temp.HasValue)
            {
                var t=Property(disk,52);
                if(t.Length>=40 && BitConverter.ToUInt16(t,12)>0 && BitConverter.ToInt16(t,26) is >0 and <=125)
                    v.temp=BitConverter.ToInt16(t,26);
            }
            if(!v.life.HasValue)
            {
                var e=Property(disk,62);
                if(e.Length>=24 && (e[8]&4)!=0 && BitConverter.ToUInt32(e,20)<10000)
                    v.life=Math.Max(0,100-BitConverter.ToInt32(e,20));
            }
            values[id]=v;
        }
        if(values.Count==0 || values.Count<labels.Count || values.Values.Any(v=>v.life==null || v.temp==null))
        {
            try
            {
                using var search=new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                    "SELECT DeviceId,Temperature,Wear,PowerOnHours FROM MSFT_StorageReliabilityCounter");
                search.Options.Timeout=TimeSpan.FromSeconds(4);
                using var counters=search.Get();
                foreach(ManagementBaseObject item in counters)
                using(item)
                {
                    if(!int.TryParse(item["DeviceId"]?.ToString(),out int id)) continue;
                    var v=values.GetValueOrDefault(id);
                    if(int.TryParse(item["Temperature"]?.ToString(),out int t) && t is >0 and <=125) v.temp??=t;
                    if(int.TryParse(item["Wear"]?.ToString(),out int w) && w is >=0 and <=100) v.life??=100-w;
                    if(int.TryParse(item["PowerOnHours"]?.ToString(),out int h) && h>=0) v.hours??=h;
                    values[id]=v;
                }
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException or TimeoutException) { }
        }
        foreach(var (id,v) in values.OrderBy(x=>x.Key))
        {
            if(v==default) continue;
            result.SmartDisks.Add((labels.GetValueOrDefault(id,"物理盘 "+id),v.life,v.temp,v.hours));
            if(v.life.HasValue) result.SmartLifePct=Math.Min(result.SmartLifePct??100,v.life.Value);
        }
        if(result.SmartDisks.Count==0) result.SmartStatus="存储驱动未提供可读的健康数据，容量统计仍可用。";
        return result;
    }
}
