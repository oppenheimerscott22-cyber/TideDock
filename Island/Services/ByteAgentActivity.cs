using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;

namespace AI_Island.Services;

// Desktop apps, not the shared Chromium renderers, CLI aliases or browser tabs.
internal static class ByteClients
{
    internal const string Trae="TRAE CN",Coze="扣子",Doubao="豆包工作";
    internal static readonly (string App,string Process,string AppId)[] All=[
        (Trae,"Trae CN","ByteDance.TraeCN"),(Coze,"Coze","cn.coze.desktop"),(Doubao,"DoubaoWork","DoubaoWork.ChatApp")
    ];
    internal static bool IsClient(string app)=>app is Trae or Coze or Doubao;
    internal static string Data(string home,bool local)=>home==LocalTokenStats.Home
        ?Environment.GetFolderPath(local?Environment.SpecialFolder.LocalApplicationData:Environment.SpecialFolder.ApplicationData)
        :Path.Combine(home,"AppData",local?"Local":"Roaming");
    internal static string Trajectories(string home)=>Path.Combine(Data(home,true),"DoubaoWork","User Data","Default",
        ".doubaowork","agent_mode","workspace",".sessions");
    internal static bool IsTrajectory(string path)=>Path.GetFileName(path)=="trajectory.jsonl" &&
        new FileInfo(path).Directory is {Name:"system",Parent.Parent.Name:"agents",Parent.Parent.Parent.Parent.Name:".sessions"};
    internal static string Label(JsonElement row,string field)=>row.TryGetProperty(field,out var v) &&
        v.ValueKind==JsonValueKind.String?AgentSample.Label(v.GetString()):"";
    internal static string Model(JsonElement row){
        var model=Label(row,"model");
        return model.Length==0?Label(row,"model_name"):model;
    }
    internal static double Rate(JsonElement row){
        if(row.TryGetProperty("tokens_per_second",out var r) && r.ValueKind==JsonValueKind.Number &&
            r.TryGetDouble(out double rate) && rate>0 && double.IsFinite(rate))return rate;
        if(!row.TryGetProperty("duration_ms",out var d) || d.ValueKind!=JsonValueKind.Number ||
           !d.TryGetInt64(out long ms) || ms is <1 or >3600000 ||
           !row.TryGetProperty("usage",out var usage) || usage.ValueKind!=JsonValueKind.Object)return -1;
        foreach(string name in new[]{"output_tokens","completion_tokens","outputTokens"})
            if(usage.TryGetProperty(name,out var count) && count.ValueKind==JsonValueKind.Number &&
                count.TryGetInt64(out long output) && output>0)return output*1000d/ms;
        return -1;
    }
}

internal sealed class ByteAgentActivity : IDisposable
{
    readonly record struct Source(string App,string Root,string[] Filters,bool Export=false);
    readonly record struct Activity(string App,string Model,DateTime At,double Rate,DateTime Until);
    readonly Source[] sources;
    readonly Action wake;
    readonly bool inspect;
    readonly Dictionary<string,FileSystemWatcher> watchers=new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string,Source> changed=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,Activity> runs=new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentQueue<string> errors=new();
    Task<(bool Open,Activity[] Running)>? probe;
    Activity[] controls=[];
    long nextProbe,nextAttach;

    internal ByteAgentActivity(string home,bool live,Action notify){
        wake=notify;inspect=live;
        string folder=live?LocalTokenStats.Folder:Path.Combine(home,"AppData","Local","AI-Island","TokenUsage");
        sources=[
            new(ByteClients.Trae,Path.Combine(ByteClients.Data(home,false),"Trae CN","ModularData","ai-agent","snapshot"),
                ["before-chat-turn-*","after-chat-turn-*","toolcall-*"]),
            new(ByteClients.Coze,Path.Combine(home,"Coze","Local"),[".sandbox-exec-capture-*","stdout.log","stderr.log"]),
            new(ByteClients.Doubao,ByteClients.Trajectories(home),["trajectory.jsonl"]),
            ..ByteClients.All.Select(c=>new Source(c.App,Path.Combine(folder,c.App),["*.jsonl"],true))
        ];
    }
    void Attach(){
        foreach(var src in sources){
            try{
                if(!Directory.Exists(src.Root)){
                    if(watchers.Remove(src.Root,out var old))old.Dispose();
                    continue;
                }
                if(watchers.ContainsKey(src.Root))continue;
                var w=new FileSystemWatcher(src.Root){
                    IncludeSubdirectories=!src.Export,
                    NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.DirectoryName
                };
                foreach(var pattern in src.Filters)w.Filters.Add(pattern);
                void Mark(object sender,FileSystemEventArgs e){changed[e.FullPath]=src;wake();}
                w.Created+=Mark;w.Changed+=Mark;w.Renamed+=Mark;
                w.Error+=(_,_)=>{errors.Enqueue(src.Root);wake();};
                try{w.EnableRaisingEvents=true;watchers.Add(src.Root,w);}
                catch{w.Dispose();throw;}
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception){}
        }
    }

