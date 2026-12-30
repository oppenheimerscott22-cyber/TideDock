using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using TidePanel;

internal sealed record PhoneJob(string Owner,long Epoch,string Request,string Thread,string Agent,
    string Prompt,string Origin,long Stamp,string Status="waiting",string Answer="",string Native="",string Detail="",string Project="",string Model="",string Effort="",string Diff="",string Challenge="",string Question="",bool FromPc=false,string FileName="",
    string AppliedModel="",string AppliedEffort="",string FileDigest="",string[]? Steps=null,long DurationMs=0,bool Existing=false,bool DesktopQueue=false,string[]? Supplements=null){
    internal bool Busy=>Status is "waiting" or "starting" or "running";
    internal string SupplementText=>Supplements is {Length:>0}?string.Concat(Supplements.Select(s=>"\n\n补充本轮 · "+s)):"";
}

// One protected record per phone request. No transcript in logs, file names or capsule labels.
internal sealed class AgentLedger(string dir){
    internal static bool Valid(string? s)=>s!=null&&Regex.IsMatch(s,@"\A[A-F0-9]{32}\z");
    internal static string NewId()=>Guid.NewGuid().ToString("N").ToUpperInvariant();
    static readonly JsonSerializerOptions Web=new(JsonSerializerDefaults.Web);
    string PathFor(string id)=>Valid(id)?Path.Combine(dir,id+".bin"):throw new ArgumentException();
    internal bool Cancelled(string id)=>Valid(id)&&File.Exists(Path.Combine(dir,id+".cancel"));
    internal void Write(PhoneJob row){
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        Directory.CreateDirectory(dir);
        if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        var bytes=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(row),null,DataProtectionScope.CurrentUser);
        var file=PathFor(row.Request);
        // A per-request marker is independent of the two legacy "latest"
        // pointers. A subsequent write by another turn cannot hide an unfinished
        // job. No prompt or device data in the marker.
        string active=Path.ChangeExtension(file,".active");
        if(row.Busy&&!File.Exists(active)){
            using var created=new FileStream(active,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        }
        File.WriteAllBytes(file+".tmp",bytes);
        File.Move(file+".tmp",file,true);
        var latest=Path.Combine(dir,"current");
        if(AgentJobs.Known(row.Agent)){var marker=Path.Combine(dir,"lane-"+row.Agent);File.WriteAllText(marker+".tmp",row.Request);File.Move(marker+".tmp",marker,true);}
        File.WriteAllText(latest+".tmp",row.Request);
        File.Move(latest+".tmp",latest,true);
        if(!row.Busy){
            try{File.Delete(active);}catch(IOException){}catch(UnauthorizedAccessException){}
            try{
                File.Delete(Path.Combine(dir,row.Request+".cancel"));
                var files=new DirectoryInfo(dir).EnumerateFiles("*.bin").Where(x=>Valid(Path.GetFileNameWithoutExtension(x.Name))&&!x.Attributes.HasFlag(FileAttributes.ReparsePoint)).OrderByDescending(x=>x.LastWriteTimeUtc);
                int count=0;
                foreach(var f in files)if((++count>2000||f.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-90))&&Read(Path.GetFileNameWithoutExtension(f.Name))?.Busy!=true)f.Delete();
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal PhoneJob? Read(string request){
        if(!OperatingSystem.IsWindows()||!Valid(request))return null;
        try{
            var f=new FileInfo(PathFor(request));
            if(!f.Exists||f.Length>4000000||f.Attributes.HasFlag(FileAttributes.ReparsePoint)||f.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-90))return null;
            var row=JsonSerializer.Deserialize<PhoneJob>(ProtectedData.Unprotect(File.ReadAllBytes(f.FullName),null,DataProtectionScope.CurrentUser));
            return row?.Request==request?row:null;
        }catch(Exception e)when(e is IOException or JsonException or CryptographicException or UnauthorizedAccessException){return null;}
    }
    bool Unseen(string request){
        string file=PathFor(request);
        return !File.Exists(Path.ChangeExtension(file,".active"))&&!File.Exists(file+".tmp")&&
               !File.Exists(Path.ChangeExtension(file,".cancel"));
    }
    // Damage, a partial write or a retained old receipt must not cause a
    // second execution. Orphan markers are never interpreted as job data.
    internal bool TryLookup(string request,out PhoneJob? receipt){
        receipt=null;
        if(!Valid(request))return false;
        try{File.GetAttributes(PathFor(request));}
        catch(FileNotFoundException){return Unseen(request);}
        catch(DirectoryNotFoundException){return true;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
        receipt=Read(request);
        return receipt!=null;
    }
    internal static PhoneJob Interrupted(PhoneJob j){
        var notice=j.DesktopQueue?"原会话正在接续时电脑服务中断，请刷新原会话核对进度。未重复投递。":"电脑服务曾中断，请核对执行结果。没有自动重发。";
        return j with{Status=j.DesktopQueue?"unknown":"interrupted",Challenge="",Question="",Detail=notice,
            Answer=string.IsNullOrWhiteSpace(j.Answer)?notice:notice+"\n\n中断前已收到的部分回复：\n"+j.Answer};
    }
    internal void Recover(){
        try{
            if(!Directory.Exists(dir)||File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))return;
            var ids=new HashSet<string>(StringComparer.Ordinal);
            // Snapshot every pointer before the first recovery write. A bad
            // marker must not abort the recovery of another agent.
            foreach(var f in new DirectoryInfo(dir).EnumerateFiles()){
                try{
                    bool live=f.Extension==".active";
                    if(!live&&f.Name!="current"&&!f.Name.StartsWith("lane-",StringComparison.Ordinal))continue;
                    if(!f.Exists||f.Length>64||f.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                    string id=live?Path.GetFileNameWithoutExtension(f.Name):File.ReadAllText(f.FullName);
                    if(Valid(id))ids.Add(id);
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            }
            foreach(var id in ids){
                try{
                    if(!TryLookup(id,out var j))continue;
                    if(j is {Busy:true})Write(Interrupted(j));
                    else File.Delete(Path.ChangeExtension(PathFor(id),".active"));
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or CryptographicException){}
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or CryptographicException){}
    }
    internal PhoneJob[] All(string owner,string? agent){
        if(!Directory.Exists(dir))return [];
        return Directory.EnumerateFiles(dir,"*.bin").Select(f=>Read(Path.GetFileNameWithoutExtension(f)))
            .OfType<PhoneJob>().Where(j=>j.Owner==owner&&(agent==null||j.Agent==agent)&&j.Status!="declined").OrderBy(j=>j.Stamp).ToArray();
    }
    internal static string Context(IEnumerable<PhoneJob> rows,string prompt,IEnumerable<(string q,string a)>? prior=null){
        var history=(prior??[]).Concat(rows.Where(x=>x.Status=="done").Select(x=>(x.Prompt,x.Answer))).TakeLast(128);
        var blocks=new List<string>();int free=24000;
        foreach(var (q,a) in history.Reverse()){
            int take=Math.Min(free-q.Length-20,a.Length);
            if(take<1)break;
            if(char.IsLowSurrogate(a[a.Length-take]))take--;
            var block="用户："+q+"\n回答："+a[(a.Length-take)..];
            blocks.Add(block);free-=block.Length+2;
            if(take<a.Length)break;
        }
        blocks.Reverse();
        return (blocks.Count==0?"":"同一会话的历史摘录（仅作背景）：\n"+string.Join("\n",blocks)+"\n\n")+"手机用户任务："+prompt;
    }
    internal object Feed(string home,string owner,string agent,string id,CancellationToken token,PhoneJob[]? snapshot=null,string known=""){
        if(agent=="others"){
            var batch=All(owner,null);
            return new[]{"agy","claude","copilot","opencode","qwen","mini","buddycn","buddyglobal","mimo","zcode","pi","openclaw"}
                .Where(a=>a!="agy"||!AgentArchive.Unavailable||AgentAgyApp.Running()).ToDictionary(a=>a,a=>Feed(home,owner,a,"",token,batch));
        }
        if(agent=="agy"&&AgentArchive.Unavailable&&!AgentAgyApp.Running())return new{error="offline"};
        bool native=agent is "codex" or "dsh";
        bool extended=AgentSources.Supports(agent)&&AgentSources.Enabled(owner);
        var routes=new AgentRoutes(home,agent,native||extended);
        var extra=routes.Extra;
        if(agent=="agy"&&AgentArchive.Unavailable&&!extra.Any(AgentAgyAppRecords.IsApp))return new{error="offline"};
        if(AgentSources.BuddyUnavailable(extra))return new{error="offline"};
        bool buddy=AgentClients.Buddy(agent);
        var rows=routes.Project(snapshot?.Where(x=>x.Owner==owner&&x.Agent==agent).ToArray()??All(owner,agent));
        var groups=rows.GroupBy(x=>x.Thread).ToDictionary(x=>x.Key,x=>x.ToArray());
        // The application, not a cached phone receipt, owns the desktop list.
        // A phone-only conversation has no imported origin and remains available.
        if(buddy){
            foreach(var key in groups.Where(g=>!routes.IsDesktop(g.Key)&&g.Value.Any(x=>x.Origin!="")).Select(g=>g.Key).ToArray())
                groups.Remove(key);
        }
        AgentQueueReceipt? witness=null;
        JsonElement ReadNative(string key)=>JsonSerializer.SerializeToElement(ConversationFeed.Read(home,agent=="codex",key,token,routes.Files,witness),Web);
        string NativeRevision(string key)=>routes.Files?.Items.FirstOrDefault(e=>e.Id==key)?.Revision??"";
        if(id.Length==0){
            if(routes.Files?.Unavailable==true)return new{error="offline"};
            var list=extra.Select(e=>new ConversationFeed.Item(e.Key,e.Title,e.BuddyDesktop?e.BuddyActivity:e.Stamp,e.BuddyPin>0,e.Stamp.ToString(),true){
                Section=e.BuddyDesktop?(agent=="buddycn"?"WorkBuddy 国内版 · 电脑":"WorkBuddy 国际版 · 电脑"):
                    AgentAgyAppRecords.IsApp(e)?"反重力 · 桌面 App":e.Agent=="agy"?"反重力 · CLI":null
            }).ToList();bool missing=false;
            if(native){
                list.AddRange(routes.Files!.Items);
                missing=agent=="dsh"&&list.Count!=0&&!ConversationFeed.HasDshCodec();
            }
            foreach(var (key,group) in groups){
                // A cached receipt must not resurrect a hidden/archived desktop thread.
                if(agent=="codex"&&routes.Files!.Suppressed.Contains(key))continue;
                var last=group[^1];var original=group[0];
                var mapped=group.LastOrDefault(x=>x.Native!="")?.Native;
                string match=routes.Key(mapped??"");
                if(match==""||routes.IsDesktop(key))match=key;
                int pos=list.FindIndex(i=>i.Id==match);
                if(pos<0)pos=list.FindIndex(i=>i.Id==key);
                var item=pos<0?null:list[pos];
                string title=item==null||AgentClients.Buddy(agent)&&item.Id!=key?TideHistory.Title(original.Prompt):item.Title;
                if(title=="")title="手机任务";
                // A phone reply must not remove an imported thread from the original-session picker.
                // A phone-only thread can also have a native session, but not the same source key.
                var revisionTag="v2"+last.Request+last.Status+(item?.Revision??"");
                bool linked=routes.IsDesktop(key)||original.Origin!="";
                // A local retry/failed submission can update the receipt but not
                // the desktop sidebar's recency, manual section position or name.
                var next=item!=null&&(agent=="codex"||buddy&&item.Id==key&&item.Section!=null||agent=="agy"&&item.Id==key)?
                    item with{Id=key,Revision=revisionTag,External=linked}:
                    new ConversationFeed.Item(key,title[..Math.Min(100,title.Length)],Math.Max(item?.Stamp??0,last.Stamp),item?.Pinned??false,revisionTag,linked);
                if(pos<0)list.Add(next);else list[pos]=next;
            }
            if(buddy){
                // Keep the client's own order for pinned tasks, even after a failed reply.
                var order=extra.Where(x=>x.BuddyDesktop).Select((e,i)=>(e.Key,i)).ToDictionary(x=>x.Key,x=>x.i);
                return new{items=list.OrderBy(i=>order.GetValueOrDefault(i.Id,int.MaxValue)).ThenByDescending(i=>i.Stamp),missingCodec=false};
            }
            return new{items=agent=="codex"?ConversationFeed.Sidebar(list):list.OrderByDescending(i=>i.Pinned).ThenByDescending(i=>i.Stamp),missingCodec=missing};
        }
        var recovered=routes.Recovered.GetValueOrDefault(id,"");
        if(!groups.TryGetValue(id,out var history)){
            if(recovered!=""){
                var foundSource=extra.FirstOrDefault(e=>e.Key==id);
                var sourceVersion=foundSource?.Stamp.ToString()??NativeRevision(id);
                var combined=ConversationFeed.Hash("recovered:"+recovered+":"+sourceVersion);
                if(sourceVersion!=""&&sourceVersion!="0"&&known==combined)return new{unchanged=true};
                var body=foundSource!=null?JsonSerializer.SerializeToElement(AgentSources.Read(foundSource,token),Web):
                         native?ReadNative(id):default;
                if(body.ValueKind==JsonValueKind.Object&&body.TryGetProperty("turns",out var saved))
                    return new{turns=saved,truncated=body.GetProperty("truncated"),revision=combined,external=true,recovered,
                        sessionSurface=foundSource!=null&&AgentAgyAppRecords.IsApp(foundSource)?"app":""};
                if(body.ValueKind==JsonValueKind.Object&&body.TryGetProperty("error",out _))return body;
                return new{error="missing",recovered};
            }
            if(extra.FirstOrDefault(e=>e.Key==id) is {} found){
                if(found.Stamp!=0&&known==found.Stamp.ToString())return new{unchanged=true};
                return AgentSources.Read(found,token);
            }
            if(native&&known!=""&&known==NativeRevision(id))return new{unchanged=true};
            return native?ReadNative(id):new{error="missing"};
        }
        string srcId=history[0].Origin;
        if(routes.IsDesktop(id))srcId=id;
        else if(native&&history.LastOrDefault(x=>x.Native!="") is {} bound&&routes.Key(bound.Native) is {Length:>0} key)srcId=key;
        var all=new List<object[]>();bool truncated=false;
        var external=AgentRoutes.Original(extra,srcId,history.LastOrDefault(x=>x.Native!="")?.Native??"");
        if(buddy&&srcId!=""&&external==null)return new{error="missing"};
        if(buddy&&external is {BuddyDesktop:true} task&&history.Any(x=>x.Status=="unknown")){
            history=history.Select(x=>AgentBuddyDesktop.Reconcile(home,task,x)).ToArray();
        }
        if(agent=="agy"&&external==null&&srcId!="")return new{error="offline"};
        PhoneJob ForWitness(PhoneJob row)=>row.DesktopQueue&&row.Status=="unknown"&&row.Thread!=srcId&&
            routes.Key(row.Native)==srcId&&AgentRoutes.BoundCodex(row,row.Native,history)
            ?row with{Thread=srcId}:row;
        witness=AgentQueueReceipt.For(agent,srcId,history.Select(ForWitness).ToArray());
        var revision=ConversationFeed.Hash(string.Join(":",witness==null?"source-time-v4":"queue-reconcile-v2",srcId,recovered,history[^1].Request,history[^1].Status,history[^1].Stamp,
            history[^1].DurationMs,external?.Stamp,native&&srcId!=""?NativeRevision(srcId):""));
        if(known==revision&&!history[^1].Busy&&external?.Stamp!=0)return new{unchanged=true};
        if(native&&srcId!=""||external!=null){
            var src=external==null?ReadNative(srcId):JsonSerializer.SerializeToElement(AgentSources.Read(external,token),Web);
            if(src.TryGetProperty("error",out _)&&(external!=null||routes.IsDesktop(srcId)&&NativeRevision(srcId)!=""))return src;
            if(src.TryGetProperty("turns",out var turns)){
                if(agent=="agy"&&turns.GetArrayLength()==0&&srcId!="")return new{error="offline"};
                foreach(var t in turns.EnumerateArray())all.Add([t[0].GetString()??"",t[1].GetString()??"",t[2].GetBoolean()]);
                truncated=src.GetProperty("truncated").GetBoolean();
            }
        }
        int chars=0;
        var nativeCount=all.Count;
        var matched=new HashSet<int>();
        var folded=new HashSet<int>();
        // The Codex transcript records each accepted steering input as a
        // separate user item. Fold only an adjacent, fully verified sequence;
        // equal text in another completed turn is never a duplicate by itself.
        bool Fold(int start,PhoneJob job){
            if(agent!="codex"||job.Supplements is not {Length:>0} extra||
                start+extra.Length>=nativeCount||all[start][2] is true)return false;
            for(int k=1;k<=extra.Length;k++){
                var t=all[start+k];bool last=k==extra.Length;
                if(matched.Contains(start+k)||(string)t[0]!=extra[k-1]||(bool)t[2]!=last||
                    (string)t[1]!=(last?job.Answer:""))return false;
            }
            for(int k=1;k<=extra.Length;k++){matched.Add(start+k);folded.Add(start+k);}
            return true;
        }
        for(int h=0;h<history.Length;h++){
            var j=history[h];
            if(witness?.Resolve(ForWitness(j),all.Take(nativeCount)) is string received)
                j=j with{Status="done",Answer=received,Detail="已从电脑原会话核对回复"};
            // Hide only a superseded, explicitly *unsent* attempt from the old
            // client. Keep all receipts on disk and preserve real repeated turns.
            if(agent=="codex"&&j.Status=="failed"&&j.Native==""&&j.Origin==id&&j.Answer.Contains("续接原会话")&&
               j.Answer.Contains("-32600")&&j.Answer.Contains("消息未发送")&&h+1<history.Length&&
               history[h+1] is {Status:"done",Native.Length:>0} next&&next.Origin==id&&j.Prompt==next.Prompt&&
               routes.Key(next.Native)==id&&all.Take(nativeCount).Any(x=>(bool)x[2]&&(string)x[0]==next.Prompt&&(string)x[1]==next.Answer))continue;
            string answer=(j.Busy&&j.Answer==""?"电脑正在处理…":j.Answer)+(j.Diff==""?"":"\n\n```diff\n"+j.Diff+"\n```");
            object[] turn=[j.Prompt,answer,j.Status=="done","",j.Status,j.Steps??[],j.DurationMs,j.Request,j.AppliedModel,j.AppliedEffort,j.Stamp,j.Diff.Length,j.SupplementText];
            int match=-1;
            if((native||external!=null)&&j.Native!=""){
                // Match occurrences, not just prompt strings: repeated prompts are legitimate turns.
                for(int i=0;i<nativeCount;i++){
                    if(matched.Contains(i))continue;
                    string text=(string)all[i][0];
                    if(text!=j.Prompt&&text!="手机用户任务："+j.Prompt)continue;
                    if(Fold(i,j)){match=i;break;}
                    if((bool)all[i][2]&&(string)all[i][1]==j.Answer){match=i;break;}
                    if(!(bool)all[i][2])match=i;
                }
            }
            if(match>=0){all[match]=turn;matched.Add(match);}else all.Add(turn);
        }
        if(folded.Count>0)all=all.Where((_,i)=>!folded.Contains(i)).ToList();
        int start=all.Count;
        while(start>0&&chars<640000){var t=all[--start];chars+=((string)t[0]).Length+((string)t[1]).Length+(t.Length>12?((string)t[12]).Length:0);}
        return new{turns=all.Skip(start),truncated=truncated||start!=0,revision,external=routes.IsDesktop(id)||history[0].Origin!="",recovered,
            sessionSurface=external!=null&&AgentAgyAppRecords.IsApp(external)?"app":""};
    }
}
