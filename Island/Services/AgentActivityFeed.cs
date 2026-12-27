using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace AI_Island.Services;

internal readonly record struct AgentSample(string App, string Model, DateTime At, double Speed)
{
    internal static string Label(string? text) {
        if (string.IsNullOrWhiteSpace(text) || text.Length>110 || text.Any(char.IsControl)) return "";
        return text.Trim();
    }
}

// Observe local activity only. Never copy messages, arguments or prompts to the UI.
internal sealed class AgentActivityFeed
{
    readonly string home;
    readonly byte[] buffer=new byte[256*1024];
    readonly Dictionary<string,Session> sessions=new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string,string> dirty=new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim wake=new(0,1);
    readonly ConcurrentQueue<(string Body,DateTime Received)> signals=new();
    readonly record struct Source(string Folder,string App);
    sealed class Session(string app)
    {
        public readonly string App=app;
        public long Offset;
        public bool Skip,Running,Ended;
        public DateTime Last,Previous,Sampled;
        public double Rate=-1;
        public string Model="", LastStep="";
        public void Start(DateTime time){
            Last=Previous=time; Running=true; Ended=false; Sampled=default;
            Rate=-1; Model=""; LastStep="";
        }
        public void End(DateTime time){
            Last=time; Running=false; Ended=true;
        }
        public void Count(DateTime time,long tokens,string step){
            if(tokens<=0 || step!="" && LastStep==step) return;
            var elapsed=(time-Previous).TotalSeconds;
            LastStep=step;
            if(Previous!=default && elapsed>=.25 && elapsed<1200) {
                Sampled=time; Rate=tokens/elapsed;
            }
            Previous=time;
        }
    }