    void Changed(Source src,string file,DateTime now){
        string name=Path.GetFileName(file);
        if(src.Export){
            if(name.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase))LastRecord(file,src.App,now,true);
            return;
        }
        if(src.App==ByteClients.Trae){
            var dir=Path.GetDirectoryName(file)!;
            if(!dir.EndsWith(@"\v2\.git\refs\tags",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lock"))return;
            string[] fields=name.Split('-');
            string id=fields switch{
                ["before" or "after","chat","turn",var turn]=>turn,
                ["toolcall",var turn,..]=>turn,_=>""
            };
            if(id.Length!=24 || !id.All(Uri.IsHexDigit))return;
            string key=Path.Combine(dir,id);
            // Close wins even when a group of notifications arrives out of order.
            if(fields[0]=="after" || File.Exists(Path.Combine(dir,"after-chat-turn-"+id))){runs.Remove(key);return;}
            if(File.Exists(file))runs[key]=new(src.App,"",default,-1,now.AddSeconds(90));
        }else if(src.App==ByteClients.Coze){
            string parent=name is "stdout.log" or "stderr.log"?Path.GetDirectoryName(file)!:file;
            if(Path.GetDirectoryName(parent)!=src.Root || !Path.GetFileName(parent).StartsWith(".sandbox-exec-capture-") ||
                !Directory.Exists(parent))return;
            // Command capture is a short pulse, not a token counter. Never open stdout or stderr.
            runs[parent]=new(src.App,"",default,-1,now.AddSeconds(8));
        }else if(ByteClients.IsTrajectory(file))LastRecord(file,src.App,now,false);
    }

    // Only the last complete record, bounded even when a tool produced a large response.
    void LastRecord(string file,string app,DateTime now,bool export){
        using var fs=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        int size=(int)Math.Min(fs.Length,256*1024);
        if(size==0)return;
        byte[] buffer=ArrayPool<byte>.Shared.Rent(size);
        try{
            fs.Position=fs.Length-size;fs.ReadExactly(buffer.AsSpan(0,size));
            int end=size;
            while(end>0 && buffer[end-1] is 10 or 13)end--;
            if(end==0)return;
            int start=Array.LastIndexOf(buffer,(byte)10,end-1)+1;
            if(start==0 && size<fs.Length)return;
            var line=buffer.AsMemory(start,end-start);
            if(line.Span.StartsWith("\uFEFF"u8))line=line[3..];
            using var doc=JsonDocument.Parse(line);
            var row=doc.RootElement;
            if(row.ValueKind!=JsonValueKind.Object)return;
            var role=ByteClients.Label(row,"role");
            DateTime stamp=now;
            if(export){
                if(!row.TryGetProperty("timestamp",out var ts) || ts.ValueKind!=JsonValueKind.String ||
                    !ts.TryGetDateTimeOffset(out var time) || time.UtcDateTime<now.AddSeconds(-90) || time.UtcDateTime>now.AddSeconds(2))return;
                stamp=time.UtcDateTime;
                var state=ByteClients.Label(row,"status");
                if(state is "finish" or "stop" or "error" or "cancel"){runs.Remove(file);return;}
                if(state is not ("start" or "running" or "step"))return;
            }else{
                if(role=="assistant" && !(row.TryGetProperty("tool_calls",out var calls) &&
                    calls.ValueKind==JsonValueKind.Array && calls.GetArrayLength()>0)){runs.Remove(file);return;}
                if(role is not ("assistant" or "tool" or "user"))return;
            }
            string model=role is "user" or "tool"?"":ByteClients.Model(row);
            double rate=role is "user" or "tool"?-1:ByteClients.Rate(row);
            runs[file]=new(app,model,rate>0?stamp:default,rate,stamp.AddSeconds(90));
        }finally{ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    internal AgentSample[] Snapshot(DateTime now,out int delay){
        long tick=Environment.TickCount64;
        while(errors.TryDequeue(out var root)){
            if(watchers.Remove(root,out var w))w.Dispose();
            nextAttach=0;
        }
        if(tick>=nextAttach){Attach();nextAttach=tick+30000;}
        foreach(var path in changed.Keys){
            if(!changed.TryRemove(path,out var source))continue;
            try{Changed(source,path,now);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){}
        }
        long next=nextAttach;
        if(inspect){
            if(probe is {IsCompleted:true}){
                if(probe.IsCompletedSuccessfully){
                    var result=probe.Result;
                    // If the app exits, the native sources cannot emit a final event.
                    foreach(var app in controls.Select(c=>c.App).Except(result.Running.Select(c=>c.App)))
                        foreach(var p in runs.Where(kv=>kv.Value.App==app).ToArray())runs.Remove(p.Key);
                    controls=result.Running;
                    nextProbe=tick+(result.Open?2300:9000);
                }else{_=probe.Exception;nextProbe=tick+9000;}
                probe=null;
            }
            if(probe==null && tick>=nextProbe){
                probe=Task.Run(Inspect);
                _=probe.ContinueWith(_=>wake(),TaskScheduler.Default);
            }
            if(probe==null)next=Math.Min(next,nextProbe);
        }
        foreach(var p in runs.ToArray()){
            if(p.Value.Until<=now)runs.Remove(p.Key);
            else next=Math.Min(next,tick+(long)(p.Value.Until-now).TotalMilliseconds);
        }
        delay=(int)Math.Clamp(next-tick,100,30000);
        var active=controls.Concat(runs.Values).Where(r=>r.Until>now);
        return active.GroupBy(r=>r.App).OrderBy(g=>g.Key,StringComparer.Ordinal).Select(group=>{
            // A UI stop button, tag and usage export can describe the same invocation.
            var best=group.OrderByDescending(r=>r.Model!="").ThenByDescending(r=>r.At).ThenByDescending(r=>r.Until).First();
            return new AgentSample(best.App,best.Model,best.At,best.Rate);
        }).ToArray();
    }
    public void Dispose(){foreach(var w in watchers.Values)w.Dispose();watchers.Clear();}

    // A visible, enabled generation control is a positive signal; an open window is not.
    // UIA stays off the feed and UI threads. Only one scan can be in flight.
    static (bool Open,Activity[] Running) Inspect(){
        bool open=false;
        List<Activity> running=[];
        using var current=Process.GetCurrentProcess();
        foreach(var client in ByteClients.All){
            foreach(var p in Process.GetProcessesByName(client.Process)){
                using(p)try{
                    if(p.SessionId!=current.SessionId || p.MainWindowHandle==0)continue;
                    open=true;
                    var root=AutomationElement.FromHandle(p.MainWindowHandle);
                    if(root.Current.ProcessId!=p.Id || !Generating(root))continue;
                    var model=Metric(root,"model-selector","modelSelector","current-model","chat-model-selector");
                    string value=Metric(root,"tokens-per-second","generation-speed","token-speed");
                    double rate=-1;
                    foreach(string suffix in new[]{" tok/s"," tokens/s"," token/s"})
                        if(value.EndsWith(suffix,StringComparison.OrdinalIgnoreCase) &&
                           double.TryParse(value[..^suffix.Length],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double n) &&
                           double.IsFinite(n) && n>0)rate=n;
                    var now=DateTime.UtcNow;
                    running.Add(new(client.App,model,rate>0?now:default,rate,now.AddSeconds(12)));
                }catch(Exception){/* Application closed or accessibility unavailable. */}
            }
        }
        return(open,running.ToArray());
    }
    static bool Generating(AutomationElement root){
        string[] labels=["停止生成","停止回答","停止输出","停止思考","停止回复","停止任务","停止运行","停止生成 (Esc)",
            "停止 (Esc)","Stop generating","Stop generation","Stop responding","Stop task","Stop agent","Stop running"];
        var names=new OrCondition(labels.Select(name=>(Condition)new PropertyCondition(AutomationElement.NameProperty,name,
            PropertyConditionFlags.IgnoreCase)).ToArray());
        var filter=new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
            names,new PropertyCondition(AutomationElement.IsEnabledProperty,true),new PropertyCondition(AutomationElement.IsOffscreenProperty,false));
        return root.FindFirst(TreeScope.Descendants,filter)!=null;
    }
    static string Metric(AutomationElement root,params string[] ids){
        var filter=new OrCondition(ids.Select(id=>(Condition)new PropertyCondition(AutomationElement.AutomationIdProperty,id)).ToArray());
        var e=root.FindFirst(TreeScope.Descendants,filter);
        return e==null || e.Current.IsOffscreen || e.Current.IsPassword?"":AgentSample.Label(e.Current.Name);
    }
}
