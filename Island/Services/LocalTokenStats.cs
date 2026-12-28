using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AI_Island.Services;

internal static partial class LocalTokenStats
{
    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","TokenUsage");
    internal static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static readonly string[] Agents = ["Codex",BuddyCN,BuddyAI,DshJournal.App,ZCode,"Antigravity","Claude Code","Gemini CLI",Copilot,OpenCode,MiMo,OpenClaw,Pi,..ByteClients.All.Select(c=>c.App)];
    internal record Usage(string Agent,string Session,string Model,long Hour,long Input,long Cache,long Output)
    {
        public long Total => Input+Cache+Output;
    }
    internal record Report(Usage[] Rows,int Errors,int Sources,int AgFiles,string DshStatus="");
    sealed class State
    {
        public long Size {get;set;}
        public long Write {get;set;}
        public long Offset {get;set;}
        public long WalSize {get;set;}
        public long WalWrite {get;set;}
        public ulong EndMark {get;set;}
        public HashSet<ulong>? Receipts {get;set;}
        public string Model {get;set;}="未标注";
        public long In {get;set;}
        public long Out {get;set;}
        public long Cached {get;set;}
        public int Errors {get;set;}
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public DshEvidence Dsh {get;set;}
        public List<Usage> Items {get;set;}=[];
    }
    static readonly JsonSerializerOptions Options = new(){ IgnoreReadOnlyProperties=true };
    static readonly object Gate = new();
    static JsonElement At(this JsonElement x,string k)=>x.ValueKind==JsonValueKind.Object && x.TryGetProperty(k,out var v)?v:default;
    static string Str(this JsonElement x,string k)=>x.At(k).ValueKind==JsonValueKind.String? x.At(k).GetString()!:"";
    static long Num(this JsonElement x,string k)=>x.At(k) is {ValueKind:JsonValueKind.Number} n && n.TryGetInt64(out var v)? Math.Max(v,0):0;
    static string Model(string m)=>m.Length is >0 and <100 && !m.Any(char.IsControl)?m:"未标注";
    static readonly EnumerationOptions EnumOpts = new(){ RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Offline,IgnoreInaccessible=true };
    static IEnumerable<FileInfo> Files(string dir,string glob)=> Directory.Exists(dir)?new DirectoryInfo(dir).EnumerateFiles(glob,EnumOpts):[];
    internal static Report Scan(Action<string>? status=null)=>ScanAt(Home,Folder,status);
    internal static Report ScanAt(string home,string folder,Action<string>? status)
    {
        lock(Gate){
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"hourly-v1.json");
        Dictionary<string,State> old=[];
        try { if(File.Exists(path)) old=JsonSerializer.Deserialize<Dictionary<string,State>>(File.ReadAllBytes(path))??[]; }catch{}
        Dictionary<string,State> next=[];
        var files=new List<(string agent,FileInfo file)>();
        foreach(string d in new[]{"sessions","archived_sessions"})
            files.AddRange(Files(Path.Combine(home,".codex",d),"rollout-*.jsonl*").Where(f=>f.Name.EndsWith(".jsonl")||f.Name.EndsWith(".jsonl.zst")).Select(f=>("Codex",f)));
        files.AddRange(Files(Path.Combine(home,".claude","projects"),"*.jsonl").Select(f=>("Claude Code",f)));
        files.AddRange(Files(Path.Combine(home,".gemini","tmp"),"session-*.json").Where(f=>f.Directory!.Name=="chats").Select(f=>("Gemini CLI",f)));
        int ag=0;
        foreach(string d in new[]{"antigravity","antigravity-cli"}){
            var dir=Path.Combine(home,".gemini",d,"conversations");
            var brain=Path.Combine(home,".gemini",d,"brain");
            foreach(var f in Files(brain,"transcript*.jsonl").Where(x=>x.Directory?.Name=="logs" && x.Directory.Parent?.Name==".system_generated" &&
                    (x.Name=="transcript.jsonl" || (x.Name=="transcript_full.jsonl" && !File.Exists(Path.Combine(x.DirectoryName!,"transcript.jsonl"))))))
                files.Add(("Antigravity",f));
            ag+=Files(dir,"*.db").Count()+Files(dir,"*.pb").Count();
            files.AddRange(Files(dir,"*.json*").Where(f=>f.Extension is ".json" or ".jsonl").Select(f=>("Antigravity",f)));
        }
        var imports=Path.Combine(folder,"Antigravity");
        Directory.CreateDirectory(imports);
        files.AddRange(Files(imports,"*.json*").Where(f=>f.Extension is ".json" or ".jsonl").Select(f=>("Antigravity",f)));
        int failed=0,i=0; bool changed=false;
        HashSet<string> unique=[];
        foreach(var (agent,file) in files.OrderByDescending(t=>t.file.Extension==".jsonl")){
            i++;
            string session=file.Name.Split(".json")[0];
            if(agent=="Antigravity" && file.Directory?.Parent?.Name==".system_generated")session=file.Directory.Parent.Parent!.Name;
            if(agent=="Codex" && session.Length>=36)session=session[^36..];
            if(!unique.Add(agent+session))continue;
            string key=agent+"/"+session+file.Extension;
            try {
                long len=file.Length, stamp=file.LastWriteTimeUtc.Ticks;
                old.TryGetValue(key,out var s);
                if(s==null||s.Size!=len||s.Write!=stamp){
                    status?.Invoke($"本机扫描  {i} / {files.Count}   ·   {agent}");
                    changed=true;
                    if(agent!="Codex"||file.Extension!=".jsonl"||s==null||s.Size>=len)s=new();
                    if(agent=="Codex")ReadCodex(file,s,session);
                    else ReadOther(file,s,agent,session);
                    s.Size=len;s.Write=stamp;
                    Aggregate(s);
                }
                next[key]=s;
                failed+=s.Errors;
            }catch{failed++;}
        }
        ScanAgents(home,folder,old,next,status,ref changed,ref failed);
        string dshStatus=ScanDsh(home,folder,old,next,status,ref changed,ref failed);
        if(changed||old.Count!=next.Count){
            try{File.WriteAllBytes(path+".new",JsonSerializer.SerializeToUtf8Bytes(next,Options));File.Move(path+".new",path,true);}catch{failed++;}
        }
        return new(next.Values.SelectMany(s=>s.Items).ToArray(),failed,next.Count,ag,dshStatus);
        }
    }
    static void Aggregate(State state)=>state.Items=state.Items.GroupBy(r=>(r.Agent,r.Session,r.Model,r.Hour))
        .Select(g=>new Usage(g.Key.Agent,g.Key.Session,g.Key.Model,g.Key.Hour,
            g.Sum(r=>r.Input),g.Sum(r=>r.Cache),g.Sum(r=>r.Output))).ToList();
    // Ignore text and media payloads: retain at most the first 64 KiB of a candidate line.
    static void ReadCodex(FileInfo f,State s,string session)
    {
        using var child = new Process();
        bool compressed=f.Extension==".zst";
        if(compressed){
            var tool=Path.Combine(Path.GetDirectoryName(typeof(SuiteLink).Assembly.Location)!,"tools","zstd.exe");
            child.StartInfo=new(tool){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,ArgumentList={"-dcq","--",f.FullName}};
            child.Start();
        }
        using Stream input=compressed?child.StandardOutput.BaseStream:new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);
        if(!compressed)input.Position=s.Offset;
        byte[] buffer=new byte[262144], line=new byte[65536];
        long pos=s.Offset; int count=0,n;
        while((n=input.Read(buffer))>0){
            ReadOnlySpan<byte> tail=buffer.AsSpan(0,n);
            while(!tail.IsEmpty){
                int e=tail.IndexOf((byte)10);
                int size=e<0?tail.Length:e;
                int keep=Math.Min(line.Length-count,size);
                tail[..keep].CopyTo(line.AsSpan(count)); count+=keep;
                pos+=size+(e<0?0:1);
                if(e<0)break;
                ReadOnlySpan<byte> prefix=line.AsSpan(0,Math.Min(count,215));
                if(prefix.IndexOf("\"type\":\"turn_context\""u8)>=0||prefix.IndexOf("\"type\":\"token_count\""u8)>=0){
                    try{
                        using var doc=JsonDocument.Parse(line.AsMemory(0,count));
                        var root=doc.RootElement;var p=root.At("payload");
                        if(root.Str("type")=="turn_context")s.Model=Model(p.Str("model"));
                        else if(root.Str("type")=="event_msg" && p.Str("type")=="token_count"){
                            var t=p.At("info").At("total_token_usage");
                            if(t.ValueKind==JsonValueKind.Object && DateTimeOffset.TryParse(root.Str("timestamp"),out var time)){
                                var a=t.Num("input_tokens");var b=t.Num("cached_input_tokens");var c=t.Num("output_tokens");
                                if(a+c>s.In+s.Out){
                                    long di=Math.Max(0,a-s.In),dc=Math.Clamp(b-s.Cached,0,di),dout=Math.Max(0,c-s.Out);
                                    s.Items.Add(new("Codex",session,s.Model,time.ToUnixTimeSeconds()/3600,di-dc,dc,dout));
                                    s.In=a;s.Cached=b;s.Out=c;
                                }
                            }
                        }
                    }catch(JsonException){s.Errors++;}
                }
                count=0;s.Offset=pos;tail=tail[(e+1)..];
            }
        }
        if(compressed){child.WaitForExit();if(child.ExitCode!=0)throw new IOException();}
    }

    static void ReadOther(FileInfo f,State s,string agent,string session)
    {
        HashSet<string> seen=[];
        void Parse(JsonElement row){
            if(row.ValueKind==JsonValueKind.Array){foreach(var r in row.EnumerateArray())Parse(r);return;}
            if(row.At("messages").ValueKind==JsonValueKind.Array){Parse(row.At("messages"));return;}
            var msg=row.At("message").ValueKind==JsonValueKind.Object?row.At("message"):row;
            var id=msg.Str("id");
            string model=msg.Str("model");
            var ts=row.Str("timestamp");
            if(ts=="")ts=row.Str("created_at");
            if(!DateTimeOffset.TryParse(ts,out var time))time=new DateTimeOffset(f.LastWriteTimeUtc);
            long input,cache,output;
            if(agent=="Antigravity" && row.Str("type")=="PLANNER_RESPONSE"){
                input=row.Num("input_tokens");cache=row.Num("cache_read_tokens");output=row.Num("output_tokens");
                if(row.At("step_index").ValueKind==JsonValueKind.Number && !seen.Add("step:"+row.Num("step_index")))return;
            }else if(agent=="Claude Code"){
                if(msg.Str("role")!="assistant"||model=="<synthetic>")return;
                var u=msg.At("usage");
                input=u.Num("input_tokens")+u.Num("cache_creation_input_tokens");
                cache=u.Num("cache_read_input_tokens");output=u.Num("output_tokens");
            }else if(msg.At("tokens").ValueKind==JsonValueKind.Object){
                var u=msg.At("tokens");cache=Math.Min(u.Num("cached"),u.Num("input"));
                input=u.Num("input")-cache;output=u.Num("output")+u.Num("thoughts");
            }else if(msg.At("usageMetadata").ValueKind==JsonValueKind.Object){
                var u=msg.At("usageMetadata");cache=Math.Min(u.Num("cachedContentTokenCount"),u.Num("promptTokenCount"));
                input=u.Num("promptTokenCount")-cache;output=u.Num("candidatesTokenCount")+u.Num("thoughtsTokenCount");
                if(model=="")model=msg.Str("modelVersion");
            }else{
                var u=msg.At("usage");
                input=u.Num("input_tokens");cache=Math.Min(input,u.Num("cached_input_tokens"));input-=cache;
                output=u.Num("output_tokens");
            }
            if(input+cache+output==0||id!=""&&!seen.Add(id))return;
            s.Items.Add(new(agent,session,Model(model),time.ToUnixTimeSeconds()/3600,input,cache,output));
        }
        if(f.Extension==".jsonl"){
            foreach(var line in File.ReadLines(f.FullName)){
                if(!line.Contains("\"usage")&&!line.Contains("\"tokens\"")&&!line.Contains("PLANNER_RESPONSE"))continue;
                try{using var doc=JsonDocument.Parse(line);Parse(doc.RootElement);}catch(JsonException){s.Errors++;}
            }
        }else if(f.Length<128*1024*1024){using var doc=JsonDocument.Parse(File.ReadAllBytes(f.FullName));Parse(doc.RootElement);}
        else s.Errors++;
    }
}
