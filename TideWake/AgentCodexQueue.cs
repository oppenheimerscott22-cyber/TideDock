using System.Diagnostics;
using System.Text.Json;
using TidePanel;

// Only the desktop instance that already owns the writer can run this turn.
// No second writer, local history edit, fork, injection or replay of turn/start.
internal sealed partial class AgentCodex {
    internal sealed class DesktopAccess(
        Func<string,string,CancellationToken,Task<bool>> authorize,
        Func<bool> live, Action checkpoint, Action<string> progress){
        internal readonly Func<string,string,CancellationToken,Task<bool>> Authorize=authorize;
        internal readonly Func<bool> Live=live;
        internal readonly Action Checkpoint=checkpoint;
        internal readonly Action<string> Progress=progress;
        internal volatile bool Submitted,Accepted,Started,Removed;
        internal string PendingText=>Removed?"已从 Codex 原会话撤回这条排队消息。":
            Started?"消息已由电脑接收。已停止跟踪，请在原会话查看执行结果。":
            Accepted?"消息已交给 Codex 原会话。暂未确认完成，请刷新查看，不要重发。":
            "未能确认 Codex 是否收到这条消息。请先刷新原会话，不要重发。";
    }

    sealed class Occupied:Exception {}
    string resuming="";
    string desktopThread="";
    Dictionary<string,string>? desktopReroutes;
    void RecordDesktopReroute(JsonElement data){
        if(S(data,"threadId")!=desktopThread||EventTurn(data) is not {Length:>0 and <=128} id||
           Destination(data) is not {Length:>0} model)return;
        desktopReroutes??=new(StringComparer.Ordinal);
        if(desktopReroutes.Count>=8&&!desktopReroutes.ContainsKey(id))desktopReroutes.Remove(desktopReroutes.Keys.First());
        desktopReroutes[id]=model;
    }
    internal static bool WriterConflict(JsonElement error,string native){
        if(!Guid.TryParseExact(native,"D",out _)||Member(error,"code") is not {ValueKind:JsonValueKind.Number} n||
           !n.TryGetInt32(out var code)||code!=-32600)return false;
        var value=S(error,"message").Trim().TrimEnd('.');
        return value.Equals("thread "+native+" already has an active writer",StringComparison.OrdinalIgnoreCase);
    }
    internal static string UserMessageId(string request)=>Guid.ParseExact(request,"N").ToString("D");
    static IEnumerable<JsonElement> Values(JsonElement parent,string name)=>
        Member(parent,name) is {ValueKind:JsonValueKind.Array} a?a.EnumerateArray():Enumerable.Empty<JsonElement>();
    static bool SameSubmission(JsonElement item,string cid,string text,string image){
        if(S(item,"clientUserMessageId")!=cid||S(item,"id")=="")return false;
        var input=Values(item,"input").ToList();
        return input.Count==(image==""?1:2)&&S(input[0],"type")=="text"&&S(input[0],"text")==text&&
            (image==""||S(input[1],"type")=="image"&&S(input[1],"url")==image);
    }
    static JsonElement OwnTurn(JsonElement page,string cid,string text){
        JsonElement found=default;
        foreach(var turn in Values(page,"data")){
            foreach(var item in Values(turn,"items")){
                if(S(item,"type")!="userMessage"||S(item,"clientId")!=cid)continue;
                // The id is consumed even if the transcript has been edited or
                // abbreviated. Never treat a conflicting id as an unused id.
                if(found.ValueKind!=JsonValueKind.Undefined||S(turn,"id")==""||
                   !MatchesPrompt(Member(item,"content"),text))throw new InvalidDataException();
                found=turn;
            }
        }
        return found;
    }
    internal static bool MatchesPrompt(JsonElement content,string text){
        if(content.ValueKind!=JsonValueKind.Array)return false;
        bool matched=false;
        foreach(var part in content.EnumerateArray()){
            if(S(part,"type")!="text")continue;
            if(matched||S(part,"text")!=text)return false;
            matched=true;
        }
        return matched;
    }
    // Use the existing verified turn summary. IDs are for local deduplication
    // only: no command arguments, paths, reasoning or tool output in labels.
    internal sealed class DesktopProgress {
        (string Kind,string Id,int Position) previous;
        int sequence;
        internal string Step(JsonElement item,int count){
            string kind=S(item,"type"),id=S(item,"id");
            if(kind is "" or "userMessage")return "原会话已接收本轮 · 等待进度";
            var identity=(kind,id,id==""?count:0);
            if(identity!=previous){previous=identity;sequence++;}
            string label=kind switch{
                "commandExecution"=>"执行命令","fileChange"=>"编辑文件",
                "mcpToolCall" or "dynamicToolCall"=>"调用工具","collabAgentToolCall"=>"协作任务",
                "webSearch"=>"检索网页","imageGeneration"=>"生成图片","plan"=>"更新计划",
                "contextCompaction"=>"整理上下文","agentMessage" when S(item,"phase")=="commentary"=>"更新进度",
                "agentMessage"=>"正在回复",_=>"正在处理"
            };
            string state=S(item,"status") switch{
                "completed"=>" · 已完成","failed"=>" · 失败","declined"=>" · 已拒绝",
                "interrupted" or "cancelled"=>" · 已中断","inProgress"=>" · 进行中",_=>""
            };
            return $"原会话 · 步骤 {sequence} · {label}{state}";
        }
    }
    // Turn summaries are small, contain the stable client message id, and do
    // not download pictures or request the whole history on each poll.
    async Task<JsonElement> RecentTurns(string id,CancellationToken token){
        var page=await Call("thread/turns/list",new{threadId=id,limit=4,sortDirection="desc",itemsView="summary",deferImages=true},token);
        if(Member(page,"data").ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
        return page;
    }
    async Task<JsonElement> PendingInputs(string id,CancellationToken token){
        var q=await Call("thread/queue/list",new{threadId=id,limit=100},token);
        if(Member(q,"data").ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
        return q;
    }
    async Task<JsonElement> VerifyTarget(string id,string cwd,PhoneJob j,CancellationToken token){
        var meta=Member(await Call("thread/read",new{threadId=id,includeTurns=false},token),"thread");
        if(S(meta,"id")!=id||!AgentBuddy.Same(cwd,S(meta,"cwd"))||
           Member(meta,"ephemeral").ValueKind==JsonValueKind.True||Member(meta,"canAcceptDirectInput").ValueKind==JsonValueKind.False)
            throw new AgentAcp.Problem("电脑未确认原会话和目录，消息未发送。");
        // The existing writer owns inference settings; never override it with a cached phone selection.
        return meta;
    }
    async Task<AgentAcp.Reply> DesktopTurn(string cwd,string id,PhoneJob j,string image,DesktopAccess gate,CancellationToken token){
        if(j.Agent!="codex"||!AgentLedger.Valid(j.Request)||!AgentLedger.Valid(j.Thread)||
           j.Origin!=""&&j.Origin!=j.Thread||ConversationFeed.Hash(id)!=j.Thread||
           j.Project!=""||!gate.Live()||!AgentFiles.Valid("codex",image))
            throw new AgentAcp.Problem("当前任务有独立项目限制或原会话授权已变化。未交给桌面执行，消息未发送。");
        string cid=UserMessageId(j.Request);
        string submitted="";
        bool rpcInFlight=false;
        async Task<JsonElement> Rpc(Func<Task<JsonElement>> call){
            rpcInFlight=true;
            var reply=await call();
            rpcInFlight=false;
            return reply;
        }
        async Task<bool> Withdraw(CancellationToken stop){
            if(!gate.Accepted||gate.Started||submitted==""||!gate.Live())return false;
            var page=await Rpc(()=>PendingInputs(id,stop));
            if(!Values(page,"data").Any(e=>S(e,"id")==submitted&&SameSubmission(e,cid,j.Prompt,image)))return false;
            if(!gate.Live())return false;
            var del=await Rpc(()=>Call("thread/queue/delete",new{threadId=id,queuedSubmissionId=submitted},stop));
            gate.Removed=Member(del,"deleted").ValueKind==JsonValueKind.True;
            return gate.Removed;
        }
        try{
            gate.Progress("正在核对电脑原会话");
            var meta=await VerifyTarget(id,cwd,j,token);
            bool followed=(j.Model!=""&&j.Model!=S(meta,"model"))||
                          (j.Effort!=""&&j.Effort!=S(meta,"reasoningEffort"));
            if(followed)gate.Progress("已自动跟随电脑原会话的模型和思考程度");
            // An authorization step may suspend while the desktop owner types.
            // Read both queues after it, and check the target again at commit.
            if(!await gate.Authorize(S(meta,"model"),S(meta,"reasoningEffort"),token))
                throw new AgentAcp.Problem("电脑未同意使用这条会话的原有权限。消息未发送。");
            token.ThrowIfCancellationRequested();
            if(!gate.Live())throw new OperationCanceledException();
            var before=await RecentTurns(id,token);
            var previous=Values(before,"data").FirstOrDefault();
            bool priorInterrupted=S(previous,"status")=="interrupted"&&S(previous,"id")!=""&&
                Member(previous,"completedAt").ValueKind==JsonValueKind.Number;
            if(OwnTurn(before,cid,j.Prompt).ValueKind!=JsonValueKind.Undefined)
                throw new AgentAcp.Problem("原会话已经收到这一轮，未重复提交，请刷新。");
            if(Values(await PendingInputs(id,token),"data").Any())
                throw new AgentAcp.Problem("电脑原会话已有其他排队消息，请等它处理后再发。本条未发送。");
            token.ThrowIfCancellationRequested();
            var target=await VerifyTarget(id,cwd,j,token);
            if(S(meta,"model")!=S(target,"model")||S(meta,"reasoningEffort")!=S(target,"reasoningEffort"))
                throw new AgentAcp.Problem("电脑原会话的模型或思考程度已变化。请刷新后再发，消息未发送。");
            if(!gate.Live())throw new OperationCanceledException();
            var parts=new List<object>{new{type="text",text=j.Prompt}};
            if(image!="")parts.Add(new{type="image",url=image});
            gate.Checkpoint();
            token.ThrowIfCancellationRequested();
            if(!gate.Live())throw new OperationCanceledException();
            gate.Submitted=true;
            desktopThread=id;
            // Exactly one write. A disconnect after this point is not a rejection.
            var ack=await Rpc(()=>Call("thread/queue/add",new{threadId=id,clientUserMessageId=cid,input=parts},token));
            var queued=Member(ack,"queuedSubmission");
            if(!SameSubmission(queued,cid,j.Prompt,image))throw new InvalidDataException();
            submitted=S(queued,"id");gate.Accepted=true;
            gate.Progress("原会话已入队 · 等待本轮启动");
            var clock=Stopwatch.StartNew();
            var interval=550;
            string lastStep="",lastBody="",turnId="";
            var progress=new DesktopProgress();
            const string checking="原会话已启动本轮 · 正在核对进度";
            long nextCheck=priorInterrupted?3600:12000;
            bool resumePending=priorInterrupted;
            while(clock.Elapsed<TimeSpan.FromHours(2)){
                await Task.Delay(interval,token);
                if(!gate.Live())throw new OperationCanceledException();
                var page=await Rpc(()=>RecentTurns(id,token));
                var current=OwnTurn(page,cid,j.Prompt);
                if(current.ValueKind!=JsonValueKind.Object){
                    if(gate.Started&&lastStep!=checking){
                        publish(lastBody,checking,"");lastStep=checking;
                    }
                    interval=Math.Min(2800,interval+250);
                    if(clock.ElapsedMilliseconds>nextCheck){
                        // An interrupted predecessor may leave the native queue
                        // paused. Start only our exact pending item, never the head
                        // by position, and never re-add the prompt.
                        if(!gate.Started&&resumePending&&S(Values(page,"data").FirstOrDefault(),"id")==S(previous,"id")){
                            resumePending=false;
                            var pending=Values(await Rpc(()=>PendingInputs(id,token)),"data").ToArray();
                            if(pending.Length==1&&S(pending[0],"id")==submitted&&SameSubmission(pending[0],cid,j.Prompt,image)){
                                var latest=await Rpc(()=>VerifyTarget(id,cwd,j,token));
                                if(S(latest,"model")==S(meta,"model")&&S(latest,"reasoningEffort")==S(meta,"reasoningEffort")&&
                                   S(Member(latest,"status"),"type")!="active"&&gate.Live()){
                                    token.ThrowIfCancellationRequested();
                                    try{
                                        gate.Progress("正在请求电脑继续处理这条排队消息");
                                        await Rpc(()=>Call("thread/queue/start",new{threadId=id,queuedSubmissionId=submitted},token));
                                    }catch(AgentAcp.Problem){
                                        // Only the official owner may be allowed to start.
                                        // Keep watching the existing item and do not resubmit.
                                        rpcInFlight=false;
                                        gate.Progress("电脑暂停了队列，请在 Codex 原会话继续这条消息");
                                    }
                                }
                            }
                        }
                        if(!gate.Started&&clock.ElapsedMilliseconds>=90000&&await Withdraw(token))
                            throw new AgentAcp.Problem("电脑未及时接收，已撤回这条排队消息。原会话未开始本轮任务。");
                        nextCheck=clock.ElapsedMilliseconds+12000;
                        if(!gate.Started&&clock.ElapsedMilliseconds>=120000)throw new TimeoutException();
                    }
                    continue;
                }
                if(turnId!=""&&turnId!=S(current,"id"))throw new InvalidDataException();
                turnId=S(current,"id");gate.Started=true;
                var state=S(current,"status");
                var items=Values(current,"items").ToList();
                var lastItem=items.LastOrDefault();
                var final=items.LastOrDefault(x=>S(x,"type")=="agentMessage"&&S(x,"phase")!="commentary");
                string body=Limit(S(final,"text").Trim(),180000);
                if(state=="completed"){
                    if(body=="")throw new AgentAcp.Problem("电脑已结束本轮，没有可显示的回复。请在原会话查看。");
                    string destination=desktopReroutes?.GetValueOrDefault(turnId)??"";
                    var (model,level)=ConfirmedSelection(meta,j with{Model="",Effort=""},destination);
                    return new(id,body,"",model,level,destination!=""?ReroutedNotice:
                        followed?"已按电脑原会话的模型和思考程度回复":"");
                }
                if(state=="failed")throw Failure("turn/completed",Reason(Member(current,"error")));
                // A second app-server rebuilds a live turn from the on-disk snapshot.
                // While the owner is still streaming, this can say "interrupted"
                // with no end time. Do not discard the turn at the first poll.
                if(state=="interrupted"&&Member(current,"completedAt").ValueKind==JsonValueKind.Number)
                    throw new AgentAcp.Problem("电脑中断了本轮任务，未自动重发。");
                var step=progress.Step(lastItem,items.Count);
                if(step!=lastStep||lastBody!=body){
                    publish(body,step,"");lastBody=body;lastStep=step;interval=850;
                }else interval=Math.Min(2200,interval+300);
            }
            throw new TimeoutException();
        }catch(AgentAcp.Problem)when(gate.Started&&!rpcInFlight||gate.Removed||!gate.Submitted){throw;}
        catch(Exception)when(gate.Submitted){
            if(!rpcInFlight&&!gate.Started&&gate.Accepted&&gate.Live()){
                using var finish=new CancellationTokenSource(1800);
                try{await Withdraw(finish.Token);}catch{}
            }
            throw new Unconfirmed(gate.PendingText);
        }catch(Exception ex)when(ex is not OperationCanceledException){
            throw new AgentAcp.Problem("当前电脑端无法核对官方队列，消息未发送。请检查 Codex 版本和原会话。");
        }
    }
    internal sealed class Unconfirmed(string notice):Exception(notice);
}
