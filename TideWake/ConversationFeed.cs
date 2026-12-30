using AI_Island.Services;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TidePanel;
internal static class ConversationFeed {
    internal record Item(string Id,string Title,long Stamp,bool Pinned,string Revision,bool External=false){
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]public string? Section {get;init;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]public string? Project {get;init;}
        // Native IDs and ordering hints never cross the wire.
        internal string SortKey {get;init;}="";
        internal string SectionKey {get;init;}="";
        internal long Position {get;init;}=long.MaxValue;
    }
    readonly record struct Metadata(string Title,long Stamp,bool Pinned,bool Archived,string SectionId,string Section,long Position,string Project);
    record Entry(Item Brief,FileInfo File);
    internal sealed record SessionInfo(string Cwd,string Model,string Effort,bool Archived);
    internal sealed class Catalog {
        internal readonly Dictionary<string,SessionInfo> Info=new(StringComparer.Ordinal);
        internal readonly Dictionary<string,string> ByNative=new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string,FileInfo> Paths=new(StringComparer.Ordinal);
        internal readonly Dictionary<string,Item> ById=new(StringComparer.Ordinal);
        internal readonly HashSet<string> Suppressed=new(StringComparer.Ordinal);
        internal bool Unavailable;
        internal Item[] Items=[];
    }
    // Keep an archived key as a tombstone: a formerly valid remote selection must
    // never turn into permission to create a conversation if its source disappears.
    internal static Catalog Routes(string home,bool codex){
        var catalog=new Catalog();
        var entries=Index(home,codex,catalog);
        var available=entries.Select(e=>e.Brief).Where(e=>!catalog.Suppressed.Contains(e.Id));
        catalog.Items=(codex?Sidebar(available):available).ToArray();
        // Sidebar membership is not a permission check. Previously linked,
        // non-archived app-server sessions still need exact-ID reads.
        foreach(var e in entries){catalog.Paths[e.Brief.Id]=e.File;catalog.ById[e.Brief.Id]=e.Brief;}
        return catalog;
    }
    internal static IEnumerable<Item> Sidebar(IEnumerable<Item> items){
        // The Codex indexes use (recency_at_ms DESC, id DESC), except in
        // manually arranged sections where (section_position ASC, id ASC) wins.
        var byTime=items.OrderByDescending(x=>x.Stamp).ThenByDescending(x=>x.SortKey,StringComparer.Ordinal).ToArray();
        foreach(var row in byTime.Where(x=>x.Pinned))yield return row;
        // No section-to-section UI ordering in the schema: newest group first.
        foreach(var section in byTime.Where(x=>!x.Pinned&&x.SectionKey!="").GroupBy(x=>x.SectionKey))
            foreach(var row in section.OrderBy(x=>x.Position).ThenBy(x=>x.SortKey,StringComparer.Ordinal))yield return row;
        foreach(var row in byTime.Where(x=>!x.Pinned&&x.SectionKey==""))yield return row;
    }
    internal static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..32];
    internal static string Revision(string home,bool codex,string id)=>Index(home,codex).FirstOrDefault(x=>x.Brief.Id==id)?.Brief.Revision??"";
    internal static Dictionary<string,string> DshIds(string home){
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in Index(home,false)){
            var dirname=item.File.Directory?.Name;
            if(Guid.TryParseExact(dirname,"D",out var id))map.TryAdd(id.ToString(),item.Brief.Id);
        }
        return map;
    }
    internal static string ResolveCodex(string home,string key,bool mayQueue=false){
        var entry=Index(home,true).FirstOrDefault(x=>x.Brief.Id==key);
        if(entry==null)return "";
        var name=Path.GetFileNameWithoutExtension(entry.File.Name);
        if(name.Length<36||!Guid.TryParseExact(name[^36..],"D",out var guid)||Hash(name[^36..])!=key)return "";
        // Never interleave a second writer with an active desktop turn.
        using var f=File.Open(entry.File.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        f.Position=Math.Max(0,f.Length-512*1024);
        using var tail=new StreamReader(f);
        var active=entry.File.LastWriteTimeUtc>DateTime.UtcNow.AddSeconds(-8);
        while(tail.ReadLine() is string line){
            if(!line.Contains("event_msg"))continue;
            try{
                using var doc=JsonDocument.Parse(line);
                var e=doc.RootElement;
                if(!e.TryGetProperty("type",out var kind)||kind.GetString()!="event_msg"||
                   !e.TryGetProperty("payload",out var payload)||!payload.TryGetProperty("type",out var what))continue;
                if(what.GetString()=="task_started")active=true;
                if(what.GetString() is "task_complete" or "task_aborted" or "turn_aborted")active=false;
            }catch(JsonException){}
        }
        return active&&!mayQueue?"busy":guid.ToString();
    }
    internal static bool HasDshCodec()=>Zstd()!=null;
    static string? Zstd(){
        string path=LocalApps.Find("zstd",@"zstd\zstd.exe",@"Anaconda3\Library\bin\zstd.exe");
        return File.Exists(path)?path:null;
    }
    // Older Codex builds keep renames in the small session index. Never scan
    // conversation bodies to manufacture a title. Reject links and giant files.
    static Dictionary<string,string> IndexNames(string path){
        var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try{
            var f=new FileInfo(path);
            if(!f.Exists||f.Length>4*1024*1024||f.Attributes.HasFlag(FileAttributes.ReparsePoint))return names;
            using var reader=new StreamReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
            while(reader.ReadLine() is string line){
                if(line.Length>8192)continue;
                try{
                    using var doc=JsonDocument.Parse(line);
                    var row=doc.RootElement;
                    if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("id",out var key)||key.ValueKind!=JsonValueKind.String||
                       !Guid.TryParseExact(key.GetString(),"D",out var guid)||!row.TryGetProperty("thread_name",out var name)||
                       name.ValueKind!=JsonValueKind.String)continue;
                    names[guid.ToString()]=TideHistory.Title(name.GetString());
                }catch(JsonException){}
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        return names;
    }
    static string Label(string? value,int limit){
        string clean=TideHistory.Title(value);
        if(clean.Length<=limit)return clean;
        return clean[..(char.IsHighSurrogate(clean[limit-1])?limit-1:limit)];
    }
    static List<Entry> Index(string home,bool codex,Catalog? catalog=null){
        var dir=Path.Combine(home,codex?".codex":".dsh","sessions");
        if(!Directory.Exists(dir)||File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))return [];
        var meta=new Dictionary<string,Metadata>(StringComparer.OrdinalIgnoreCase);
        bool hasNativeNames=false,hasSidebar=false;
        var db=Path.Combine(home,".codex","state_5.sqlite");
        if(codex&&File.Exists(db)){
            try{
                if(File.GetAttributes(db).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
                HashSet<string> Columns(string table){
                    var result=new HashSet<string>();
                    ReadOnlySqlite.Query(db,"pragma table_info("+table+")",s=>result.Add(ReadOnlySqlite.Text(s,1)));
                    return result;
                }
                var cols=Columns("threads");
                string order=string.Join(",",new[]{"recency_at_ms","recency_at","updated_at_ms","updated_at"}.Where(cols.Contains).Select(n=>"nullif("+n+",0)"+(n.EndsWith("_ms")?"":"*1000")));
                string Number(string name)=>cols.Contains(name)?name:"0";
                string sort=order.Length==0?"0":"coalesce("+order+",0)";
                string Field(string name)=>catalog!=null&&cols.Contains(name)?name:"''";
                string LabelFrom(string table,string fk)=>catalog!=null&&cols.Contains(fk)&&Columns(table).IsSupersetOf(["id","name"])?
                    $"(select substr(name,1,256) from {table} where id=threads.{fk})":"''";
                var section=LabelFrom("thread_sections","thread_section_id");
                var project=LabelFrom("projects","project_id");
                string position=cols.Contains("section_position")?"coalesce(section_position,9223372036854775807)":"9223372036854775807";
                // Mirrors idx_threads_interactive_recency_at_ms. Only a boolean
                // predicate on preview is used; no prompt/preview leaves SQLite.
                var visible=new List<string>{"1"};
                if(cols.Contains("preview"))visible.Add("preview<>''");
                if(cols.Contains("attached_thread_parent_id"))visible.Add("attached_thread_parent_id is null");
                if(cols.Contains("source"))visible.Add("""source in ('cli','vscode','{"custom":"atlas"}','{"custom":"chatgpt"}')""");
                if(cols.Contains("thread_source"))visible.Add("coalesce(thread_source,'')<>'subagent'");
                var title=cols.Contains("title")?"substr(title,1,512)":"''";
                var name=cols.Contains("name")?$"coalesce(nullif(trim(name),''),{title})":title;
                ReadOnlySqlite.Query(db,$"select id,substr({name},1,512),{sort},{Number("is_pinned")},{Number("archived")},{Field("cwd")},{Field("model")},{Field("reasoning_effort")},"+
                    $"{Field("thread_section_id")},{section},{position},{project},({string.Join(" and ",visible)}) from threads",s=>{
                    string id=ReadOnlySqlite.Text(s,0);
                    bool hide=ReadOnlySqlite.Number(s,4)!=0;
                    // Positions can be negative. The common Number helper is for
                    // non-negative timestamps and would clamp those to zero.
                    long rank=long.TryParse(ReadOnlySqlite.Text(s,10),System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture,out var value)?value:long.MaxValue;
                    meta[id]=new(ReadOnlySqlite.Text(s,1),ReadOnlySqlite.Number(s,2),ReadOnlySqlite.Number(s,3)!=0,hide,
                        ReadOnlySqlite.Text(s,8),ReadOnlySqlite.Text(s,9),rank,ReadOnlySqlite.Text(s,11));
                    if(catalog!=null&&Guid.TryParseExact(id,"D",out _)){
                        if(hide||ReadOnlySqlite.Number(s,12)==0)catalog.Suppressed.Add(Hash(id));
                        var cwd=ReadOnlySqlite.Text(s,5);
                        if(cwd.StartsWith(@"\\?\")&&cwd.Length>6&&char.IsAsciiLetter(cwd[4])&&cwd[5]==':')cwd=cwd[4..];
                        catalog.Info[Hash(id)]=new(cwd,ReadOnlySqlite.Text(s,6),ReadOnlySqlite.Text(s,7),hide);
                    }
                });
                hasNativeNames=cols.Contains("name");
                hasSidebar=cols.Contains("preview")&&cols.Contains("source");
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                // Do not briefly substitute every rollout (including workers and
                // archived conversations) for a busy or broken desktop index.
                if(catalog!=null){catalog.Info.Clear();catalog.Suppressed.Clear();catalog.Unavailable=true;}
                return [];
            }
        }
        var names=codex&&!hasNativeNames&&catalog!=null?IndexNames(Path.Combine(home,".codex","session_index.jsonl")):null;
        var options=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
        var list=new List<Entry>();
        foreach(var f in new DirectoryInfo(dir).EnumerateFiles(codex?"rollout-*.jsonl":"session.v3.jsonl.zstd",options)){
            var match=Regex.Match(f.Name,@"(?i)([a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12})\.jsonl$");
            var key=match.Success?match.Groups[1].Value:Path.GetRelativePath(dir,f.FullName);
            var info=meta.GetValueOrDefault(key);
            var uid=Hash(key);
            if(catalog!=null){
                if(hasSidebar&&!meta.ContainsKey(key))catalog.Suppressed.Add(uid);
                catalog.Info.TryAdd(uid,new("","","",info.Archived));
                if(Guid.TryParseExact(codex?key:f.Directory?.Name,"D",out var native))
                    catalog.ByNative.TryAdd(native.ToString(),uid);
            }
            if(info.Archived||f.Length==0)continue;
            long at=info.Stamp>0?info.Stamp:new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            var title=Label(names?.GetValueOrDefault(key) is {Length:>0} renamed?renamed:info.Title,140);
            if(title=="")title=(codex?"Codex":"DSH")+" · "+f.LastWriteTime.ToString("MM-dd HH:mm");
            var sectionLabel=Label(info.Section,60);
            var projectLabel=Label(info.Project,60);
            list.Add(new(new(uid,title,at,info.Pinned,Hash($"{f.Length}:{f.LastWriteTimeUtc.Ticks}"),true){
                SortKey=key,Section=sectionLabel==""?null:sectionLabel,Project=projectLabel==""?null:projectLabel,
                SectionKey=sectionLabel==""?"":info.SectionId,Position=info.Position
            },f));
        }
        return list.OrderByDescending(x=>x.Brief.Pinned).ThenByDescending(x=>x.Brief.Stamp).ThenByDescending(x=>x.File.Name,StringComparer.Ordinal).DistinctBy(x=>x.Brief.Id).ToList();
    }
    internal static object Read(string home,bool codex,string id,CancellationToken stop,Catalog? cached=null,AgentQueueReceipt? receipt=null){
        var catalog=cached??Routes(home,codex);
        if(catalog.Unavailable)return new{error="offline"};
        if(string.IsNullOrEmpty(id))return new{items=catalog.Items,missingCodec=!codex&&catalog.Items.Length>0&&Zstd()==null};
        if(!catalog.ById.TryGetValue(id,out var brief)||!catalog.Paths.TryGetValue(id,out var file))return new{error="missing"};
        file.Refresh();
        if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return new{error="missing"};
        var entry=new Entry(brief,file);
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
                receipt?.Observe(line);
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
            return new{turns,truncated,revision=entry.Brief.Revision,external=true};
        }finally{if(!codex&&!proc.WaitForExit(300))proc.Kill();}
    }
}
