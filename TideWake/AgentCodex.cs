using System.Text;
using System.Text.Json;

internal static class AgentFiles{
    internal static bool ImageRoute(string agent)=>agent is "codex" or "dsh" or "agy"||AgentClients.Sdk(agent);
    internal static bool Valid(string agent,string image){
        if(image=="")return true;
        if(!ImageRoute(agent)||image.Length>11_200_000)return false;
        try{
            if(image.StartsWith("data:image/png;base64,"))return Convert.FromBase64String(image[22..]).AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10});
            if(image.StartsWith("data:image/jpeg;base64,"))return Convert.FromBase64String(image[23..]).AsSpan().StartsWith(new byte[]{255,216,255});
        }catch(FormatException){}
        return false;
    }
}
internal sealed partial class AgentCodex(TextReader input,TextWriter output,Action<string,string,string> publish,Func<string,Task<bool>> ask,Func<AgentQuestions,Task<Dictionary<string,string>>>? inquire=null,Func<AgentJobs.Steering?>? enableSteering=null){
    string thread="",turn="",itemId="",diff="",warning="";
    StringBuilder message=new();
    int sequence;
    long last;
    bool done,writable;
    sealed record Pending(AgentQuestions Form,Task<Dictionary<string,string>> Task);
    readonly Queue<AgentQuestions> queue=new();
    readonly HashSet<string> seen=new();
    Pending? pending;
    void NextForm(){
        if(pending==null&&inquire!=null&&queue.TryDequeue(out var form))pending=new Pending(form,inquire(form));
    }
    void ReceiveQuestions(JsonElement item){
        if(inquire==null||!item.TryGetProperty("questions",out var qs)||qs.ValueKind!=JsonValueKind.Array||qs.GetArrayLength() is <1 or >12)return;
        var itemKey=S(item,"id");
        if(itemKey==""||!seen.Add(itemKey))return;
        var fields=new List<object>();
        foreach(var q in qs.EnumerateArray()){
            var options=new List<object>();
            if(q.TryGetProperty("options",out var opts)&&opts.ValueKind==JsonValueKind.Array)
                foreach(var opt in opts.EnumerateArray())if(opt.ValueKind==JsonValueKind.String)options.Add(new{label=opt.GetString(),description=""});
            fields.Add(new{id="q"+fields.Count,question=S(q,"title"),options,isSecret=q.TryGetProperty("isSecret",out var s)&&s.ValueKind!=JsonValueKind.False});
        }
        if(AgentQuestions.Parse(JsonSerializer.SerializeToElement(fields)) is {} form){queue.Enqueue(form);NextForm();}
    }
    async Task<string> Replies(CancellationToken stop){
        var result=new List<object>();
        while(pending!=null){
            var values=await pending.Task.WaitAsync(stop);
            foreach(var field in pending.Form.Fields)
                if(values.TryGetValue(field.Id,out var answer))result.Add(new{question=field.Question,answer});
            pending=null;NextForm();
        }
        return result.Count==0?"":"对上一轮提问的回答：\n"+JsonSerializer.Serialize(result,new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
    }
    static string S(JsonElement x,string k)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    static string Limit(string value,int max)=>value.Length>max?value[..max]+"\n（超出预览范围，请在原生会话查看）":value;
    async Task Send(object data){
        await output.WriteLineAsync(JsonSerializer.Serialize(data));
        await output.FlushAsync();
    }
    void Pulse(string step,bool flush=false){
        if(!flush&&Environment.TickCount64-last<140)return;
        last=Environment.TickCount64;
        publish(Limit(message.ToString(),180000),step,Limit(diff,120000));
    }
    // Error.message can contain the user's input, local paths and HTTP headers.
    // Publish only our own descriptions of the protocol stage and known codes.
    static JsonElement Member(JsonElement x,string name)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(name,out var v)?v:default;
    internal static string Reason(JsonElement error){
        var data=Member(error,"data");
        var info=Member(error,"codexErrorInfo");
        if(info.ValueKind==JsonValueKind.Undefined)info=Member(data,"codexErrorInfo");
        string type=info.ValueKind switch{
            JsonValueKind.String=>info.GetString()??"",
            JsonValueKind.Object=>info.EnumerateObject().Select(x=>x.Name).FirstOrDefault()??"",
            _=>S(data,"type")
        };
        var http=Member(Member(info,type),"httpStatusCode");
        int status=http.ValueKind==JsonValueKind.Number&&http.TryGetInt32(out int h)?h:0;
        var code=Member(error,"code");
        int n=code.ValueKind==JsonValueKind.Number&&code.TryGetInt32(out int rpc)?rpc:0;
        var msg=S(error,"message");
        if(msg.Length>4096)msg=msg[..4096];
        bool Has(string value)=>msg.Contains(value,StringComparison.OrdinalIgnoreCase);
        if(type=="modelProviderMismatch"||Has("model provider mismatch"))return "这条会话与当前模型服务商不同，请在电脑端核对原服务商";
        if(type=="threadArchived"||Has("is archived")||Has("archived thread"))return "会话已归档，请先在电脑取消归档";
        if(type=="threadNotFound"||Has("thread not found")||Has("no rollout found")||Has("unknown thread"))return "电脑上未找到原会话，请刷新会话列表";
        if(Has("mcp")&&(Has("required")||Has("failed to start")))return "电脑端需要的 MCP 服务未就绪";
        if(type=="activeTurnNotSteerable"||Has("already running")||Has("active turn"))return "原会话仍在执行上一轮任务";
        if(type is "sessionBudgetExceeded" or "apiKeySpendLimitExceeded" or "projectSpendLimitExceeded" or "organizationSpendLimitExceeded" or "gatewaySpendLimitExceeded")return "当前会话或服务的消费额度已达上限";
        if(type is "rateLimitExceeded" or "usageLimitExceeded"||status==429)return "服务端用量或请求频率达到限制";
        if(type=="unauthorized"||status==401)return "电脑端的登录或服务授权已失效";
        if(status==403)return "服务商拒绝了当前请求，请核对所选模型的访问权限";
        if(type is "serverOverloaded" or "internalServerError" or "policyCapacityUnavailable" or "flexUnavailable"||status>=500||n==-32001)return "服务暂时繁忙或不可用";
        if(type is "httpConnectionFailed" or "responseStreamConnectionFailed" or "responseStreamDisconnected" or "responseTooManyFailedAttempts")return "电脑与模型服务的连接中断";
        if(type=="contextWindowExceeded")return "本次输入超过模型的上下文长度";
        if(type=="modelNotFound"||Has("unsupported model")||Has("model not found"))return "所选模型不可用，请刷新模型列表";
        if(type=="sandboxError")return "工作区沙箱未能执行操作";
        if(type is "inferenceHookDenied" or "tooManyDenials" or "misalignmentPolicyViolation" or "cyberPolicy" or "bioPolicy")return "电脑端或模型服务未接受这次操作";
        if(Has("working directory")||Has("invalid cwd"))return "原工作目录不可用，请在电脑端检查项目位置";
        if(Has("permission denied")||Has("access is denied"))return "电脑拒绝了相关文件或目录的访问请求";
        if(n==-32601)return "当前 Codex 版本未提供这个接口";
        if(n==-32602||type=="badRequest")return "Codex 拒绝了本次参数，请核对模型与思考程度";
        if(AgentOutput.Classify(msg) is {Length:>0} safe)return safe.TrimEnd('。');
        return n is -32600 or -32603 or -32700?"电脑端返回错误 "+n:"电脑端未说明具体原因";
    }
    static AgentAcp.Problem Failure(string operation,string reason){
        string phase=operation switch{
            "initialize"=>"初始化","thread/start"=>"新建会话","thread/resume"=>"续接原会话",
            "turn/start"=>"启动本轮",_=>"执行本轮"
        };
        return new AgentAcp.Problem($"Codex · {phase}失败：{reason}。"+
            (operation is "initialize" or "thread/start" or "thread/resume"?"消息未发送。":"未自动重发。"));
    }
    // Until turn/start has acknowledged its turn id, unsolicited events from an
    // older turn in this thread are indistinguishable from our own. Buffer only
    // bounded notifications, never use them to pick the target or grant a request.
    readonly Queue<string> beforeStart=new();
    static string EventTurn(JsonElement data){
        var direct=S(data,"turnId");
        var nested=S(Member(data,"turn"),"id");
        return direct==""?nested:nested==""||nested==direct?direct:"";
    }
    bool OurTurn(JsonElement data)=>thread!=""&&turn!=""&&S(data,"threadId")==thread&&EventTurn(data)==turn;
    // thread/read exposes configured values, not per-turn telemetry. An override
    // requested by the phone is not proof that the provider applied that level.
    // model/rerouted identifies a specific turn, but says nothing about effort.
    static (string model,string level) ConfirmedSelection(JsonElement settings,PhoneJob row,string destination){
        if(destination!="")return (destination,"");
        string model=S(settings,"model"),level=S(settings,"reasoningEffort");
        if(row.Effort!=""&&row.Effort!=level||!AgentJobs.Levels("codex").Contains(level))level="";
        return (AgentJobs.SupportedModel(model)?model:"",level);
    }
    const string ReroutedNotice="服务端切换了模型，已显示实际返回的模型";
    static string Destination(JsonElement data){
        string name=S(data,"toModel");
        return AgentJobs.SupportedModel(name)?name:"";
    }
    string deferred="",lastError="",rerouted="";
    async Task<JsonElement> Read(int id,CancellationToken stop,string operation="turn/completed"){
        int steering=0,manual=0,buffered=0;
        using var mailbox=id==-1&&turn!=""?enableSteering?.Invoke():null;
        using var startDeadline=operation=="turn/start"?CancellationTokenSource.CreateLinkedTokenSource(stop):null;
        bool awaitingReceipt=false;
        while(true){
            stop.ThrowIfCancellationRequested();
            var next=id==-1&&beforeStart.TryDequeue(out var early)?Task.FromResult<string?>(early):input.ReadLineAsync(startDeadline?.Token??stop).AsTask();
            if(mailbox!=null&&!done&&manual==0&&steering==0&&pending==null&&deferred==""&&!next.IsCompleted){
                // Keep the app-server channel single-writer, including the
                // routing of replies to approvals and interactive questions.
                await Task.WhenAny(next,mailbox.Signal);
                if(!next.IsCompleted&&mailbox.Take() is {Length:>0} extra){
                    manual=++sequence;
                    await Send(new{id=manual,method="turn/steer",@params=new{threadId=thread,expectedTurnId=turn,input=new[]{new{type="text",text=extra}}}});
                }
            }else if(id==-1&&!done&&pending!=null&&steering==0&&turn!=""&&deferred==""){
                var oldest=pending.Task;
                await Task.WhenAny(next,oldest);
                if(!next.IsCompleted&&oldest.IsCompleted){
                    deferred=await Replies(stop);
                    if(deferred=="")deferred="跳过这次提问，请结束本轮，不执行额外操作。";
                    steering=++sequence;
                    await Send(new{id=steering,method="turn/steer",@params=new{threadId=thread,expectedTurnId=turn,input=new[]{new{type="text",text=deferred}}}});
                }
            }
            string? line;
            try{line=await next;}
            catch(OperationCanceledException)when(!stop.IsCancellationRequested&&awaitingReceipt){
                throw new Unconfirmed("正在等待 Codex 确认新回合，未代答或重发。请刷新原会话核对。");
            }
            if(line==null)break;
            if(line.Length==0||line[0]!='{')continue;
            using var doc=JsonDocument.Parse(line);
            var e=doc.RootElement;
            // Both notifications and interactive RPCs can race the start receipt.
            // Never guess the new turn from the first event, even in the same thread.
            if(startDeadline!=null&&turn==""&&thread!=""&&e.TryGetProperty("params",out var first)&&
               S(first,"threadId")==thread&&EventTurn(first)!=""&&
               (!e.TryGetProperty("id",out _)||S(e,"method") is "item/tool/requestUserInput" or
                    "item/commandExecution/requestApproval" or "item/fileChange/requestApproval")){
                if(beforeStart.Count>=128||line.Length>524288-buffered)
                    throw new Unconfirmed("Codex 启动回执前的事件过多，未确认本轮结果。请刷新原会话，不要重发。");
                if(!awaitingReceipt){awaitingReceipt=true;startDeadline.CancelAfter(TimeSpan.FromSeconds(20));}
                buffered+=line.Length;
                beforeStart.Enqueue(line);continue;
            }
            if(e.TryGetProperty("id",out var request)){
                if(e.TryGetProperty("method",out _)){
                    var method=S(e,"method");
                    if(method=="item/tool/requestUserInput"){
                        var p=e.GetProperty("params");
                        Dictionary<string,string> entries=new();
                        bool ours=OurTurn(p);
                        if(ours
                            &&inquire!=null&&p.TryGetProperty("questions",out var questions)&&AgentQuestions.Parse(questions) is {} form)
                            entries=await inquire(form);
                        if(ours&&entries.Count==0)warning="提问已跳过或超时，请在会话内补充";
                        await Send(new{id=request,result=new{answers=entries.ToDictionary(pair=>pair.Key,pair=>new{answers=new[]{pair.Value}})}});
                    }else if(method is "item/commandExecution/requestApproval" or "item/fileChange/requestApproval"){
                        var p=e.GetProperty("params");
                        bool command=method.Contains("commandExecution");
                        string reason=S(p,"reason");
                        var what=command?S(p,"command"):S(p,"grantRoot");
                        var detail=(command?"执行命令 · ":"允许写入 · ")+what+"\n"+S(p,"cwd")+"\n"+reason;
                        bool ours=OurTurn(p);
                        bool allow=ours&&what!=""&&writable&&await ask(detail);
                        if(ours&&!allow)warning="部分操作未授权";
                        await Send(new{id=request,result=new{decision=allow?"accept":"decline"}});
                    }else{
                        await Send(new{id=request,error=new{code=-32601,message="Unsupported client operation"}});
                        warning="部分交互需在电脑原客户端处理";
                    }
                    continue;
                }
                if(request.ValueKind!=JsonValueKind.Number||!request.TryGetInt32(out int n))continue;
                if(manual!=0&&n==manual){
                    manual=0;
                    int status=e.TryGetProperty("error",out _)?422:S(Member(e,"result"),"turnId")==turn?200:408;
                    mailbox!.Finish(status);
                    if(status==200)Pulse("本轮已接收补充",true);
                    continue;
                }
                if(steering!=0&&n==steering){
                    // Only a definite rejection permits retry after the turn ends.
                    if(e.TryGetProperty("result",out _))deferred="";
                    else if(!e.TryGetProperty("error",out _))throw new AgentAcp.Problem("回复状态未知，未重复提交");
                    steering=0;
                    if(done)return default;
                    continue;
                }
                if(n!=id)continue;
                if(e.TryGetProperty("error",out var err)){
                    if(operation=="thread/resume"&&WriterConflict(err,resuming))throw new Occupied();
                    throw Failure(operation,Reason(err));
                }
                return e.GetProperty("result").Clone();
            }
            if(!e.TryGetProperty("params",out var data))continue;
            if(desktopThread!=""&&S(e,"method")=="model/rerouted"){
                RecordDesktopReroute(data);continue;
            }
            if(thread==""||S(data,"threadId")!=thread)continue;
            if(!OurTurn(data))continue;
            switch(S(e,"method")){
                case "error":
                    if(Member(data,"willRetry").ValueKind==JsonValueKind.True)Pulse("Codex 正在重新连接模型服务",true);
                    else lastError=Reason(Member(data,"error"));
                    break;
                case "model/rerouted":
                    if(Destination(data) is {Length:>0} actual){
                        rerouted=actual;
                    }
                    break;
                case "item/agentMessage/delta":
                    if(itemId!=S(data,"itemId")){message.Clear();itemId=S(data,"itemId");}
                    if(message.Length<180000)message.Append(S(data,"delta"));Pulse("正在回复");break;
                case "turn/diff/updated":diff=Limit(S(data,"diff"),120000);Pulse("更新文件差异",true);break;
                case "item/started":
                case "item/completed":
                    var item=data.GetProperty("item");
                    var kind=S(item,"type");
                    if(S(e,"method")=="item/started"){
                        if(kind is "commandExecution" or "fileChange" or "mcpToolCall")Pulse(kind=="commandExecution"?"正在执行命令":kind=="fileChange"?"正在编辑文件":"正在调用工具",true);
                    }else if(kind=="agentMessage"){
                        itemId=S(item,"id");message.Clear();message.Append(Limit(S(item,"text"),180000));Pulse("正在回复",true);
                        ReceiveQuestions(item);
                    }else if(kind=="commandExecution"&&S(item,"status")=="failed"&&(!item.TryGetProperty("exitCode",out var code)||code.ValueKind!=JsonValueKind.Number||code.GetInt32()<0))warning="命令进程未正常启动";
                    break;
                case "turn/completed":
                    var result=data.GetProperty("turn");
                    if(turn!=""&&S(result,"id")!=turn)break;
                    if(S(result,"status")=="interrupted")throw new AgentAcp.Problem("Codex · 本轮已在电脑端中断，未自动重发。");
                    if(S(result,"status")!="completed"){
                        var why=Reason(Member(result,"error"));
                        throw Failure("turn/completed",why=="电脑端未说明具体原因"&&lastError!=""?lastError:why);
                    }
                    done=true;Pulse("完成",true);
                    if(steering!=0)continue;
                    return default;
            }
        }
        if(lastError==""&&operation is "turn/start" or "turn/completed")
            throw new Unconfirmed("Codex 对话组件提前退出，本轮结果待核对。请刷新原会话，不要重发。");
        throw Failure(operation,lastError!=""?lastError:"Codex 对话组件提前退出");
    }
    async Task<JsonElement> Call(string method,object args,CancellationToken stop){
        await Send(new{id=++sequence,method,@params=args});
        return await Read(sequence,stop,method);
    }
    internal async Task<AgentAcp.Reply> Execute(string cwd,string native,PhoneJob row,bool write,string image,CancellationToken stop,DesktopAccess? desktop=null){
        writable=write;
        await Call("initialize",new{clientInfo=new{name="tide_link",title="TideLink",version="0.10.0"},capabilities=new{experimentalApi=true}},stop);
        await Send(new{method="initialized"});
        var args=new Dictionary<string,object>{{"approvalPolicy","on-request"},{"approvalsReviewer","user"},{"sandbox",write?"workspace-write":"read-only"}};
        // Do not relocate an imported thread under TideWake\Tasks. Codex will
        // restore the thread's cwd; only an explicitly granted project may set it.
        if(native==""||row.Project!="")args["cwd"]=cwd;
        if(row.Model!="")args["model"]=row.Model;
        if(native!=""){args["threadId"]=native;args["excludeTurns"]=true;}
        JsonElement created;
        resuming=native;
        try{created=await Call(native==""?"thread/start":"thread/resume",args,stop);}
        catch(Occupied){
            if(desktop==null)throw new AgentAcp.Problem("Codex 已在电脑打开这条原会话。没有获得原会话的接续权限，消息未发送。");
            return await DesktopTurn(cwd,native,row,image,desktop,stop);
        }
        finally{resuming="";}
        if(row.Model!=""&&S(created,"model")!=row.Model)throw new AgentAcp.Problem("Codex 未确认所选模型，未发送");
        thread=S(created.GetProperty("thread"),"id");
        if(!Guid.TryParseExact(thread,"D",out _)||native!=""&&native!=thread)throw new AgentAcp.Problem("Codex 会话标识不一致，未发送");
        if(native!=""&&(row.Project!=""||desktop!=null)&&(!AgentBuddy.Same(cwd,S(created,"cwd"))))throw new AgentAcp.Problem("Codex 未确认原项目目录，消息未发送。");
        var policy=S(created.GetProperty("sandbox"),"type");
        if(policy!="readOnly"&&!(write&&policy=="workspaceWrite"))throw new AgentAcp.Problem("Codex 返回的工作区权限不一致，未发送");
        var parts=new List<object>{new{type="text",text=row.Prompt}};
        if(image!="")parts.Add(new{type="image",url=image});
        var request=new Dictionary<string,object>{{"threadId",thread},{"input",parts}};
        if(row.Effort!="")request["effort"]=row.Effort;
        if(AgentLedger.Valid(row.Request))request["clientUserMessageId"]=UserMessageId(row.Request);
        for(int round=0;;round++){
            if(round>=12)throw new AgentAcp.Problem("本轮提问次数较多，请在原会话继续");
            // A follow-up answer is a distinct message in the same session.
            if(round>0)request.Remove("clientUserMessageId");
            done=false;turn="";lastError="";rerouted="";beforeStart.Clear();
            var ready=await Call("turn/start",request,stop);
            turn=S(Member(ready,"turn"),"id");
            if(string.IsNullOrWhiteSpace(turn))
                throw new Unconfirmed("Codex 未确认本轮标识。请刷新原会话，不要重发。");
            if(!done)await Read(-1,stop);
            if(pending==null&&deferred=="")break;
            var reply=deferred!=""?deferred:await Replies(stop);
            deferred="";
            if(reply==""){
                if(message.Length==0)message.Append("已跳过本轮提问，可在原会话继续。");
                break;
            }
            parts.Clear();parts.Add(new{type="text",text=reply});itemId="";message.Clear();
            Pulse("已回答，正在原会话继续",true);
        }
        if(message.Length==0)throw new AgentAcp.Problem("Codex 本轮未返回可见正文");
        var (modelName,level)=ConfirmedSelection(created,row,rerouted);
        return new(thread,Limit(message.ToString().Trim(),180000),warning,modelName,level,rerouted==""?"":ReroutedNotice);
    }
}