    public AgentActivityFeed(string? folder=null) {
        home=folder??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    void Ping(){
        if(wake.CurrentCount==0)try{wake.Release();}catch(SemaphoreFullException){}
    }

    // The Antigravity notifier sends only event, UUID, model and optional output count.
    public async Task Listen(CancellationToken token){
        while(!token.IsCancellationRequested){
            try{
                await using var pipe=new NamedPipeServerStream("AI-Island.AgentStatus.v1",PipeDirection.In,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,1024,1024);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var read=CancellationTokenSource.CreateLinkedTokenSource(token);
                read.CancelAfter(1000);
                byte[] data=new byte[640];
                int n=await pipe.ReadAtLeastAsync(data,data.Length,false,read.Token).ConfigureAwait(false);
                if(n>0 && n<data.Length){
                    signals.Enqueue((Encoding.UTF8.GetString(data,0,n),DateTime.UtcNow)); Ping();
                }
            }catch(OperationCanceledException){ if(token.IsCancellationRequested)return; }
             catch(Exception e) when(e is IOException or UnauthorizedAccessException){
                await Task.Delay(3000,token).ConfigureAwait(false);
             }
        }
    }
    internal void Signal(string body, DateTime now){
        var fields=body.Split('\t');
        if(fields.Length!=4 || !Guid.TryParse(fields[1],out var id))return;
        string key="agy:"+id.ToString("N");
        if(fields[0]=="Stop"){sessions.Remove(key);return;}
        if(fields[0] is not ("PreInvocation" or "PostInvocation"))return;
        if(!sessions.TryGetValue(key,out var s)){
            // A late result after Stop must not recreate a completed conversation.
            if(fields[0]!="PreInvocation")return;
            sessions[key]=s=new Session("Antigravity");
        }
        s.Running=true;s.Last=now;
        var label=AgentSample.Label(fields[2]);
        if(label!=""){
            if(s.Model!=label)s.Rate=-1;
            s.Model=label;
        }
        if(fields[0]=="PreInvocation")s.Previous=now;
        else {
            s.Rate=-1; s.Sampled=default;
            if(long.TryParse(fields[3],out var count))s.Count(now,count,"");
        }
    }

    public async Task Watch(Action<AgentSample[]> send,CancellationToken token){
        var roots=new[]{
            new Source(Path.Combine(home,".workbuddy-ai","projects"),"WorkBuddy"),
            new Source(Path.Combine(home,".workbuddy","projects"),"WorkBuddy"),
            new Source(Path.Combine(home,".claude","projects"),"Claude Code")
        };
        var watchers=new Dictionary<string,FileSystemWatcher>();
        var waiting=new Dictionary<string,FileSystemWatcher>();
        AgentSample[] last=[];
        void Mark(string path,string app){
            if(!Guid.TryParse(Path.GetFileNameWithoutExtension(path),out _))return;
            dirty[path]=app; Ping();
        }
        try{
            long next=0;
            while(!token.IsCancellationRequested){
                long clock=Environment.TickCount64;
                if(clock>=next){
                    next=clock+60000;
                    foreach(var src in roots){
                        try{
                            if(!Directory.Exists(src.Folder)){
                                if(watchers.Remove(src.Folder,out var removed))removed.Dispose();
                                string parent=Path.GetDirectoryName(src.Folder)!;
                                if(!waiting.ContainsKey(src.Folder) && Directory.Exists(parent)){
                                    var pending=new FileSystemWatcher(parent,Path.GetFileName(src.Folder)){
                                        NotifyFilter=NotifyFilters.DirectoryName
                                    };
                                    pending.Created+=(_,_)=>{ dirty["*"]="";Ping(); };
                                    pending.Renamed+=(_,_)=>{ dirty["*"]="";Ping(); };
                                    waiting.Add(src.Folder,pending);
                                    pending.EnableRaisingEvents=true;
                                }
                                continue;
                            }
                            if(waiting.Remove(src.Folder,out var old))old.Dispose();
                            if(!watchers.ContainsKey(src.Folder)){
                                var w=new FileSystemWatcher(src.Folder,"*.jsonl"){
                                    IncludeSubdirectories=true,
                                    NotifyFilter=NotifyFilters.Size|NotifyFilters.LastWrite|NotifyFilters.FileName
                                };
                                w.Created+=(_,e)=>Mark(e.FullPath,src.App);
                                w.Changed+=(_,e)=>Mark(e.FullPath,src.App);
                                w.Renamed+=(_,e)=>{Mark(e.OldFullPath,src.App);Mark(e.FullPath,src.App);};
                                w.Deleted+=(_,e)=>Mark(e.FullPath,src.App);
                                w.Error+=(_,_)=>{dirty["*"]="";Ping();};
                                watchers.Add(src.Folder,w);w.EnableRaisingEvents=true;
                            }
                            foreach(var f in new DirectoryInfo(src.Folder).EnumerateFiles("*.jsonl",
                                new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=1,
                                    AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true}))
                                if(f.LastWriteTimeUtc>DateTime.UtcNow.AddMinutes(-20)) Mark(f.FullName,src.App);
                        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){}
                    }
                }
                if(dirty.TryRemove("*",out _)){
                    foreach(var w in watchers.Values)w.Dispose();
                    watchers.Clear();next=0;
                }
                foreach(var file in dirty.Keys){
                    if(file=="*" || !dirty.TryRemove(file,out string? app))continue;
                    try{Tail(file,app);}
                    catch(IOException e) when(e is FileNotFoundException or DirectoryNotFoundException){sessions.Remove(file);}
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
                }
                while(signals.TryDequeue(out var data)) Signal(data.Body,data.Received);
                var curr=Snapshot(DateTime.UtcNow);
                if(!curr.SequenceEqual(last)){last=curr;send(curr);}
                if(next==0)continue;
                int timeout=(int)Math.Clamp(next-Environment.TickCount64,100,60000);
                if(await wake.WaitAsync(timeout,token).ConfigureAwait(false))
                    await Task.Delay(160,token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException) when(token.IsCancellationRequested){}
        finally{
            foreach(var w in watchers.Values)w.Dispose();
            foreach(var w in waiting.Values)w.Dispose();
        }
    }

    internal AgentSample[] Snapshot(DateTime now){
        foreach(var p in sessions.ToArray())
            if(p.Value.Last<now.AddMinutes(-20))sessions.Remove(p.Key);
        // Choose the latest state before filtering: a completed mirror wins over a stale active copy.
        return sessions
            .GroupBy(x=>x.Value.App+":"+Path.GetFileName(x.Key),StringComparer.OrdinalIgnoreCase)
            .Select(g=>g.MaxBy(x=>(x.Value.Last,x.Value.Ended)).Value)
            .Where(s=>s.Running)
            .Select(s=>new AgentSample(s.App,s.Model,s.Sampled,s.Rate)).ToArray();
    }

    internal void Tail(string path,string app){
        using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        long end=fs.Length;
        if(!sessions.TryGetValue(path,out var s)||s.Offset>end){
            sessions[path]=s=new Session(app);
            s.Offset=Math.Max(0,end-1024*1024);s.Skip=s.Offset!=0;
        }
        while(s.Offset<end){
            fs.Position=s.Offset;
            int len=fs.ReadAtLeast(buffer,(int)Math.Min(end-s.Offset,buffer.Length),false);
            int start=0;
            while(start<len){
                int n=buffer.AsSpan(start,len-start).IndexOf((byte)'\n');
                if(n<0)break;
                if(!s.Skip && n>0) Parse(s,buffer.AsMemory(start,n));
                s.Skip=false;start+=n+1;
            }
            if(start==0){
                if(len<buffer.Length)break;
                s.Skip=true;start=len;
            }
            s.Offset+=start;
        }
    }

    static JsonElement Get(JsonElement j,string key) =>
        j.ValueKind==JsonValueKind.Object && j.TryGetProperty(key,out var v)?v:default;
    static string Str(JsonElement j,string k) =>
        Get(j,k) is {ValueKind:JsonValueKind.String} v?v.GetString()??"":"";
    static long Num(JsonElement j,string k) =>
        Get(j,k) is {ValueKind:JsonValueKind.Number} v && v.TryGetInt64(out long n)?n:0;
    static bool Interrupted(JsonElement content){
        // Compare only Claude's exact built-in markers. Do not materialize a user's message.
        if(content.ValueKind==JsonValueKind.Array && content.GetArrayLength()==1)
            content=Get(content[0],"text");
        return content.ValueKind==JsonValueKind.String &&
            (content.ValueEquals("[Request interrupted by user]") ||
             content.ValueEquals("[Request interrupted by user for tool use]"));
    }
    static void Parse(Session s, ReadOnlyMemory<byte> line){
        try{
            using var doc=JsonDocument.Parse(line);
            var j=doc.RootElement;
            string type=Str(j,"type");
            var stamp=Get(j,"timestamp");
            DateTime time;
            if(stamp.ValueKind==JsonValueKind.Number)
                time=DateTimeOffset.FromUnixTimeMilliseconds(stamp.GetInt64()).UtcDateTime;
            else if(stamp.ValueKind==JsonValueKind.String && stamp.TryGetDateTimeOffset(out var dt))time=dt.UtcDateTime;
            else return;
            if(time>DateTime.UtcNow.AddMinutes(1) || time<s.Last)return;
            if(s.App=="WorkBuddy"){
                if(type is "acp-terminal-state" or "abort" or "cancelled"){s.End(time);return;}
                if(type=="message" && Str(j,"role")=="user"){s.Start(time);return;}
                if(s.Ended || type is not ("message" or "reasoning" or "function_call" or "function_call_result"))return;
                s.Last=time;
                var p=Get(j,"providerData");
                string model=AgentSample.Label(Str(p,"requestModelName"));
                if(model=="")model=AgentSample.Label(Str(p,"model"));
                if(model!=""){if(model!=s.Model)s.Rate=-1;s.Model=model;}
                s.Running=true;
                var tokens=Num(Get(p,"usage"),"outputTokens");
                if(tokens==0)tokens=Num(Get(p,"rawUsage"),"completion_tokens");
                string step=Str(p,"messageId");
                if(step=="")step=Str(j,"id");
                s.Count(time,tokens,step);
                return;
            }
            if(Get(j,"isSidechain").ValueKind==JsonValueKind.True)return;
            if(type=="system" && Str(j,"subtype") is "turn_duration" or "api_error"){s.End(time);return;}
            if(type=="user"){
                var content=Get(Get(j,"message"),"content");
                if(Interrupted(content)){s.End(time);return;}
                if(content.ValueKind==JsonValueKind.Array && content.GetArrayLength()>0 &&
                   Str(content[0],"type")=="tool_result"){
                    if(s.Running)s.Last=time;
                    return;
                }
                s.Start(time);return;
            }
            if(type!="assistant")return;
            var msg=Get(j,"message");
            var name=AgentSample.Label(Str(msg,"model"));
            if(name=="<synthetic>"){s.End(time);return;}
            if(s.Ended)return;
            s.Last=time;
            if(name!=""){if(s.Model!=name)s.Rate=-1;s.Model=name;}
            s.Running=Str(msg,"stop_reason") is not ("end_turn" or "stop_sequence" or "max_tokens" or "refusal");
            s.Count(time,Num(Get(msg,"usage"),"output_tokens"),Str(msg,"id"));
            if(!s.Running)s.End(time);
        }catch(Exception e) when(e is JsonException or InvalidOperationException or ArgumentException or FormatException){}
    }
}
