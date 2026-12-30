using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TideDock.Native;

namespace TideDock.Services;

// Geometry is in the physical coordinate space of the virtual desktop.
// DISPLAY1 and HMONITOR are transient: never use either as a persisted identity.
internal sealed record ScreenProfile(string Key,Desk[] Desks,Dictionary<nint,string> Slots) {
    internal static string Token(string id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToUpperInvariant())))[..32];

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct MonitorInfo {
        public int Size;
        public Win32.RECT Screen,Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Device {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Model;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Path;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Key;
    }
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern bool EnumDisplayDevicesW(string name,uint index,ref Device device,uint flags);
    static string Identity(Desk d){
        MonitorInfo m=new(){Size=Marshal.SizeOf<MonitorInfo>()};
        if(!GetMonitorInfoW(d.Monitor,ref m) || m.Screen.Left!=d.X || m.Screen.Top!=d.Top ||
           m.Screen.Right!=d.Right || m.Screen.Bottom!=d.Bottom)throw new IOException("Unstable monitor");
        List<string> paths=[];
        for(uint i=0;i<32;i++){
            Device device=new(){Size=Marshal.SizeOf<Device>()};
            if(!EnumDisplayDevicesW(m.Name,i,ref device,1))break;
            if((device.Flags&1)!=0 && !string.IsNullOrWhiteSpace(device.Path))paths.Add(device.Path);
        }
        // Virtual outputs sometimes expose no device path. Geometry still distinguishes them.
        paths.Sort(StringComparer.OrdinalIgnoreCase);
        return paths.Count==0?"virtual":string.Join("+",paths);
    }
    internal static string Slot(string hardware,int x,int y,int w,int h,int dpi,bool primary)=>
        Token(FormattableString.Invariant($"{hardware}|{x},{y}|{w}x{h}|{dpi}|{(primary?1:0)}"));
    internal static string Signature(string[] slots)=>Token("v1:"+string.Join(";",slots.Order(StringComparer.Ordinal)));
    // Independent of desktop coordinates, rotation, primary role and DPI. Do not
    // change Slots: the Explorer icon snapshots need exact topology matches.
    internal Dictionary<nint,string> Hardware {get;init;}=new();
    internal static ScreenProfile Identify(Desk[] desks){
        if(desks.Length==0)throw new IOException("No active output");
        var paths=desks.ToDictionary(d=>d.Monitor,Identity);
        var ids=desks.ToDictionary(d=>d.Monitor,d=>Slot(paths[d.Monitor],d.X,d.Top,d.Width,d.Bottom-d.Top,d.Px(96),d.Primary));
        var hardware=paths.ToDictionary(p=>p.Key,p=>p.Value=="virtual"||paths.Values.Count(v=>v==p.Value)>1
            ?ids[p.Key]:Token(p.Value));
        return new(Signature(ids.Values.ToArray()),desks,ids){Hardware=hardware};
    }
    internal bool Matches(Desk[] observed)=>Desks.Length==observed.Length && observed.All(d=>Desks.Contains(d));
    internal bool Inside(IconPoint p,int dx,int dy){
        // Explorer returns view-relative top-left points, including first-cell outer margins.
        long x=(long)p.X+Desks.Min(d=>d.X)+Math.Clamp(dx/2,8,128);
        long y=(long)p.Y+Desks.Min(d=>d.Top)+Math.Clamp(dy/2,8,128);
        return Desks.Any(d=>x>=d.X && x<d.Right && y>=d.Top && y<d.Bottom);
    }
}
internal readonly record struct IconPoint(int X,int Y);
internal sealed class LayoutSnapshot {
    public int Format{get;set;}=1;
    public string Signature{get;set;}="";
    public int Displays{get;set;}
    public int StepX{get;set;}
    public int StepY{get;set;}
    public Dictionary<string,IconPoint> Icons{get;set;}=new();
    public Dictionary<string,List<string>> Orders{get;set;}=new();
    public DateTime SavedUtc{get;set;}
    internal static string[] SortAndRemember(List<string> known,string[] active){
        var visible=new HashSet<string>(active,StringComparer.Ordinal);
        var all=new HashSet<string>(known,StringComparer.Ordinal);
        foreach(var id in active)if(all.Add(id))known.Add(id);
        // Retain positions for closed apps, but never launch them to fill a slot.
        if(known.Count>1024){
            int skip=known.Count-1024;
            known.RemoveAll(id=>!visible.Contains(id) && skip-->0);
        }
        return known.Where(visible.Contains).ToArray();
    }
    internal static bool Move(List<string> known,string from,string to){
        int a=known.IndexOf(from),b=known.IndexOf(to);
        if(a<0 || b<0 || a==b)return false;
        known.RemoveAt(a);known.Insert(b,from);return true;
    }
    internal static LayoutSnapshot Read(string path,ScreenProfile profile){
        if(!File.Exists(path))return new(){Signature=profile.Key,Displays=profile.Desks.Length};
        static bool Valid(string key)=>key.Length==32 && key.All(Uri.IsHexDigit);
        if(new FileInfo(path).Length>4_194_304)throw new InvalidDataException();
        var s=JsonSerializer.Deserialize<LayoutSnapshot>(File.ReadAllBytes(path));
        if(s==null || s.Format!=1 || s.Signature!=profile.Key || s.Displays!=profile.Desks.Length ||
           s.Icons==null || s.Icons.Count>8192 || !s.Icons.Keys.All(Valid) || s.Orders==null ||
           s.Orders.Any(p=>!profile.Slots.ContainsValue(p.Key) || p.Value==null || p.Value.Count>8192 ||
             p.Value.Any(t=>string.IsNullOrEmpty(t)||!Valid(t)) || p.Value.Distinct().Count()!=p.Value.Count))
            throw new InvalidDataException();
        return s;
    }
    internal void Save(string path){
        SavedUtc=DateTime.UtcNow;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(this));
            if(File.Exists(path))File.Replace(temp,path,path+".bak",true);
            else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
