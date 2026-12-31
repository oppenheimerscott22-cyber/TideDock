using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
internal static partial class AgentJobs {
    static readonly TurnBook lanes=new();
    internal static object Recent(string owner,long epoch){
        lock(gate)return lanes.Values.Where(x=>x.Row.Owner==owner&&x.Row.Epoch==epoch).Select(x=>new{
            agent=x.Row.Agent,thread=x.Row.Thread,request=x.Row.Request,pc=x.Row.FromPc,busy=x.Row.Busy,stamp=x.Row.Stamp,
            notice=TaskNotice.Kind(x.Row,x.Form!=null),noticeSeq=TaskNotice.Sequence(x.Row,x.Form?.Ticket)
        }).ToArray();
    }
    static Slot? For(string rid)=>lanes.Find(rid);
    static void Report(PhoneJob row,bool partial=false){
        lock(gate)lanes.Report(row,Ledger,partial);
    }
    static int Start(PhoneJob row,Func<bool> live,Func<bool> sync,bool preapproved,string image=""){
        if(image.Length>0)row=row with{FileDigest=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(image)))};
        Slot? slot;
        lock(gate){
            if(!live()||row.Origin!=""&&!sync())return 403;
            var status=lanes.Admit(row,Ledger,out slot);
            if(slot==null)return status;
        }
        _=Task.Run(async ()=>{
            try{await Run(row,live,sync,preapproved,slot.Stop.Token,image);}
            finally{slot.Stop.Dispose();}
        });
        return 202;
    }
    internal sealed record Space(string Owner,string Key,string Label,string Root,bool Write);
    static Space? Project(string owner){
        if(!OperatingSystem.IsWindows())return null;
        try{
            var path=Path.Combine(Home,"AgentProject.bin");
            if(!File.Exists(path))return null;
            var w=JsonSerializer.Deserialize<Space>(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser));
            if(w==null||w.Owner!=owner||!AgentLedger.Valid(w.Key)||!Path.IsPathFullyQualified(w.Root)||w.Root.StartsWith(@"\\")||!Directory.Exists(w.Root))return null;
            var dir=new DirectoryInfo(w.Root);
            if(dir.Parent==null||dir.FullName.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),StringComparison.OrdinalIgnoreCase))return null;
            for(var p=dir;p!=null;p=p.Parent)if(p.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            return w;
        }catch{return null;}
    }
    static async Task Query(HttpContext ctx,string owner,DateTime epoch,Func<bool> live,string rid){
        var q=ctx.Request.Query;var res=ctx.Response;
        if(q["options"]=="1"){
            var w=Project(owner);
            string provider=q["agent"].ToString();
            if(provider!=""&&!Known(provider)){res.StatusCode=400;return;}
            if(q.ContainsKey("engine")&&!AgentClients.Matches(provider,q["engine"].ToString())){res.StatusCode=409;return;}
            string thread=q["thread"].ToString();
            if(thread!=""&&!AgentLedger.Valid(thread)){res.StatusCode=400;return;}
            // Do not forward App originals to ACP. Explicit choices require
            // an upgraded sidecar and a matching model in the native directory.
            if(provider=="agy"&&thread!=""&&AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner)&&
               AgentAgyApp.Index(ProfileRoot).FirstOrDefault(e=>e.Key==thread) is {} originalApp){
                bool ready=await AgentAgyApp.Probe(originalApp,ctx.RequestAborted)=="ready";
                var picker=ready?await AgentAppPicker.Read(originalApp,ctx.RequestAborted,q["refresh"]=="1"):new AgentAppPicker.Choices([],"","");
                var active=picker.Items.FirstOrDefault(m=>m.Id==picker.Bound);
                if(!live()||!AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner)){res.StatusCode=403;return;}
                await res.WriteAsJsonAsync(new{protocol=8,agent=provider,thread,engine=AgentClients.Engine(provider),
                    original=true,sessionSurface="app",selectionSource="session",unlisted=false,
                    missing=Array.Empty<string>(),pending=Array.Empty<string>(),project="",label="",writable=false,
                    desktopQueue=false,requiresLogin=false,connectorReady=ready,
                    models=picker.Items,levels=active?.Efforts??[],effortLabels=active?.EffortLabels??new Dictionary<string,string>(),
                    modelWire=picker.Items.Length>0?"sidecar-v2":"",manualModel=false,computed=true,
                    conversationModel=picker.Bound,conversationEffort=picker.Effort,imageInput=false});
                return;
            }
            if(thread!=""&&AgentClients.Buddy(provider)&&AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner)){
                var entries=AgentSources.Index(ProfileRoot,provider);
                if(AgentSources.BuddyUnavailable(entries)){res.StatusCode=503;return;}
                if(entries.FirstOrDefault(e=>e.Key==thread) is {BuddyDesktop:true} originalTask){
                    bool Allowed()=>live()&&AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner)&&
                        AgentAccess.Native(Path.Combine(Home,"Link"),owner,epoch.Ticks);
                    var items=await AgentBuddyDesktop.Catalog(ProfileRoot,originalTask,Allowed,ctx.RequestAborted,q["refresh"]=="1");
                    var active=items.FirstOrDefault(x=>x.Id==originalTask.Model);
                    if(!live()||!AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner)){res.StatusCode=403;return;}
                    await res.WriteAsJsonAsync(new{protocol=8,agent=provider,thread,engine=AgentClients.Engine(provider),
                        original=true,selectionSource="session",unlisted=active==null,connectorReady=active!=null&&Allowed(),
                        missing=Array.Empty<string>(),pending=Array.Empty<string>(),project="",label="",writable=false,
                        desktopQueue=false,requiresLogin=false,models=items,levels=active?.Efforts??[],
                        effortLabels=active?.EffortLabels??new Dictionary<string,string>(),modelWire="buddy-ui-v1",
                        manualModel=false,computed=true,conversationModel=originalTask.Model,conversationEffort=originalTask.Effort,imageInput=false});
                    return;
                }
            }
            var discovery=await DiscoverClients(ctx.RequestAborted);
            var models=discovery.Missing.Contains(provider)||discovery.Pending.Contains(provider)
                ?Array.Empty<ModelOption>():await Models(provider,ctx.RequestAborted,q["refresh"]=="1");
            string conversationModel="",conversationEffort="",selectionSource="";
            bool original=false,unlisted=false;
            bool readSession=thread!=""&&provider!=""&&AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner);
            if(readSession){
                if(provider=="agy"){
                    // Never substitute a new thread when a cold or failed ACP
                    // session index prevents verifying the desktop route.
                    using var probe=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                    probe.CancelAfter(10000);
                    try{await AgentArchive.Warm(probe.Token,q["refresh"]=="1");}
                    catch(OperationCanceledException)when(!ctx.RequestAborted.IsCancellationRequested){res.StatusCode=503;return;}
                    if(AgentArchive.Unavailable){res.StatusCode=503;return;}
                }
                var routing=new AgentRoutes(ProfileRoot,provider,true);
                if(AgentSources.BuddyUnavailable(routing.Extra)){res.StatusCode=503;return;}
                var previous=routing.Project(Ledger.All(owner,provider)).LastOrDefault(x=>x.Thread==thread&&x.Status is "done" or "partial");
                original=routing.IsDesktop(thread);
                conversationModel=previous?.AppliedModel??"";
                conversationEffort=previous?.AppliedEffort??"";
                if(conversationModel!="")selectionSource="receipt";
                if(provider=="agy"){
                    var entry=AgentRoutes.Original(routing.Extra,original?thread:"",previous?.Native??"");
                    if(entry!=null&&AgentAgyAppRecords.IsApp(entry)){res.StatusCode=409;return;}
                    if(previous!=null&&(previous.Status!="done"||previous.Epoch!=epoch.Ticks||entry!=null&&entry.Id!=previous.Native)){
                        conversationModel=conversationEffort=selectionSource="";
                    }
                    if(entry is {Model.Length:>0}&&SupportedModel(entry.Model)){
                        conversationModel=entry.Model;selectionSource="session";
                        conversationEffort=Levels(provider).Contains(entry.Effort)?entry.Effort:"";
                    }
                }
                if(provider=="codex"&&routing.Files?.Info.GetValueOrDefault(original?thread:routing.Key(previous?.Native??"")) is {Archived:false} meta){
                    if(meta.Model!=""&&SupportedModel(meta.Model)){
                        if(meta.Model!=conversationModel)conversationEffort="";
                        conversationModel=meta.Model;selectionSource="session";
                        if(Levels(provider).Contains(meta.Effort))conversationEffort=meta.Effort;
                    }
                }
                if(AgentClients.Buddy(provider)||provider is "opencode" or "mimo"){
                    var entry=AgentRoutes.Original(routing.Extra,original?thread:"",previous?.Native??"");
                    if(AgentClients.Buddy(provider)&&previous!=null&&entry!=null&&entry.Id!=previous.Native)
                        conversationModel=conversationEffort=selectionSource="";
                    var configured=AgentClients.Buddy(provider)?AgentSources.BuddySelection(entry):(entry?.Model??"",entry?.Effort??"");
                    var own=configured.Item1;
                    if(own!=""){
                        if(own!=conversationModel)conversationEffort="";
                        conversationModel=own;selectionSource="session";
                        if(configured.Item2!="")conversationEffort=configured.Item2;
                    }
                }
                if(!models.Any(x=>x.Id==conversationModel)){unlisted=conversationModel!="";conversationModel="";conversationEffort="";selectionSource="";}
            }
            if(!live()||readSession&&!AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner)){res.StatusCode=403;return;}
            var effective=models.FirstOrDefault(x=>x.Id==conversationModel)??models.FirstOrDefault(x=>x.Default);
            if(conversationEffort!=""&&effective?.Efforts.Contains(conversationEffort)!=true)conversationEffort="";
            var levels=unlisted?[]:effective?.Efforts??(models.Length==0?[]:models[0].Efforts.Where(e=>models.All(x=>x.Efforts.Contains(e))).ToArray());
            await res.WriteAsJsonAsync(new{protocol=8,agent=provider,thread,engine=AgentClients.Engine(provider),original,selectionSource,unlisted,missing=discovery.Missing,pending=discovery.Pending,project=w?.Key,label=w?.Label,writable=w?.Write==true,
                desktopQueue=provider=="codex"&&original&&AgentAccess.Native(Path.Combine(Home,"Link"),owner,epoch.Ticks),
                requiresLogin=NeedsLogin(provider),
                models,levels,effortLabels=MenuEffortLabels(effective,models,levels),manualModel=false,computed=true,conversationModel,conversationEffort,
                imageInput=AgentFiles.ImageRoute(provider)&&ImageSupported(provider)});return;
        }
        if(!long.TryParse(q["since"],out long since))since=-1;
        bool stream=rid!=""&&q["stream"]=="1"&&q.ContainsKey("agent")&&q.ContainsKey("thread")&&q.ContainsKey("engine");
        // Keep protocol 8 for compatibility. Only a fully addressed, opted-in
        // task gets recovery metadata; do not resolve "latest" on a bad cursor.
        bool resume=q["resume"]=="1";
        if(resume&&(!stream||!Known(q["agent"].ToString())||!AgentLedger.Valid(q["thread"].ToString())||
           q["engine"].ToString()!=AgentClients.Engine(q["agent"].ToString()))){res.StatusCode=400;return;}
        if(!int.TryParse(q["have"],out int have))have=-1;
        (long From,string Prefix) prior=(-1,"");
        Task? change=null;
        if(rid!=""&&q.ContainsKey("since"))lock(gate){
            var wait=For(rid);
            // The phone might have just lost its in-memory prefix. Waiting for
            // a new publication in this case leaves it stuck on an idle turn.
            if(wait!=null&&wait.Key.Matches(owner,epoch.Ticks,q)&&(!resume||have==wait.Row.Answer.Length))
                change=wait.Watch(since);
        }
        if(change!=null)try{await change.WaitAsync(TimeSpan.FromSeconds(12),ctx.RequestAborted);}catch(TimeoutException){}
        PhoneJob? j;long version;AgentQuestions? form;string steerTurn="";
        bool unreadable=false,resident;
        lock(gate){
            var slot=rid!=""?For(rid):q.ContainsKey("agent")?lanes.ByAgent(q["agent"].ToString()):lanes.Latest;
            version=slot?.Revision??0;
            form=slot?.Row.Busy==true?slot.Form:null;
            if(slot?.Steer is {} steer&&slot.Key.Matches(owner,epoch.Ticks,q)&&steer.Available)steerTurn=steer.Key;
            resident=slot!=null;
            j=slot?.Row;
            if(j==null&&rid!=""){
                if(resume)unreadable=!Ledger.TryLookup(rid,out j);
                else j=Ledger.Read(rid);
            }
            if(stream&&slot!=null&&slot.Key.Matches(owner,epoch.Ticks,q))
                prior=slot.SnapshotBase(since,have);
            if(slot==null&&j is {Busy:true})j=AgentLedger.Interrupted(j);
        }
        if(!live()){res.StatusCode=403;return;}
        bool trusted=Trusted(owner);
        if(!trusted)steerTurn="";
        if(j==null||!TurnKey.Of(j).Matches(owner,epoch.Ticks,q)){
            // Echo only the caller-supplied route, never a foreign receipt.
            // Neither case is evidence that the original submission failed.
            if(resume)await res.WriteAsJsonAsync(new{protocol=8,resume=1,trusted,status="idle",request=rid,
                agent=q["agent"].ToString(),engine=q["engine"].ToString(),thread=q["thread"].ToString(),
                receipt=unreadable?"unavailable":"missing",frame="none",retryMs=unreadable?3500:1500});
            else await res.WriteAsJsonAsync(new{protocol=4,trusted,status="idle"});
            return;
        }
        if(j.Status=="unknown"&&AgentClients.Buddy(j.Agent)&&j.Origin!=""&&trusted&&
           AgentSources.Enabled(owner)&&AgentAccess.Native(Path.Combine(Home,"Link"),owner,epoch.Ticks)&&
           AgentSources.Index(ProfileRoot,j.Agent).FirstOrDefault(e=>e.Key==j.Origin) is {BuddyDesktop:true} incomingTask){
            j=AgentBuddyDesktop.Reconcile(ProfileRoot,incomingTask,j);
            if(!live()||!AgentSources.Enabled(owner)){res.StatusCode=403;return;}
        }
        long elapsedMs=j.Busy?Math.Max(0,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-j.Stamp):j.DurationMs;
        // Only the answer is incremental. Stage, progress and form fields remain
        // self-contained even after reconnect. Final receipts are always whole.
        bool incremental=prior.From>=0&&j.Busy&&j.Answer.StartsWith(prior.Prefix,StringComparison.Ordinal);
        string answer=incremental?j.Answer[prior.Prefix.Length..]:j.Answer;
        string receipt=j.Status is "interrupted" or "unknown"?"interrupted":resident?"live":"stored";
        await res.WriteAsJsonAsync(new{protocol=8,trusted,agent=j.Agent,engine=AgentClients.Engine(j.Agent),request=j.Request,thread=j.Thread,elapsedMs,stamp=j.Stamp,
            resume=resume?1:0,receipt,frame=incremental?"delta":"snapshot",
            status=j.Status=="starting"?"running":j.Status,answer,detail=j.Detail,supplements=j.SupplementText,
            stream=stream?1:0,baseRevision=incremental?prior.From:-1,offset=incremental?prior.Prefix.Length:0,
            steps=j.Steps??[],model=j.AppliedModel,effort=j.AppliedEffort,requestedModel=j.Model,requestedEffort=j.Effort,
            native=j.Native!="",desktopQueue=j.DesktopQueue,canSteer=steerTurn!="",steerTurn,stage=j.Status,version,diff=j.Diff,approval=j.Challenge,question=j.Question,
            input=form?.Ticket??"",questions=form?.Fields,fromPc=j.FromPc,pcPrompt=j.FromPc?j.Prompt:""});
    }
    static bool Choose(string rid,string ticket,bool allow){
        lock(gate){
            if(For(rid) is not {Decision:not null} s||!s.Row.Busy||s.Stop.IsCancellationRequested||s.Row.Challenge==""||ticket!=s.Row.Challenge)return false;
            return s.Decision.TrySetResult(allow);
        }
    }
    static async Task<bool> Confirm(PhoneJob row,string question,Func<bool> live,CancellationToken token){
        if(question.Length>3600||!live()||!Trusted(row.Owner))return false;
        Slot? s;TaskCompletionSource<bool> pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate){
            s=For(row.Request);
            if(s==null||!s.Accepts(row)||s.Stop.IsCancellationRequested||s.Decision!=null||s.Form!=null)return false;
            s.Decision=pending;
            Report(s.Row with{Challenge=AgentLedger.NewId(),Question=question,Detail="等待单次审批"});
        }
        try{return await pending.Task.WaitAsync(TimeSpan.FromMinutes(5),token)&&live()&&Trusted(row.Owner);}
        catch(TimeoutException){return false;}
        finally{
            lock(gate){
                s.Decision=null;
                if(s.Row.Busy)Report(s.Row with{Challenge="",Question="",Detail="正在执行"});
            }
        }
    }
    // The desktop can continue a specific linked conversation, never an arbitrary process or path.
    internal static async Task Desk(CancellationToken end){
        if(!OperatingSystem.IsWindows())return;
        while(!end.IsCancellationRequested){
            try{
                using var pipe=new NamedPipeServerStream("TideLink.Tasks.04."+Environment.UserName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(end);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(end);timeout.CancelAfter(5000);
                using var input=new StreamReader(pipe,new UTF8Encoding(false,true),false,4096,true);
                using var output=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
                var line=await input.ReadLineAsync(timeout.Token);
                if(line==null||line.Length>300000)continue;
                using var doc=JsonDocument.Parse(line);
                var e=doc.RootElement;
                var previous=Ledger.Read(e.GetProperty("id").GetString()??"");
                if(previous==null){await output.WriteLineAsync("missing");continue;}
                var owner=previous.Owner;
                string link=Path.Combine(Home,"Link");
                bool Active(){
                    try{
                        if(TidePanel.DeviceVault.Blocked(Home))return false;
                        var auth=File.ReadAllText(Path.Combine(Home,"phone.session")).Split(':');
                        return auth.Length is 2 or 3&&auth[1]==owner&&long.Parse(auth[0])>DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                            &&(auth.Length==2||auth[2]==Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters","BootId",null)?.ToString())
                            &&AgentAccess.Current(link,owner) is {Allowed:true} lease&&lease.Epoch.Ticks==previous.Epoch;
                    }catch{return false;}
                }
                bool Sync(){try{return Active()&&File.ReadAllText(Path.Combine(link,"history-device"))==owner;}catch{return false;}}
                if(!Active()){await output.WriteLineAsync("offline");continue;}
                if(e.TryGetProperty("ticket",out var ticket)){
                    await output.WriteLineAsync(Choose(previous.Request,ticket.GetString()??"",e.GetProperty("allow").GetBoolean())?"ok":"expired");continue;
                }
                var prompt=e.GetProperty("text").GetString()?.Trim()??"";
                if(!ValidPrompt(prompt)||!Sync()){await output.WriteLineAsync("no-sync");continue;}
                var routes=new AgentRoutes(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),previous.Agent,
                    previous.Agent is "codex" or "dsh"||AgentSources.Enabled(owner));
                previous=routes.Project([previous])[0];
                var row=new PhoneJob(owner,previous.Epoch,AgentLedger.NewId(),previous.Thread,previous.Agent,prompt,previous.Origin,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Project:previous.Project,Model:previous.Model,Effort:previous.Effort,FromPc:true,Existing:true);
                var status=Start(row,Sync,Sync,true);
                await output.WriteLineAsync(status==202?"ok":status.ToString());
            }catch(Exception){if(!end.IsCancellationRequested)await Task.Delay(700);}
        }
    }
    internal static bool SupportedModel(string name)=>name==""||Regex.IsMatch(name,@"\A[A-Za-z0-9][A-Za-z0-9._:/@+\[\]-]{0,127}\z")&&!name.Contains("://")&&!name.Contains("..");
    internal static void AutoOpen(string agent){
        string key=agent is "mini" or "qwen"?"ollama":agent;
        try{if(Known(agent)&&Target.All.TryGetValue(key,out var target)&&target.Status()=="未运行")target.Launch();}catch{}
    }
}
