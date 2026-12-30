using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using ModelOption=AgentJobs.ModelOption;

// Desktop task menus are not the portable CLI's model list. Join the
// running edition's product metadata to its actual enabled menu items.
// Only model names known to the adapter cross the helper's stdout.
internal static class AgentBuddyDesktop {
    internal sealed record Host(string Agent,int Pid,string Exe,long Started,string Catalog,long Changed);
    sealed record Listing(Host App,long At,ModelOption[] Rows);
    static readonly ConcurrentDictionary<string,Listing> listings=new();
    static readonly SemaphoreSlim useWindow=new(1,1);
    internal static Host? Running(string home,string agent){
        if(!AgentClients.Buddy(agent))return null;
        try{
            var root=AgentSources.PinnedRoot(home,agent,agent=="buddycn"?".workbuddy":".workbuddy-ai");
            if(root==null)return null;
            var cache=new DirectoryInfo(Path.Combine(root.FullName,"cache"));
            if(!cache.Exists||cache.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            Host? target=null;
            string name=agent=="buddycn"?"WorkBuddy-app":"WorkBuddyAI-app";
            using var local=Process.GetCurrentProcess();
            foreach(var p in Process.GetProcessesByName(name))using(p){
                if(p.SessionId!=local.SessionId||p.MainWindowHandle==0||p.HasExited)continue;
                var exe=p.MainModule?.FileName??"";
                if(!Path.GetFileName(exe).Equals(name+".exe",StringComparison.OrdinalIgnoreCase)||
                    Directory.GetParent(exe)?.Parent?.Name!="versions")continue;
                // Electron main writes the bundled CLI stub; its live renderer
                // writes the account-specific desktop catalogue shortly after.
                var writers=new Dictionary<int,DateTime>();
                foreach(var renderer in Process.GetProcessesByName(name))using(renderer){
                    try{
                        if(renderer.SessionId==local.SessionId&&string.Equals(renderer.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))
                            writers[renderer.Id]=renderer.StartTime.ToUniversalTime();
                    }catch(InvalidOperationException){}
                }
                var f=cache.EnumerateFiles("acc-product-config-v3-*-*.json")
                    .Where(f=>!f.Attributes.HasFlag(FileAttributes.ReparsePoint)&&f.Length is >0 and <16000000&&
                        int.TryParse(f.Name.Split('-')[4],out var writer)&&writers.TryGetValue(writer,out var start)&&f.LastWriteTimeUtc>=start)
                    .OrderByDescending(f=>f.LastWriteTimeUtc).FirstOrDefault();
                if(f==null||target!=null)return null;
                target=new(agent,p.Id,exe,p.StartTime.Ticks,f.FullName,f.LastWriteTimeUtc.Ticks);
            }
            return target;
        }catch{return null;}
    }
    static IEnumerable<JsonElement> Rows(JsonElement row,string key){
        if(row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var a)&&a.ValueKind==JsonValueKind.Array)
            foreach(var v in a.EnumerateArray())yield return v;
    }
    static string S(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var s)&&s.ValueKind==JsonValueKind.String?s.GetString()??"":"";
    internal static ModelOption[] Options(JsonElement root,string agent,ModelOption[] custom,string current){
        if(!AgentClients.Buddy(agent))return [];
        var cli=Rows(root,"agents").FirstOrDefault(x=>S(x,"name")=="cli");
        var ids=Rows(cli,"models").Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()).ToHashSet();
        List<ModelOption> all=[];
        foreach(var r in Rows(root,"models")){
            string id=S(r,"id"),name=S(r,"name");
            if(!ids.Contains(id)||id==""||!AgentJobs.SupportedModel(id))continue;
            r.TryGetProperty("reasoning",out var reasoning);
            var levels=Rows(reasoning,"supportedEfforts").Where(x=>x.ValueKind==JsonValueKind.String)
                .Select(x=>x.GetString()!).Intersect(AgentJobs.Levels(agent)).ToArray();
            var def=S(reasoning,"defaultEffort");
            all.Add(new(id,levels,false,name,levels.Contains(def)?def:"",AgentJobs.DesktopEffortLabels(agent,levels)));
        }
        foreach(var x in custom.Where(x=>x.Id.StartsWith("custom-local:",StringComparison.Ordinal)&&AgentJobs.SupportedModel(x.Id))){
            var local=x.Id["custom-local:".Length..];
            var caption=x.Name.Equals(local,StringComparison.OrdinalIgnoreCase)?x.Name:x.Name+":"+local;
            all.Add(x with{Default=false,Name=caption});
        }
        // Product config includes regional/paid aliases with exactly the
        // same caption. Only resolve a verified current ID or plain alias.
        List<ModelOption> resolved=[];
        foreach(var group in all.Where(m=>m.Name.Length is >0 and <=120&&!m.Name.Any(char.IsControl)&&!m.Name.Contains("://"))
          .GroupBy(m=>m.Name,StringComparer.OrdinalIgnoreCase)){
            var candidates=group.DistinctBy(x=>x.Id).ToArray();
            var row=candidates.FirstOrDefault(m=>m.Id==current);
            if(row==null&&candidates.Length==1)row=candidates[0];
            row??=candidates.FirstOrDefault(m=>candidates.All(k=>k.Id==m.Id||k.Id==m.Id+"-paid"||k.Id==m.Id+"-sg"));
            if(row!=null)resolved.Add(row);
        }
        return resolved.DistinctBy(m=>m.Id).Take(300).ToArray();
    }
    internal static ModelOption[] Enabled(ModelOption[] rows,string[] names){
        var map=rows.ToDictionary(x=>x.Name,StringComparer.OrdinalIgnoreCase);
        return names.GroupBy(x=>x,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1&&map.ContainsKey(g.Key))
            .Select(g=>map[g.Key]).ToArray();
    }
    sealed class Session:IDisposable {
        readonly Process proc;
        internal Session(object req){
            var exe=Path.Combine(AppContext.BaseDirectory,"TideBuddyPanel.exe");
            if(!File.Exists(exe)||File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
            var utf=new UTF8Encoding(false,true);
            proc=Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,
              RedirectStandardInput=true,RedirectStandardOutput=true,StandardInputEncoding=utf,StandardOutputEncoding=utf})!;
            proc.StandardInput.AutoFlush=true;
            proc.StandardInput.WriteLine(JsonSerializer.Serialize(req));
        }
        internal void Signal(string text)=>proc.StandardInput.WriteLine(text);
        internal async Task<(string state,string[] choices)> Receive(CancellationToken stop){
            using var wait=CancellationTokenSource.CreateLinkedTokenSource(stop);
            wait.CancelAfter(26000);
            var line=await proc.StandardOutput.ReadLineAsync(wait.Token);
            if(line==null||line.Length>150000)throw new IOException();
            using var msg=JsonDocument.Parse(line);
            return (S(msg.RootElement,"state"),Rows(msg.RootElement,"choices").Select(x=>x.GetString()??"").ToArray());
        }
        public void Dispose(){
            try{proc.StandardInput.Close();if(!proc.WaitForExit(750))proc.Kill();}catch{}
            proc.Dispose();
        }
    }
    internal static async Task<ModelOption[]> Catalog(string home,AgentSources.Entry e,Func<bool> allowed,CancellationToken ct,bool refresh=false){
        if(!e.BuddyDesktop||!allowed()||Running(home,e.Agent) is not {} h)return [];
        bool Cached(out ModelOption[] data){
            data=[];
            if(!listings.TryGetValue(e.Agent,out var hit)||hit.App!=h||!hit.Rows.Any(m=>m.Id==e.Model)||
                Environment.TickCount64-hit.At>(refresh?2200:180000))return false;
            data=hit.Rows;return true;
        }
        if(Cached(out var last))return last;
        var custom=await AgentJobs.Models(e.Agent,ct,refresh);
        await useWindow.WaitAsync(ct);
        try{
            if(!allowed()||Running(home,e.Agent)!=h)return [];
            if(Cached(out last))return last;
            listings.TryRemove(e.Agent,out _);
            using var config=JsonDocument.Parse(await File.ReadAllBytesAsync(h.Catalog,ct));
            var known=Options(config.RootElement,e.Agent,custom,e.Model);
            if(known.Length==0)return [];
            using var reader=new Session(new{agent=h.Agent,pid=h.Pid,exe=h.Exe,mode="menu",names=known.Select(m=>m.Name)});
            var data=await reader.Receive(ct);
            if(data.state!="menu"||!allowed()||Running(home,e.Agent)!=h)return [];
            var rows=Enabled(known,data.choices);
            if(rows.Length>0)listings[e.Agent]=new(h,Environment.TickCount64,rows);
            return rows;
        }catch(Exception)when(!ct.IsCancellationRequested){return [];}
        finally{useWindow.Release();}
    }
    internal static (string user,string answer,bool error) Tail(AgentSources.Entry e,long offset=-1,long recoveredUntil=0){
        if(!e.BuddyDesktop)return default;
        var f=new FileInfo(e.Path);
        if(!f.Exists||f.Attributes.HasFlag(FileAttributes.ReparsePoint)||f.Directory==null||!AgentArchive.Local(f.Directory.FullName))return default;
        using var file=f.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(offset>=0&&(file.Length<=offset||file.Length-offset>8_000_000))return default;
        file.Position=offset<0?Math.Max(0,file.Length-2_000_000):offset;
        using var reader=new StreamReader(file);
        string user="",answer="";bool error=false;
        while(reader.ReadLine() is {} line){
            if(!line.Contains("\"message\"")||line.Length>800000)continue;
            try{
                using var doc=JsonDocument.Parse(line);
                var r=doc.RootElement;
                if(S(r,"type")!="message"||!AgentBuddy.StoredFrame(r,e.Id))continue;
                var turn=AgentSources.BuddyText(r);
                if(turn.role=="user"&&turn.text!=""){
                    if(offset>=0&&user!=""){
                        if(recoveredUntil>0&&r.TryGetProperty("timestamp",out var ts)&&ts.TryGetInt64(out var stamp)&&stamp>recoveredUntil)break;
                        return default;
                    }
                    user=turn.text.Trim();answer="";error=false;
                }
                if(S(r,"role")=="assistant"&&r.TryGetProperty("providerData",out var data)&&
                    data.ValueKind==JsonValueKind.Object&&data.TryGetProperty("error",out var err)&&err.ValueKind is not (JsonValueKind.Null or JsonValueKind.False))error=true;
                if(turn.role=="assistant"&&turn.text!=""){answer=turn.text;error=false;}
            }catch(JsonException){}
        }
        return(user,answer,error);
    }
    internal const string Submitted="已提交电脑原任务，正在等待原会话写入回复";
    // Read-only proof for a submission acknowledged by the UI but missing a
    // receipt during a database flush or disconnect. Never initiate input.
    internal static PhoneJob Reconcile(string home,AgentSources.Entry e,PhoneJob j){
        if(j.Status!="unknown"||!e.BuddyDesktop||e.Agent!=j.Agent||e.Key!=j.Origin||e.Key!=j.Thread||
           j.Native!=""&&j.Native!=e.Id||j.Project!=""||!j.Existing||j.FileName!=""||j.Steps?.Contains(Submitted)!=true||
           j.DurationMs is <=0 or >1890000||j.Stamp<=j.DurationMs)return j;
        try{
            if(!AgentBuddyIndex.Completed(e))return j;
            var file=new FileInfo(e.Path);
            if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return j;
            using var fs=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var data=new byte[(int)Math.Min(fs.Length,8_000_000)];
            var start=fs.Length-data.Length; fs.Position=start;fs.ReadExactly(data);
            int pos=0,found=-1;
            while(pos<data.Length){
                int end=Array.IndexOf(data,(byte)'\n',pos);
                if(end<0)end=data.Length;
                int line=pos;pos=end+1;
                if(start!=0&&line==0||end-line>800000||end==line)continue;
                using var d=JsonDocument.Parse(data.AsMemory(line,end-line));
                var r=d.RootElement;
                if(S(r,"type")!="message"||S(r,"role")!="user"||!AgentBuddy.StoredFrame(r,e.Id))continue;
                if(!r.TryGetProperty("timestamp",out var ts)||!ts.TryGetInt64(out var t))return j;
                if(t<j.Stamp-j.DurationMs||t>j.Stamp)continue;
                if(found>=0||AgentSources.BuddyText(r).text.Trim()!=j.Prompt)return j;
                found=line;
            }
            if(found<=0||start>0&&found<256)return j;
            var mark=new AgentBuddy.Boundary(e.Agent,e.Id,e.Path,start+found,
                System.Security.Cryptography.SHA256.HashData(data.AsSpan(Math.Max(0,found-256),Math.Min(256,found))),e.Folder);
            var latest=Tail(e,mark.Offset,j.Stamp);
            if(latest.user!=j.Prompt||latest.error||string.IsNullOrWhiteSpace(latest.answer))return j;
            var proof=AgentBuddy.Committed(e,j.Prompt,latest.answer,j.Stamp-j.DurationMs,mark,home,j.Stamp);
            if(!proof.Stored||proof.Model==""||j.Model!=""&&proof.Model!=j.Model)return j;
            string effort=proof.Effort==""?e.Effort:proof.Effort;
            if(j.Effort!=""&&j.Effort!=effort)return j;
            return j with{Status="done",Answer=latest.answer,Detail="已从电脑原任务补核回执",Native=e.Id,
                AppliedModel=proof.Model,AppliedEffort=effort};
        }catch{return j;}
    }
    internal sealed record Result(string Status,string Answer,string Model="",string Effort="",string Detail="");
    static Result Failure(string state)=>new("failed",state switch{
        "editor" or "send" or "picker"=>"未能唯一识别 WorkBuddy 的输入框、模型或发送按钮。请收起弹窗并检查原任务，未发送。",
        "draft"=>"电脑原任务有草稿或仍在执行。请处理后重试，未发送。",
        "thread" or "anchor" or "layout"=>"未核对到同一个任务。请在对应版本的 WorkBuddy 中打开这条原任务再试，未发送。",
        "not-ready" or "inactive-send" or "no-input"=>"WorkBuddy 编辑器未确认文字，未点击发送。请检查电脑草稿。",
        "stale" or "choice" or "locked"=>"原任务的模型已变化或不可用，请刷新列表后重选。未发送。",
        "level-menu" or "levels" or "level" or "hidden"=>"未能核对该模型的思考强度，未发送。",
        "foreground" or "inactive" or "covered" or "focus" or "focus-editor" or "focus-origin" or "focus-blocked" or "focus-changed" or "focus-loss" or "focus-unavailable"=>"电脑窗口被切换或遮挡，已停止操作，未发送。",
        _=>"请先在电脑打开对应版本的 WorkBuddy 原任务并确认模型，未发送、未另建会话。"});
    internal static async Task<Result> Continue(string home,AgentSources.Entry e,PhoneJob j,Func<bool> allowed,
        Action<string> phase,CancellationToken ct){
        var incomplete=new Result("unknown","尚未确认本轮是否写入，请在电脑原任务中核对。未自动重发。");
        bool committed=false;
        try{
            if(!allowed()||!e.BuddyDesktop||e.Agent!=j.Agent||e.Key!=j.Origin||e.Key!=j.Thread||!j.Existing||
               j.Project!=""||j.FileName!=""||!AgentBuddyIndex.Completed(e))return Failure("thread");
            phase("正在核对电脑原任务的模型和思考强度");
            var rows=await Catalog(home,e,allowed,ct);
            var original=rows.SingleOrDefault(x=>x.Id==e.Model);
            var selected=rows.SingleOrDefault(x=>x.Id==(j.Model==""?e.Model:j.Model));
            if(original==null||selected==null||j.Effort!=""&&!selected.Efforts.Contains(j.Effort))return Failure("stale");
            string effort=j.Effort!=""?j.Effort:selected.Id==original.Id?e.Effort:"";
            string Level(ModelOption m,string k)=>m.EffortLabels?.GetValueOrDefault(k)??"";
            if(effort!=""&&Level(selected,effort)=="")return Failure("level");
            await useWindow.WaitAsync(ct);
            AgentBuddy.Boundary before;
            try{
                if(!listings.TryGetValue(e.Agent,out var live)||Running(home,e.Agent)!=live.App||!allowed())return Failure("inactive");
                var h=live.App;
                var all=AgentSources.Index(home,e.Agent);
                if(e.Title==""||all.Count(x=>x.BuddyDesktop&&x.Title==e.Title)!=1)return Failure("thread");
                before=AgentBuddy.Capture(home,e.Agent,e.Id,e.Folder,true);
                var prev=Tail(e).user;
                if(!before.Valid||string.IsNullOrWhiteSpace(prev)||prev.Length>24000)return Failure("anchor");
                bool Stable(bool applied){
                    if(!allowed()||Running(home,e.Agent)!=h||AgentSources.BuddyEntry(home,e.Agent,e.Id) is not {BuddyDesktop:true} now||
                        !AgentBuddy.Same(now.Path,e.Path)||!AgentBuddy.Same(now.Folder,e.Folder)||now.Title!=e.Title||
                        !AgentBuddyIndex.Completed(now))return false;
                    if(!applied&&(now.Model!=e.Model||now.Effort!=e.Effort))return false;
                    if(applied&&(now.Model!=selected.Id||effort!=""&&now.Effort!=effort))return false;
                    var check=AgentBuddy.Capture(home,e.Agent,e.Id,e.Folder,true);
                    return check.Valid&&check.Offset==before.Offset&&check.Fingerprint.AsSpan().SequenceEqual(before.Fingerprint);
                }
                if(!Stable(false))return Failure("stale");
                using var panel=new Session(new{agent=e.Agent,pid=h.Pid,exe=h.Exe,mode="prepare",title=e.Title,previous=prev,
                    text=j.Prompt,currentModel=original.Name,model=selected.Name,currentEffort=Level(original,e.Effort),
                    effort=Level(selected,effort),navigate=true});
                var stage=await panel.Receive(ct);
                if(stage.state!="selected")return Failure(stage.state);
                if(!Stable(true))return Failure("stale");
                panel.Signal("compose");
                stage=await panel.Receive(ct);
                if(stage.state!="ready")return Failure(stage.state);
                if(!Stable(true))return Failure("stale");
                committed=true;
                panel.Signal("commit");
                stage=await panel.Receive(ct);
                if(stage.state!="sent")return incomplete;
            }finally{useWindow.Release();}
            phase(Submitted);
            long start=Environment.TickCount64;
            long size=before.Offset;
            long unavailableSince=0;
            while(allowed()&&Environment.TickCount64-start<1800000){
                await Task.Delay(Environment.TickCount64-start<30000?450:1400,ct);
                try{
                var f=new FileInfo(before.File);
                if(!f.Exists||f.Length<=before.Offset)continue;
                if(f.Length==size&&!AgentBuddyIndex.Completed(e))continue;
                size=f.Length;
                var t=Tail(e,before.Offset);
                if(t.user!=j.Prompt.Trim()||!t.error&&string.IsNullOrEmpty(t.answer))continue;
                var actual=AgentSources.BuddyEntry(home,e.Agent,e.Id);
                if(!allowed())return incomplete;
                // The JSONL writer can flush the final message a few ms before
                // sqlite publishes (or unlocks) the session row. Retry reads only.
                if(actual==null||!actual.BuddyDesktop)throw new IOException();
                if(!AgentBuddy.Same(e.Path,actual.Path)||!AgentBuddy.Same(e.Folder,actual.Folder))return incomplete;
                unavailableSince=0;
                var proof=AgentBuddy.Committed(actual,j.Prompt,t.error?"?":t.answer,j.Stamp,before,home);
                if(proof.Error!=null)return new("failed",proof.Error);
                if(!proof.Stored||!AgentBuddyIndex.Completed(actual))continue;
                string model=proof.Model!=""?proof.Model:actual.Model,level=proof.Effort!=""?proof.Effort:actual.Effort;
                if(!allowed())return incomplete;
                bool match=model==selected.Id&&(effort==""||level==effort);
                return new(match?"done":"partial",t.answer,model,level,match?"已核对电脑原任务":"原任务已回复，实际模型或档位不同，未重发。");
                }catch(Exception problem)when(problem is IOException or InvalidOperationException or UnauthorizedAccessException){
                    if(unavailableSince==0)unavailableSince=Environment.TickCount64;
                    if(Environment.TickCount64-unavailableSince>18000)return incomplete;
                    size=before.Offset;
                }
            }
            return incomplete;
        }catch{return committed?incomplete:Failure("window");}
    }
}
