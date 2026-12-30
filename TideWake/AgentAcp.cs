using System.Text;
using System.Text.Json;

// Request IDs and the native session ID are checked independently. No desktop
// permissions or client filesystem/terminal functions are advertised to ACP.
internal sealed partial class AgentAcp(TextReader input,TextWriter output,Action<string,string,string>? pulse=null,Func<string,Task<bool>>? approve=null,string client="DSH",
    Func<AgentQuestions,Task<Dictionary<string,string>>>? inquire=null,bool verifyAgySource=false){
    internal sealed class Problem(string message):Exception(message);
    internal sealed record Reply(string Session,string Answer,string Warning,string Model="",string Effort="",string Note="");
    int seq;
    string session="",lastMessage="",lastPhase="";
    void Phase(string step){
        if(step==lastPhase)return;
        lastPhase=step;
        pulse?.Invoke(text.ToString(),step,"");
    }
    bool denied;
    readonly StringBuilder text=new();
    Action<string,string,string>? replay;
    static string S(JsonElement e,string k)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    async Task Send(object data){
        await output.WriteLineAsync(JsonSerializer.Serialize(data));
        await output.FlushAsync();
    }
    async Task<JsonElement> Call(string method,object args,CancellationToken token){
        int id=++seq;
        await Send(new{jsonrpc="2.0",id,method,@params=args});
        while(await input.ReadLineAsync(token) is {} line){
            if(line.Length>2_000_000)throw new Problem(client+" 返回的数据过大");
            if(!line.StartsWith('{'))continue;
            using var doc=JsonDocument.Parse(line);
            var e=doc.RootElement;
            if(e.TryGetProperty("method",out _)){
                string name=S(e,"method");
                if(e.TryGetProperty("id",out var request)){
                    if(Ag&&name=="elicitation/create"){
                        await AgyAsk(method,request,e,token);
                        continue;
                    }
                    if(name=="session/request_permission"){
                        string choice="";
                        if(Ag&&(method!="session/prompt"||session==""||!e.TryGetProperty("params",out var scope)||S(scope,"sessionId")!=session)){
                            await Send(new{jsonrpc="2.0",id=request,result=new{outcome=new{outcome="cancelled"}}});
                            continue;
                        }
                        if(approve!=null&&e.TryGetProperty("params",out var req)&&S(req,"sessionId")==session&&req.TryGetProperty("options",out var options)&&options.ValueKind==JsonValueKind.Array&&req.TryGetProperty("toolCall",out var tool)&&tool.ValueKind==JsonValueKind.Object){
                            string title=S(tool,"title");
                            string detail=tool.TryGetProperty("rawInput",out var raw)?raw.ToString():"";
                            var once=options.EnumerateArray().FirstOrDefault(v=>S(v,"kind")=="allow_once");
                            if(title!=""&&detail!=""&&S(once,"optionId")!=""&&
                                (!Ag||SafeAgyPermission(title,detail,options,S(once,"optionId")))&&
                                await approve(title+"\n"+detail)&&!token.IsCancellationRequested)choice=S(once,"optionId");
                        }
                        if(choice==""){
                            denied=true;
                            await Send(new{jsonrpc="2.0",id=request,result=new{outcome=new{outcome="cancelled"}}});
                        }else await Send(new{jsonrpc="2.0",id=request,result=new{outcome=new{outcome="selected",optionId=choice}}});
                    }else await Send(new{jsonrpc="2.0",id=request,error=new{code=-32601,message="Unsupported client operation"}});
                    continue;
                }
                if(name!="session/update"||!e.TryGetProperty("params",out var p)||S(p,"sessionId")!=session||
                    !p.TryGetProperty("update",out var update)||update.ValueKind!=JsonValueKind.Object)continue;
                // A resumed ACP process can report its active level key before
                // the RPC result. Do not mix text replay into the live turn.
                if(Ag&&session!=""&&method is ("session/resume" or "session/load" or "session/set_config_option" or "session/prompt")
                   &&S(update,"sessionUpdate")=="config_option_update"){AgyConfig(update);continue;}
                if(method is not ("session/prompt" or "session/load"))continue;
                if(method=="session/load"){
                    // History replay is not live output. Ignore tools, thoughts, files and client requests.
                    if(S(update,"sessionUpdate") is "user_message_chunk" or "agent_message_chunk"&&
                        update.TryGetProperty("content",out var block)&&S(block,"type")=="text")
                        replay?.Invoke(S(update,"sessionUpdate")=="user_message_chunk"?"user":"assistant",S(update,"messageId"),S(block,"text"));
                    continue;
                }
                // Only publish a stage or counts. Never expose private reasoning, command arguments or tool output.
                switch(S(update,"sessionUpdate")){
                    case "agent_thought_chunk":Phase("正在思考");continue;
                    case "usage_update" when Ag:Phase("正在核对用量");continue;
                    case "current_mode_update" when Ag:Phase("执行模式已更新");continue;
                    case "plan":
                        if(update.TryGetProperty("entries",out var todo)&&todo.ValueKind==JsonValueKind.Array&&todo.GetArrayLength()>0){
                            int count=todo.EnumerateArray().Count(x=>S(x,"status")=="completed");
                            Phase($"计划已完成 {count}/{todo.GetArrayLength()} 步");
                        }else Phase("正在规划");
                        continue;
                    case "tool_call":case "tool_call_update":
                        Phase(S(update,"status") switch{
                            "completed"=>"工具执行完成","failed"=>"工具执行失败","pending"=>"等待调用工具",
                            _=>S(update,"kind") switch{"read"=>"正在读取文件","edit"=>"正在编辑文件","search"=>"正在搜索","execute"=>"正在执行命令",_=>"正在调用工具"}
                        });
                        continue;
                    case "agent_message_chunk":lastPhase="";break;
                    default:continue;
                }
                if(!update.TryGetProperty("content",out var content)||S(content,"type")!="text")continue;
                var mid=S(update,"messageId");
                if(mid!=""&&mid!=lastMessage){text.Clear();lastMessage=mid;}
                if(text.Length<180000){text.Append(S(content,"text"));pulse?.Invoke(text.ToString(),client+" 正在回复","");}
                continue;
            }
            if(!e.TryGetProperty("id",out var rid)||rid.ValueKind!=JsonValueKind.Number||!rid.TryGetInt32(out int n)||n!=id)continue;
            if(e.TryGetProperty("error",out var error)){
                if(Ag)AgyError(error,method);
                // Preserve actionable vendor failures, never expose the raw request or key in an RPC error.
                string safe=AgentOutput.Classify(error.GetRawText());
                if(safe!="")throw new Problem(client+" · "+safe);
                var msg=S(error,"message");
                if(msg.Contains("auth",StringComparison.OrdinalIgnoreCase))throw new Problem(client+" 授权状态未确认，请检查电脑端网络和登录。");
                throw new Problem(method switch{
                    "session/resume" or "session/load"=>client+" 会话正在使用或工作区不可用，未另建副本",
                    "session/set_config_option"=>client+" 未接受模型或思考程度，消息未发送。请刷新选项。",
                    "session/prompt"=>client+" 未完成本轮，请检查电脑端模型服务",
                    _=>client+" 连接失败，请核对电脑端 ACP 组件"
                });
            }
            if(e.TryGetProperty("result",out var result)){
                if(Ag&&session!=""&&result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("sessionId",out var returned)&&
                   (returned.ValueKind!=JsonValueKind.String||!returned.ValueEquals(session)))
                    throw new Problem("反重力返回了其他会话，已停止，未自动重发");
                return result.Clone();
            }
        }
        throw new Problem(client+" 会话服务已退出，请检查电脑上的 ACP 配置");
    }
    internal async Task<List<AgentSources.Entry>> Conversations(CancellationToken token){
        var init=await Call("initialize",new{protocolVersion=1,clientCapabilities=new{},clientInfo=new{name="TideLink",version="0.13"}},token);
        if(Ag&&(!init.TryGetProperty("protocolVersion",out var version)||version.ValueKind!=JsonValueKind.Number||!version.TryGetInt32(out int v)||v!=1))
            throw new Problem("反重力 ACP 协议不匹配，请在电脑更新 CLI");
        return await AgyIndex(init,token);
    }
    async Task<List<AgentSources.Entry>> AgyIndex(JsonElement init,CancellationToken token,bool requireComplete=false){
        if(!init.TryGetProperty("agentCapabilities",out var caps)||caps.ValueKind!=JsonValueKind.Object||
            !caps.TryGetProperty("sessionCapabilities",out var methods)||methods.ValueKind!=JsonValueKind.Object||
            !methods.TryGetProperty("list",out var permission)||permission.ValueKind is not (JsonValueKind.Object or JsonValueKind.True))
            throw new Problem("此版本未开放会话列表");
        var list=new List<AgentSources.Entry>();
        var invalid=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var verifiedRoots=new Dictionary<string,bool>(StringComparer.Ordinal);
        bool complete=false;
        string cursor="";
        var cursors=new HashSet<string>(StringComparer.Ordinal);
        for(int page=0;page<25&&list.Count<2000;page++){
            var data=await Call("session/list",cursor==""?new{}:(object)new{cursor},token);
            foreach(var item in data.GetProperty("sessions").EnumerateArray()){
                var id=S(item,"sessionId");string cwd=S(item,"cwd");
                if(!Guid.TryParseExact(id,"D",out var guid)||guid==Guid.Empty)continue;
                if(!verifiedRoots.TryGetValue(cwd,out bool local))verifiedRoots[cwd]=local=AgentArchive.Local(cwd);
                if(!local){invalid.Add(id);continue;}
                var name=TidePanel.TideHistory.Title(S(item,"title"));
                long stamp=DateTimeOffset.TryParse(S(item,"updatedAt"),out var date)?date.ToUnixTimeMilliseconds():0;
                var (model,effort)=AgyChoices(item);
                list.Add(new("agy",id,cwd,name.Length>0?name[..Math.Min(110,name.Length)]:"Antigravity",stamp,Model:model,Effort:effort));
            }
            var next=S(data,"nextCursor");
            if(next==""){complete=true;break;}
            if(!cursors.Add(next))break;
            cursor=next;
        }
        if(requireComplete&&!complete)throw new Problem("反重力未返回完整会话索引，未提交消息。请刷新后重试。");
        // Pages may overlap while the desktop writes a new turn. Keep the
        // newest copy, but never guess a project if one ID maps to two roots.
        return list.GroupBy(x=>x.Id,StringComparer.OrdinalIgnoreCase)
            .Where(group=>!invalid.Contains(group.Key)&&group.Select(x=>Path.TrimEndingDirectorySeparator(x.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1)
            .Select(group=>group.MaxBy(x=>x.Stamp)!).OrderByDescending(x=>x.Stamp).Take(2000).ToList();
    }
    internal async Task<object> Replay(string key,CancellationToken ct,AgentSources.Entry? expected=null){
        var known=await Conversations(ct);
        var found=known.FirstOrDefault(x=>x.Key==key)??throw new Problem("未找到电脑原会话");
        if(expected!=null&&(expected.Id!=found.Id||!AgentArchive.SameRoot(expected.Path,found.Path)))
            throw new Problem("反重力会话所属项目已变化，请刷新后重试");
        session=found.Id;
        var turns=new List<object[]>();string user="",role="",mid="";
        var buffer=new StringBuilder();int count=0;bool trimmed=false;
        void Flush(){
            if(buffer.Length==0)return;
            var value=buffer.ToString();buffer.Clear();
            if(value.Length>180000||TidePanel.TideHistory.Title(value)==""||value.Contains("<environment_context>")||value.Contains("<system-reminder>"))value="[已略去非公开内容]";
            count+=value.Length;
            if(role=="user"){if(user!="")turns.Add([user,"",false]);user=value;}
            else{turns.Add([user,value,true]);user="";}
            while(count>650000&&turns.Count>0){
                count-=((string)turns[0][0]).Length+((string)turns[0][1]).Length;
                trimmed=true;turns.RemoveAt(0);
            }
        }
        replay=(who,id,body)=>{
            if(who!=role||mid!=""&&id!=""&&id!=mid)Flush();
            role=who;mid=id;
            if(buffer.Length<=180000)buffer.Append(body.AsSpan(0,Math.Min(180001,body.Length)));
        };
        var reply=await Call("session/load",new{sessionId=session,cwd=found.Path,mcpServers=Array.Empty<object>()},ct);
        if(S(reply,"sessionId") is {Length:>0} returned&&returned!=session)throw new Problem("会话不匹配");
        if(Ag){AgyConfig(reply);AgentArchive.Remember(found,agModel,agEffort);}
        Flush();
        if(user!="")turns.Add([user,"",false]);
        using var closing=CancellationTokenSource.CreateLinkedTokenSource(ct);
        closing.CancelAfter(1500);
        try{await Call("session/close",new{sessionId=session},closing.Token);}catch(Exception)when(!ct.IsCancellationRequested){}
        return new{turns,truncated=trimmed,revision=found.Stamp.ToString(),external=true};
    }
    async Task<string> Workspace(CancellationToken token){
        string cursor="";
        for(int page=0;page<50;page++){
            var index=await Call("session/list",cursor==""?new{}:(object)new{cursor},token);
            foreach(var e in index.GetProperty("sessions").EnumerateArray()){
                if(S(e,"sessionId")!=session)continue;
                var path=S(e,"cwd");
                if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!Directory.Exists(path))break;
                return path;
            }
            cursor=S(index,"nextCursor");if(cursor=="")break;
        }
        throw new Problem(client+" 工作区不可用或会话正在使用，未另开会话");
    }
    internal async Task<Reply> Execute(string cwd,string native,string prompt,Func<bool> active,CancellationToken token,string image="",string model="",string effort=""){
        object features=Ag&&inquire!=null?new{elicitation=new{form=new{}}}:new{};
        var init=await Call("initialize",new{protocolVersion=1,clientCapabilities=features,clientInfo=new{name="TideLink",version=Ag?"0.13":"0.9"}},token);
        if(!init.TryGetProperty("protocolVersion",out var proto)||proto.GetInt32()!=1)throw new Problem(client+" 协议版本不匹配");
        if(image.Length>0&&(!init.TryGetProperty("agentCapabilities",out var caps)||caps.ValueKind!=JsonValueKind.Object||
           !caps.TryGetProperty("promptCapabilities",out var prompts)||prompts.ValueKind!=JsonValueKind.Object||
           !prompts.TryGetProperty("image",out var accepts)||accepts.ValueKind!=JsonValueKind.True))
            throw new Problem(client+" 当前通道未声明支持图片，消息未发送。请检查模型或改用文字。");
        if(!active())throw new OperationCanceledException();
        JsonElement config;
        if(native!=""){
            if(!Guid.TryParseExact(native,"D",out _))throw new Problem(client+" 会话标识无效");
            if(Ag&&verifyAgySource){
                // Use the running ACP process rather than trusting an old phone
                // selection or opening a second CLI. Resume changes the effective
                // working directory, so ID alone is insufficient.
                var index=await AgyIndex(init,token,true);
                var match=index.SingleOrDefault(x=>x.Id==native);
                if(match==null||!AgentArchive.SameRoot(cwd,match.Path)){
                    AgentArchive.Invalidate();
                    throw new Problem("反重力当前账号未列出原会话，或项目目录已变化。未发送，也没有另建会话。请刷新会话列表。");
                }
                if(!active())throw new OperationCanceledException();
            }
            session=native;
            if(client=="DSH")cwd=await Workspace(token);
            string resume=Ag?AgyResume(init):"session/resume";
            if(Ag)Phase("正在续接反重力原会话");
            var response=await Call(resume,new{cwd,sessionId=session,mcpServers=Array.Empty<object>()},token);
            if(S(response,"sessionId") is {Length:>0} seen&&seen!=session)throw new Problem(client+" 未确认原会话，消息未发送");
            config=response;
        }else{
            var fresh=await Call("session/new",new{cwd,mcpServers=Array.Empty<object>()},token);
            config=fresh;
            session=S(fresh,"sessionId");
            if(!Guid.TryParseExact(session,"D",out _))throw new Problem(client+" 未返回会话标识");
        }
        if(!active())throw new OperationCanceledException();
        if(Ag)AgyConfig(config);
        async Task SetOption(string configId,string value){
            if(!active())throw new OperationCanceledException();
            var state=await Call("session/set_config_option",new{sessionId=session,configId,value},token);
            if(!state.TryGetProperty("configOptions",out var options)||options.ValueKind!=JsonValueKind.Array||
               !options.EnumerateArray().Any(e=>S(e,"id")==configId&&S(e,"currentValue")==value))
                throw new Problem(client+" 未确认所选模型或思考程度，未发送");
            // Some clients return only the changed choice. If the entire
            // catalogue is included, changing effort must not reset the model.
            if(model!=""&&configId!="model"&&options.EnumerateArray().Any(e=>S(e,"id")=="model"&&
               S(e,"currentValue")!=(client=="DSH"?AgentJobs.DshValue(model):model)))
                throw new Problem(client+" 调整思考程度后模型发生了变化，未发送。请刷新模型列表。");
            config=state;
            if(Ag)AgyConfig(state);
        }
        if(model!="")await SetOption("model",client=="DSH"?AgentJobs.DshValue(model):model);
        if(effort!="")await SetOption(client=="DSH"?"reasoning_effort":Ag?agLevelKey:"thought_level",effort);
        if(!active())throw new OperationCanceledException();
        if(Ag&&((model!=""&&agModel!=model)||(effort!=""&&agEffort!=effort)))throw new Problem("反重力模型或思考程度已变化，消息未发送");
        var parts=new List<object>{new{type="text",text=prompt}};
        if(image!="")parts.Add(new{type="image",data=image.Split(',')[1],mimeType=image.Split(';')[0][5..]});
        JsonElement answer;
        try{answer=await Call("session/prompt",new{sessionId=session,prompt=parts},token);}
        finally{if(Ag)AgentArchive.Invalidate();}
        var message=text.ToString().Trim();
        if(Ag&&message=="")throw new Problem(agNote!=""?agNote:denied?"反重力操作未获批准，未执行":AgyStop(S(answer,"stopReason")));
        if(message=="")throw new Problem(denied?client+" 请求额外权限，请在电脑上确认操作":client+" 未返回正文，请检查模型和账户");
        string warning=denied?client+" 的额外权限请求未执行":S(answer,"stopReason")=="end_turn"?"":client+" 回复未完整结束";
        if(Ag&&!denied)warning=agNote!=""?agNote:S(answer,"stopReason")=="end_turn"?"":AgyStop(S(answer,"stopReason"));
        using var close=CancellationTokenSource.CreateLinkedTokenSource(token);
        close.CancelAfter(2000);
        try{await Call("session/close",new{sessionId=session},close.Token);}catch(Exception){}
        string actualModel=model,actualLevel=effort;
        if(config.ValueKind==JsonValueKind.Object&&config.TryGetProperty("configOptions",out var options)&&options.ValueKind==JsonValueKind.Array){
            foreach(var option in options.EnumerateArray()){
                var value=S(option,"currentValue");
                switch(S(option,"id")){
                    case "model":actualModel=client=="DSH"?AgentJobs.DshCode(value):value;break;
                    case "reasoning_effort":case "thought_level":actualLevel=value;break;
                }
            }
        }
        if(Ag){
            actualModel=agModel;actualLevel=agEffort;
            if(warning==""&&((model!=""&&model!=actualModel)||(effort!=""&&effort!=actualLevel)))warning="反重力已在本轮调整模型或思考程度，已记录实际选项";
        }
        return new(session,message,warning,AgentJobs.SupportedModel(actualModel)?actualModel:"",AgentJobs.SupportedModel(actualLevel)?actualLevel:"");
    }
}
