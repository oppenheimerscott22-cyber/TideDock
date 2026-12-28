using AI_Island.Services;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TidePanel;
internal static class ConversationFeed {
    internal record Item(string Id,string Title,long Stamp,bool Pinned,string Revision);
    record Entry(Item Brief,FileInfo File);
    static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..32];
    static string? Zstd(){
        string path=LocalApps.Find("zstd",@"zstd\zstd.exe",@"Anaconda3\Library\bin\zstd.exe");
        return File.Exists(path)?path:null;
    }
    static List<Entry> Index(string home,bool codex){
        var dir=Path.Combine(home,codex?".codex":".dsh","sessions");
        if(!Directory.Exists(dir)||File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))return [];
        var meta=new Dictionary<string,(string title,long time,bool pinned,bool hide)>(StringComparer.OrdinalIgnoreCase);
        var db=Path.Combine(home,".codex","state_5.sqlite");
        if(codex&&File.Exists(db)&&!File.GetAttributes(db).HasFlag(FileAttributes.ReparsePoint)){
            try{
                var cols=new HashSet<string>();
                ReadOnlySqlite.Query(db,"pragma table_info(threads)",s=>cols.Add(ReadOnlySqlite.Text(s,1)));
                string order=string.Join(",",new[]{"recency_at_ms","updated_at_ms","recency_at","updated_at"}.Where(cols.Contains).Select(n=>"nullif("+n+",0)"+(n.EndsWith("_ms")?"":"*1000")));
                string Number(string name)=>cols.Contains(name)?name:"0";
                string sort=order.Length==0?"0":"coalesce("+order+",0)";
                ReadOnlySqlite.Query(db,$"select id,substr(title,1,140),{sort},{Number("is_pinned")},{Number("archived")} from threads",s=>{
                    meta[ReadOnlySqlite.Text(s,0)]=(ReadOnlySqlite.Text(s,1),ReadOnlySqlite.Number(s,2),ReadOnlySqlite.Number(s,3)!=0,ReadOnlySqlite.Number(s,4)!=0);
                });
            }catch(IOException){meta.Clear();}
        }
        var options=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
        var list=new List<Entry>();
        foreach(var f in new DirectoryInfo(dir).EnumerateFiles(codex?"rollout-*.jsonl":"session.v3.jsonl.zstd",options)){
            var match=Regex.Match(f.Name,@"(?i)([a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12})\.jsonl$");
            var key=match.Success?match.Groups[1].Value:Path.GetRelativePath(dir,f.FullName);
            var info=meta.GetValueOrDefault(key);
            if(info.hide||f.Length==0)continue;
            long at=info.time>0?info.time:new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            var title=TideHistory.Title(info.title);
            if(title=="")title=(codex?"Codex":"DSH")+" · "+f.LastWriteTime.ToString("MM-dd HH:mm");
            list.Add(new(new(Hash(key),title,at,info.pinned,Hash($"{f.Length}:{f.LastWriteTimeUtc.Ticks}")),f));
        }
        return list.OrderByDescending(x=>x.Brief.Pinned).ThenByDescending(x=>x.Brief.Stamp).ThenByDescending(x=>x.File.Name,StringComparer.Ordinal).DistinctBy(x=>x.Brief.Id).ToList();
    }
    internal static object Read(string home,bool codex,string id,CancellationToken stop){
        var index=Index(home,codex);
        if(string.IsNullOrEmpty(id))return new{items=index.Select(x=>x.Brief).ToArray(),missingCodec=!codex&&index.Count>0&&Zstd()==null};
        var entry=index.FirstOrDefault(x=>x.Brief.Id==id);
        if(entry==null)return new{error="missing"};
        using var proc=new Process();
        if(!codex){
            var exe=Zstd();if(exe==null)return new{error="zstd"};
            proc.StartInfo=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,ArgumentList={"-q","-dc","--",entry.File.FullName}};
            proc.Start();
        }
        try{
            using var input=codex?new StreamReader(File.Open(entry.File.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)):proc.StandardOutput;
            var recent=new Queue<(bool human,string body)>();
            int chars=0;bool truncated=false;
            while(input.ReadLine() is string line){
                stop.ThrowIfCancellationRequested();
                string? item;try{item=TideHistory.Extract(line,codex);}catch(JsonException){continue;}
                if(item==null)continue;
                var body=item[(item.IndexOf("\n\n",StringComparison.Ordinal)+2)..].TrimEnd();
                recent.Enqueue((item.StartsWith("**用户**",StringComparison.Ordinal),body));chars+=body.Length;
                while(chars>700000||recent.Count>2000){truncated=true;chars-=recent.Dequeue().body.Length;}
            }
            var turns=new List<object[]>();string q="";
            foreach(var row in recent){
                if(row.human){if(q!="")turns.Add([q,"",false]);q=row.body;}
                else{turns.Add([q,row.body,true]);q="";}
            }
            if(q!="")turns.Add([q,"",false]);
            return new{turns,truncated,revision=entry.Brief.Revision};
        }finally{if(!codex&&!proc.WaitForExit(300))proc.Kill();}
    }
}
