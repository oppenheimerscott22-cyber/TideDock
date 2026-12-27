using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TideDock.Native;

// Only typed rendering data is accepted. Never evaluate external markup,
// code, style expressions or web content. Other setters remain in the local
// reference pack for control-by-control comparison.
internal sealed class ShellThemes {
    const string Folder="shell-themes.json";
    internal static readonly ShellThemes Current=Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","data",Folder)));
    internal static int Bit(string name)=>name switch{
        "Explorer" or "资源管理器"=>1,"Start" or "开始与搜索"=>2,
        "Notifications" or "通知与日历"=>4,"Settings" or "Windows 设置"=>8,_=>0
    };
    readonly Dictionary<int,string> originals=new();
    readonly Dictionary<int,(ShellAdapter.Surface Day,ShellAdapter.Surface Night)> profiles=new();
    internal Dictionary<string,string> Counts {get;}=new();
    internal int Blocked {get;private set;}
    internal bool Imported=>profiles.Count==4;
    internal ShellAdapter.Surface Get(string key,bool dark)=>profiles.TryGetValue(Bit(key),out var p)?
        (dark?p.Night:p.Day):ShellAdapter.Profile(key,dark);
    static uint Color(string? value){
        if(value?.Length!=9 || value[0]!='#')throw new FormatException();
        return uint.Parse(value.AsSpan(1),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture);
    }
    static ShellAdapter.Surface Material(string name,JsonElement theme,bool dark){
        int bit=Bit(name);
        var v=theme.GetProperty("Variables");
        if(bit==1){
            if(theme.GetProperty("Backdrop").GetString()!="Acrylic")throw new FormatException();
            return new(1,0,0,0);
        }
        if(bit==8){
            string mode=dark?"@Dark":"@Light";
            int radius=int.Parse(v.GetProperty("OutRadius").GetString()!,CultureInfo.InvariantCulture);
            if(radius is <1 or >40)throw new FormatException();
            return new(8,0,radius,Color(v.GetProperty("Overlay"+mode).GetString()),Color(v.GetProperty("Border"+mode).GetString()));
        }
        var brush=v.GetProperty("CommonBgBrush").GetString()!;
        var m=Regex.Match(brush.Replace("<TideBlur ","<WindhawkBlur "),"^<WindhawkBlur BlurAmount=\"([0-9]{1,2})\" TintColor=\"(#[a-fA-F0-9]{8})\"/>$");
        if(!m.Success)throw new FormatException();
        var key=bit==2?"Border#AcrylicBorder":"Grid#NotificationCenterGrid";
        var setters=theme.GetProperty("Controls").EnumerateArray().First(x=>x.GetProperty("Selector").GetString()==key)
            .GetProperty("Setters").EnumerateArray().Select(x=>x.GetString()!).ToArray();
        if(!setters.Contains("Background:=$CommonBgBrush"))throw new FormatException();
        int r=int.Parse(setters.Single(x=>x.StartsWith("CornerRadius=",StringComparison.Ordinal))[13..],CultureInfo.InvariantCulture);
        float b=float.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture);
        if(b is <1 or >60 || r is <1 or >60)throw new FormatException();
        return new(bit,b,r,Color(m.Groups[2].Value));
    }
    internal static ShellThemes Load(string path){
        var pack=new ShellThemes();
        if(!File.Exists(path))return pack;
        try{
            if(new FileInfo(path).Length>524288)throw new FormatException();
            using var json=JsonDocument.Parse(File.ReadAllBytes(path));
            int schema=json.RootElement.GetProperty("Schema").GetInt32();
            if(schema is not (1 or 2))throw new FormatException();
            var themes=json.RootElement.GetProperty("Themes");
            foreach(var (key,slug,label) in new[]{("Explorer","file-explorer","资源管理器"),("Start","start-menu","开始与搜索"),
                ("Notifications","notification-center","通知与日历"),("Settings","settings","Windows 设置")}){
                var t=themes.GetProperty(key);int bit=Bit(key);
                if(schema==1){
                    var file=t.GetProperty("Original").GetString()!;
                    if(!Regex.IsMatch(file,@"^[A-Za-z]:\\") || file.AsSpan(2).Contains(':') ||
                        !Path.GetFullPath(file).EndsWith(@"\Engine\Mods\windows-11-"+slug+"-styler.ini",StringComparison.OrdinalIgnoreCase))
                        throw new FormatException();
                    pack.originals.Add(bit,file);
                }
                pack.profiles.Add(bit,(Material(key,t,false),Material(key,t,true)));
                var controls=t.GetProperty("Controls");
                int count=controls.GetArrayLength(),properties=0,states=0;
                foreach(var item in controls.EnumerateArray()){
                    foreach(var property in item.GetProperty("Setters").EnumerateArray()){
                        var p=property.GetString()!;
                        if(p.Split('=',2)[0].Contains('@'))states++;
                        properties++;
                    }
                }
                if(properties!=t.GetProperty("Properties").GetInt32() || states!=t.GetProperty("States").GetInt32())throw new FormatException();
                pack.Counts[label]=$"{count} 组控件 · {properties} 条属性"+(states>0?$" · {states} 条状态属性":"");
            }
            pack.Refresh();
            return pack;
        }catch(Exception e){
            App.Log("shell theme pack rejected: "+e.GetType().Name);
            return new ShellThemes{Blocked=15};
        }
    }
    // Read-only interlock. Never unload a plugin or enable a replacement here.
    internal bool Refresh(){
        if(!Imported)return false;
        int blocked=0;
        foreach(var (bit,file) in originals){
            try{
                var info=new FileInfo(file);
                if(!info.Exists)continue;
                if(info.Length>524288){blocked|=bit;continue;}
                using var reader=new StreamReader(file,detectEncodingFromByteOrderMarks:true);
                bool disabled=false;
                while(reader.ReadLine() is string line){
                    if(line.Trim()=="[Settings]")break;
                    if(line.Trim()=="Disabled=1")disabled=true;
                }
                if(!disabled)blocked|=bit;
            }catch{blocked|=bit;}
        }
        if(blocked==Blocked)return false;
        Blocked=blocked;return true;
    }
}
