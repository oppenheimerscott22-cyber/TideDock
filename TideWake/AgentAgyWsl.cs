using System.Text.Json;
using System.Runtime.CompilerServices;

// Bind to the specific WSL installation as well as the native UUID. Only
// the running App can supply data. Never launch a distro or parse a UNC path.
internal static class AgentAgyWsl {
    const string Prefix="app:wsl:";
    sealed record Source(long Version);
    static readonly ConditionalWeakTable<AgentSources.Entry,Source> bound=new();
    static bool Uuid(string s,string fmt)=>Guid.TryParseExact(s,fmt,out var id)&&id!=Guid.Empty&&id.ToString(fmt)==s;
    internal static bool Is(string id)=>id.Length==Prefix.Length+69&&id.StartsWith(Prefix,StringComparison.Ordinal)&&
        id[40]==':'&&Uuid(id[8..40],"N")&&Uuid(id[41..],"D");
    internal static string Address(string id)=>Is(id)?id[8..40]+"|"+id[41..]:throw new ArgumentException("invalid App identity");
    static bool Valid(AgentSources.Entry entry)=>entry.Agent=="agy"&&entry.Path==""&&Is(entry.Id)&&bound.TryGetValue(entry,out _);
    static bool Bad(Exception e)=>e is ArgumentException or FormatException or JsonException or InvalidOperationException or
        KeyNotFoundException or OverflowException or IOException or UnauthorizedAccessException or IndexOutOfRangeException;
    static JsonDocument Decode(string data)=>JsonDocument.Parse(Convert.FromBase64String(data),new JsonDocumentOptions{MaxDepth=6});
    internal static List<AgentSources.Entry> Index()=>ParseIndex(AgentAgyApp.WslRead("index",default));
    internal static List<AgentSources.Entry> ParseIndex(string data){
        try{
            using var doc=Decode(data);
            var root=doc.RootElement;
            string scope=root.GetProperty("scope").GetString()??"";
            if(!Uuid(scope,"N"))return [];
            List<AgentSources.Entry> entries=[];
            HashSet<string> seen=new(StringComparer.Ordinal);
            foreach(var item in root.GetProperty("items").EnumerateArray()){
                string id=item.GetProperty("id").GetString()??"";
                string title=item.GetProperty("title").GetString()??"";
                long stamp=item.GetProperty("stamp").GetInt64(), ver=item.GetProperty("version").GetInt64();
                if(!Uuid(id,"D")||!seen.Add(id)||stamp<=0||ver<=0||entries.Count>=512||title.Length>200||
                    string.IsNullOrWhiteSpace(title)||title.Any(char.IsControl))return [];
                var e=new AgentSources.Entry("agy",Prefix+scope+":"+id,"",title,stamp);
                bound.Add(e,new(ver));
                entries.Add(e);
            }
            return entries;
        }catch(Exception e)when(Bad(e)){return [];}
    }
    internal static long Version(AgentSources.Entry e,CancellationToken token)=>
        Valid(e)&&long.TryParse(AgentAgyApp.WslRead("version|"+Address(e.Id),token),out long v)&&v>0?v:0;
    internal static bool Fresh(AgentSources.Entry e,long stamp)=>bound.TryGetValue(e,out var binding)&&binding.Version==stamp;
    internal static List<(string Prompt,string Answer,bool Done)> Turns(AgentSources.Entry e,CancellationToken token)=>
        Valid(e)?ParseTurns(e,AgentAgyApp.WslRead("read|"+Address(e.Id),token),out _):[];
    internal static List<(string Prompt,string Answer,bool Done)> ParseTurns(AgentSources.Entry e,string data,out long stamp){
        stamp=0;
        if(!Valid(e))return [];
        try{
            using var doc=Decode(data);
            var r=doc.RootElement;
            if(r.GetProperty("id").GetString()!=e.Id[41..]||r.GetProperty("title").GetString()!=e.Title||
               r.GetProperty("version").GetInt64()<=0)return [];
            long t=r.GetProperty("stamp").GetInt64();
            if(t<e.Stamp)return [];
            List<(string,string,bool)> result=[];
            int chars=0;
            foreach(var pair in r.GetProperty("turns").EnumerateArray()){
                if(pair.GetArrayLength()!=3||pair[2].ValueKind!=JsonValueKind.True)return [];
                var q=pair[0].GetString();var a=pair[1].GetString();
                if(string.IsNullOrWhiteSpace(q)||string.IsNullOrWhiteSpace(a)||q.Contains('\0')||a.Contains('\0')||
                    (chars+=q.Length+a.Length)>650000||result.Count>=4096)return [];
                result.Add((q,a,true));
            }
            stamp=t;
            return result;
        }catch(Exception ex)when(Bad(ex)){return [];}
    }
    internal static object Read(AgentSources.Entry entry,CancellationToken token){
        if(!Valid(entry))return new{error="offline"};
        var turns=ParseTurns(entry,AgentAgyApp.WslRead("read|"+Address(entry.Id),token),out var revision);
        if(turns.Count==0)return new{error="offline"};
        return new{turns=turns.Select(x=>new object[]{x.Prompt,x.Answer,x.Done}).ToArray(),truncated=false,
            revision=revision.ToString(System.Globalization.CultureInfo.InvariantCulture),external=true,sessionSurface="app"};
    }
}
