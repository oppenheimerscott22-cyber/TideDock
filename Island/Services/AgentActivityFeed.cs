using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace AI_Island.Services;

internal readonly record struct AgentSample(string App, string Model, DateTime At, double Speed)
{
    internal long Output {get;init;}
    internal int Steps {get;init;}
    internal static string Label(string? text) {
        if (string.IsNullOrWhiteSpace(text) || text.Length>110 || text.Any(char.IsControl)) return "";
        return text.Trim();
    }
}

// Activity samples never carry prompts, arguments or bodies. Only a successful
// end event can emit a short, filtered local result via a separate callback.
internal sealed class AgentActivityFeed
{
    internal Action<string,string,int>? Completed;
    readonly DateTime started=DateTime.UtcNow;
    readonly HashSet<int> reported=[];
    Session NewSession(string app,string id){
        var session=new Session(app);
        session.Finish=(time,body)=>{
            if(Completed==null || time<started || !SuiteLink.Tasks)return;
            int key=HashCode.Combine(app,id,time.Ticks);
            if(reported.Count>=384)reported.Clear();
            if(reported.Add(key))Completed(app,body,key);
        };
        return session;
    }
    internal static string ResultPreview(JsonElement content){
        if(content.ValueKind==JsonValueKind.String)return IslandTaskFeed.Preview(content.GetString());
        if(content.ValueKind==JsonValueKind.Array){
            foreach(var block in content.EnumerateArray().Reverse()){
                if(Str(block,"type") is not ("text" or "output_text" or "plain_text"))continue;
                var value=Str(block,"text");
                if(!string.IsNullOrWhiteSpace(value))return IslandTaskFeed.Preview(value);
            }
        }
        return "";
    }
    readonly string home;
    readonly bool live;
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
        public long Output;
        public int Steps;
        public Action<DateTime,string>? Finish;
        public string Preview="";
        public void Start(DateTime time){
            Last=Previous=time; Running=true; Ended=false; Sampled=default;
            Output=0;Steps=0;Preview="";
            Rate=-1; Model=""; LastStep="";
        }
        public void End(DateTime time,bool finished=false){
            if(finished && !Ended){
                string usage=Output>0?$"本轮已记录输出 {Output:N0} tok":"查看运行结果";
                Finish?.Invoke(time,Preview is "" or "点击查看结果"?usage:Preview);
            }
            Preview="";
            Last=time; Running=false; Ended=true;
        }
        public void Count(DateTime time,long tokens,string step){
            if(tokens<=0 || step!="" && LastStep==step) return;
            Output+=tokens;Steps++;
            var elapsed=(time-Previous).TotalSeconds;
            LastStep=step;
            if(Previous!=default && elapsed>=.25 && elapsed<1200) {
                Sampled=time; Rate=tokens/elapsed;
            }
            Previous=time;
        }
    }

    public AgentActivityFeed(string? folder=null) {
        live=folder==null;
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
        if(fields[0]=="Stop"){
            if(sessions.Remove(key,out var last))last.End(now,true);
            return;
        }
        if(fields[0] is not ("PreInvocation" or "PostInvocation"))return;
        if(!sessions.TryGetValue(key,out var s)){
            // A late result after Stop must not recreate a completed conversation.
            if(fields[0]!="PreInvocation")return;
            sessions[key]=s=NewSession("Antigravity",key);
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
        using var byteFeed=new ByteAgentActivity(home,live,Ping);
        var roots=new List<Source>{
            new Source(Path.Combine(home,".workbuddy","projects"),LocalTokenStats.BuddyCN),
            new Source(Path.Combine(home,".workbuddy-ai","projects"),LocalTokenStats.BuddyAI),
            new Source(Path.Combine(home,".claude","projects"),"Claude Code")
        };
        var watchers=new Dictionary<string,FileSystemWatcher>();
        var waiting=new Dictionary<string,FileSystemWatcher>();
        AgentSample[] last=[];
        void Mark(string path,string app){
            if(app==DshJournal.App ? !DshJournal.IsSession(path) :
                !Guid.TryParse(Path.GetFileNameWithoutExtension(path),out _))return;
            dirty[path]=app; Ping();
        }
        try{
            long next=0;
            while(!token.IsCancellationRequested){
                long clock=Environment.TickCount64;
                if(clock>=next){
                    next=clock+60000;
                    string dshRoot="";
                    try{dshRoot=DshJournal.Root(home,live?LocalTokenStats.Folder:null);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
                    var previous=roots.FirstOrDefault(x=>x.App==DshJournal.App);
                    if(previous.Folder!=dshRoot){
                        if(previous.Folder!=null){
                            roots.Remove(previous);
                            if(watchers.Remove(previous.Folder,out var active))active.Dispose();
                            if(waiting.Remove(previous.Folder,out var pendingRoot))pendingRoot.Dispose();
                            foreach(var path in sessions.Where(p=>p.Value.App==DshJournal.App).Select(p=>p.Key).ToArray())sessions.Remove(path);
                            foreach(var item in dirty.Where(p=>p.Value==DshJournal.App))dirty.TryRemove(item.Key,out _);
                        }
                        if(dshRoot.Length>0 && !roots.Any(x=>x.Folder.Equals(dshRoot,StringComparison.OrdinalIgnoreCase)))
                            roots.Add(new Source(dshRoot,DshJournal.App));
                    }
                    foreach(var src in roots){
                        try{
                            bool dsh=src.App==DshJournal.App;
                            string pattern=dsh?"*.*json*":"*.jsonl";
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
                                var w=new FileSystemWatcher(src.Folder,pattern){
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
                            foreach(var f in new DirectoryInfo(src.Folder).EnumerateFiles(pattern,
                                new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=dsh?int.MaxValue:1,
                                    AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Offline,IgnoreInaccessible=true}))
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
                    catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
                }
                while(signals.TryDequeue(out var data)) Signal(data.Body,data.Received);
                var now=DateTime.UtcNow;
                var more=byteFeed.Snapshot(now,out int refresh);
                AgentSample[] curr=[..Snapshot(now),..more];
                if(!curr.SequenceEqual(last)){last=curr;send(curr);}
                if(next==0)continue;
                int timeout=(int)Math.Clamp(next-Environment.TickCount64,100,refresh);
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
            .GroupBy(x=>x.Value.App+":"+(x.Value.App==DshJournal.App?DshJournal.SessionId(x.Key):Path.GetFileName(x.Key)),StringComparer.OrdinalIgnoreCase)
            .Select(g=>g.MaxBy(x=>(x.Value.Last,x.Value.Ended)).Value)
            .Where(s=>s.Running)
            .Select(s=>new AgentSample(s.App,s.Model,s.Sampled,s.Rate){Output=s.Output,Steps=s.Steps}).ToArray();
    }

    internal void Tail(string path,string app){
        using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        long end=fs.Length;
        if(app==DshJournal.App){
            if(!sessions.TryGetValue(path,out var run) || run.Offset>end)sessions[path]=run=NewSession(app,DshJournal.SessionId(path));
            if(run.Offset<end)run.Offset=DshJournal.ReadLive(fs,run.Offset,end,entry=>DshEvent(run,entry),(msg,data,time)=>{
                if(Completed==null || !SuiteLink.Tasks || !run.Running || time<started || time<run.Last)return;
                var text=ResultPreview(Get(msg,"content"));
                if(text=="")text=ResultPreview(Get(data,"content"));
                if(text=="")text=ResultPreview(Get(data,"text"));
                run.Preview=text;
            });
            return;
        }
        if(!sessions.TryGetValue(path,out var s)||s.Offset>end){
            sessions[path]=s=NewSession(app,Path.GetFileName(path));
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

    static void DshEvent(Session s,DshJournal.Entry e){
        DateTime time=e.Time;
        if(time>DateTime.UtcNow.AddMinutes(1) || time<s.Last)return;
        if(e.Type is "turn/end" or "turn/cancel" or "turn/error" or "session/end-seed"){
            s.End(time,e.Type=="turn/end" && s.Running);return;
        }
        if(e.Type=="turn/start"){
            var inherited=s.Model;
            s.Start(time);s.Model=inherited;
        }
        if(e.Model!="" && s.Model!=e.Model){s.Model=e.Model;s.Rate=-1;s.Sampled=default;}
        if(!s.Running)return;
        s.Last=time;
        if(e.Type=="step/start")s.Previous=time;
        if(e.Type=="assistant/message")s.Count(time,e.Output,e.Id);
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
            if(LocalTokenStats.IsBuddy(s.App)){
                if(type is "acp-terminal-state" or "abort" or "cancelled"){
                    s.End(time,s.Running && type=="acp-terminal-state" && Str(j,"state") is "completed" or "success" or "done");return;
                }
                bool start=type=="message" && Str(j,"role")=="user";
                if(start)s.Start(time);
                if(type=="message" && Str(j,"role")=="assistant" && SuiteLink.Tasks)s.Preview=ResultPreview(Get(j,"content"));
                if(s.Ended || type=="model-usage" && !s.Running ||
                   type is not ("message" or "reasoning" or "function_call" or "function_call_result" or "model-usage"))return;
                s.Last=time;
                var p=Get(j,"providerData");
                // requestModelName may be a routing alias, or identical across regions.
                string model=AgentSample.Label(Str(p,"model"));
                if(model=="")model=AgentSample.Label(Str(p,"requestModelName"));
                if(model=="")model=AgentSample.Label(Str(p,"requestModelId"));
                if(model!=""){if(model!=s.Model){s.Rate=-1;s.Sampled=default;}s.Model=model;}
                s.Running=true;
                if(start)return;
                if(type=="function_call_result"){s.Previous=time;return;}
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
            if(!s.Running){
                if(SuiteLink.Tasks)s.Preview=ResultPreview(Get(msg,"content"));
                s.End(time,Str(msg,"stop_reason") is "end_turn" or "stop_sequence");
            }
        }catch(Exception e) when(e is JsonException or InvalidOperationException or ArgumentException or FormatException){}
    }
}
