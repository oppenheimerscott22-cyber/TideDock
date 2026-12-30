using System.Diagnostics;
using System.Text.Json;

internal static class AgentClients {
    // Transport identity is returned with the model catalogue, checked at
    // submit and echoed on every event. It is not a URL or an app launch id.
    internal static string Engine(string id)=>id switch{
        "codex"=>"codex-app-server", "dsh"=>"dsh-acp", "agy"=>"antigravity-acp",
        "buddycn"=>"workbuddy-cn-sdk", "buddyglobal"=>"workbuddy-global-sdk",
        "claude"=>"claude-code-sdk", "copilot"=>"github-copilot-cli",
        "mimo"=>"mimo-code", "opencode"=>"opencode", "zcode"=>"zcode-cli",
        "qwen"=>"ollama-qwen", "mini"=>"ollama-mini", "pi"=>"pi-cli","openclaw"=>"openclaw-cli",
        _=>""
    };
    internal static bool Matches(string agent,string engine)=>Engine(agent) is {Length:>0} expected&&(engine==""||engine==expected);
    internal static bool Buddy(string agent)=>agent is "buddycn" or "buddyglobal";
    internal static bool Sdk(string agent)=>Buddy(agent)||agent=="claude";
    internal static string Node()=>LocalApps.Find("node",@"nodejs\node.exe");
    internal static string Mimo(){
        var path=LocalApps.Find("mimo",@"MiMoCode\mimo.exe");
        return path!=""?path:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".mimocode","bin","mimo.exe");
    }
    internal static string Script(string agent){
        try{
            if(agent=="dsh")return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"npm\node_modules\@deepseek-ai\dsh\lib\bin.js");
            if(agent is "pi" or "openclaw"){
                string package=agent=="pi"?@"@mariozechner\pi-coding-agent\dist\cli.js":@"openclaw\openclaw.mjs";
                return LocalApps.Find(agent+"-entry",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"npm\node_modules",package));
            }
            if(!AgentDiscovery.TryDesktop(agent,out var target))return "";
            string dir=Path.GetDirectoryName(target.File)!;
            if(agent=="zcode")return Path.Combine(dir,@"resources\glm\zcode.cjs");
            if(!Buddy(agent))return "";
            string name=agent=="buddycn"?"WorkBuddy":"WorkBuddyAI";
            if(!string.Equals(Path.GetFileNameWithoutExtension(target.File),name,StringComparison.OrdinalIgnoreCase))return "";
            var versions=new DirectoryInfo(Path.Combine(dir,"versions"));
            if(!versions.Exists||versions.Attributes.HasFlag(FileAttributes.ReparsePoint))return "";
            foreach(var version in versions.EnumerateDirectories().Where(d=>Version.TryParse(d.Name,out _)&&!d.Attributes.HasFlag(FileAttributes.ReparsePoint)).OrderByDescending(d=>Version.Parse(d.Name))){
                string cli=Path.Combine(version.FullName,@"resources\app.asar.unpacked\cli");
                if(!File.Exists(Path.Combine(cli,@"dist\codebuddy-lite-wb.mjs")))continue;
                string script=Path.Combine(cli,@"bin\codebuddy");
                if(File.Exists(script))return script;
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return "";
    }
    internal static void Configure(ProcessStartInfo info,string agent){
        Region(info,agent);
        if(agent=="opencode"&&Path.GetFileName(Path.GetDirectoryName(info.FileName))=="bin")
            foreach(string k in new[]{"DATA","CONFIG","CACHE","STATE"}){
                var dir=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(info.FileName)!,"..",k.ToLowerInvariant()));
                if(Directory.Exists(dir))info.Environment["XDG_"+k+"_HOME"]=dir;
            }
        // Honor the current user's enabled loopback system proxy for CLI processes
        // that don't read Windows Internet Settings. Never set a machine-wide proxy.
        if(!OperatingSystem.IsWindows()||agent is "qwen" or "mini"||info.Environment.ContainsKey("HTTPS_PROXY")||info.Environment.ContainsKey("ALL_PROXY"))return;
        try{
            using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if(key?.GetValue("ProxyEnable") is not 1||key.GetValue("ProxyServer") is not string ep||
              !System.Net.IPEndPoint.TryParse(ep,out var addr)||!System.Net.IPAddress.IsLoopback(addr.Address)||addr.Port<1||
              !System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p=>p.Port==addr.Port))return;
            info.Environment["HTTPS_PROXY"]="http://"+addr;
            info.Environment.TryAdd("HTTP_PROXY","http://"+addr);
            info.Environment.TryGetValue("NO_PROXY",out var bypass);
            info.Environment["NO_PROXY"]=string.Join(",",new[]{bypass,"localhost","127.0.0.1","::1"}.Where(x=>!string.IsNullOrEmpty(x)));
            if(AgentClients.Buddy(agent)||agent=="zcode")info.Environment.TryAdd("NODE_USE_ENV_PROXY","1");
        }catch(Exception){/* the client's default network path is still usable */}
    }
    internal static void Region(ProcessStartInfo info,string agent){
        if(!Buddy(agent))return;
        var env=info.Environment;
        // Desktop editions must never inherit an API endpoint or key from another client.
        // Windows environment names are case insensitive. Do not retain a
        // mixed-case proxy endpoint or authentication setting across editions.
        const StringComparison ci=StringComparison.OrdinalIgnoreCase;
        foreach(var k in env.Keys.Where(k=>k.StartsWith("CODEBUDDY_",ci)||k.StartsWith("WORKBUDDY_",ci)||
            k.EndsWith("_API_KEY",ci)||k.EndsWith("_AUTH_TOKEN",ci)||
            k.Equals("ANTHROPIC_BASE_URL",ci)||k.Equals("OPENAI_BASE_URL",ci)||k.Equals("OPENAI_API_BASE",ci)).ToArray())env.Remove(k);
        string dir=agent=="buddycn"?".workbuddy":".workbuddy-ai";
        env["WORKBUDDY_CONFIG_DIR"]=env["CODEBUDDY_CONFIG_DIR"]=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),dir);
        env["CODEBUDDY_FORCE_LITE_WB_BUNDLE"]="1";
        env["CODEBUDDY_HOST"]="workbuddy-desktop";
        env["CODEBUDDY_INTERNET_ENVIRONMENT"]=agent=="buddycn"?"internal":"public";
    }
    internal static string[] Stream(string agent,string js,string native,string model)=>[
        ..Buddy(agent)?new[]{js}:Array.Empty<string>(),
        "--print","--input-format","stream-json","--output-format","stream-json","--verbose","--permission-mode","plan","--include-partial-messages",..agent=="claude"?new[]{"--permission-prompt-tool","stdio"}:Array.Empty<string>(),
        ..native!=""?new[]{"--resume",native}:Array.Empty<string>(),..model!=""?new[]{"--model",model}:Array.Empty<string>()];
}

// Claude-compatible SDK, including WorkBuddy's two separately installed bundles.
// Only the public assistant text and the selected AskUserQuestion answers are transported.
internal sealed class AgentStream(TextReader input,TextWriter output,Action<string,string,string> pulse,Func<AgentQuestions,Task<Dictionary<string,string>>> ask, string name,string selectedModel="",Func<string,Task<bool>>? approve=null,string projectRoot="",bool requireBuddyHistory=false){
    static string S(JsonElement e,string k)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    async Task Send(object data){
        await output.WriteLineAsync(JsonSerializer.Serialize(data));
        await output.FlushAsync();
    }
    internal static AgentQuestions? Form(JsonElement args){
        if(args.ValueKind!=JsonValueKind.Object||!args.TryGetProperty("questions",out var list)||list.ValueKind!=JsonValueKind.Array||list.GetArrayLength() is <1 or >12)return null;
        var fields=new List<object>();
        foreach(var q in list.EnumerateArray()){
            string title=S(q,"question");
            if(title.Length==0||title.Length>1000||q.TryGetProperty("isSecret",out var secret)&&secret.ValueKind!=JsonValueKind.False)return null;
            fields.Add(new{id="q"+fields.Count,question=title,options=q.TryGetProperty("options",out var choices)?(object)choices:Array.Empty<object>()});
        }
        return AgentQuestions.Parse(JsonSerializer.SerializeToElement(fields));
    }
    internal async Task<AgentAcp.Reply> Execute(string prompt,string native,CancellationToken token,string image=""){
        object content=prompt;
        if(image.Length>0){
            if(!AgentFiles.Valid("claude",image))throw new AgentAcp.Problem("图片格式不正确，未发送");
            var media=image[5..image.IndexOf(';')];
            content=new object[]{new{type="image",source=new{type="base64",media_type=media,data=image[(image.IndexOf(',')+1)..]}},new{type="text",text=prompt}};
        }
        string session="",answer="",modelName="",confirmedEffort="";bool denied=false;
        bool buddy=name.StartsWith("WorkBuddy",StringComparison.Ordinal)||AgentClients.Buddy(name);
        bool restoring=buddy&&native!="";
        if(restoring&&(!Guid.TryParseExact(native,"D",out var prior)||prior==Guid.Empty))
            throw new AgentAcp.Problem(name+" 原会话标识无效，未发送。");
        bool fresh=false;
        string pendingText="";
        var controls=new HashSet<string>(StringComparer.Ordinal);
        string Explain(JsonElement error,string fallback){
            var reason=buddy?AgentBuddy.Issue(error):AgentOutput.Classify(error.GetRawText());
            if(reason=="")return fallback;
            return buddy?AgentBuddy.Explain(reason,modelName==""?selectedModel:modelName):reason;
        }
        var delta=new System.Text.StringBuilder();
        long update=0;
        await Send(new{type="control_request",request_id="init-0",request=new{subtype="initialize",hooks=new{}}});
        bool sent=false;
        string? buffered=null;
        while((buffered??await input.ReadLineAsync(token)) is {} line){
            buffered=null;
            if(line.Length>8_000_000)throw new AgentAcp.Problem(name+" 返回内容过长");
            if(!line.StartsWith('{'))continue;
            using var doc=JsonDocument.Parse(line);
            var e=doc.RootElement;
            if(e.ValueKind!=JsonValueKind.Object)continue;
            string type=S(e,"type");
            // Bind before any question/approval callback, including the first response.
            // Some versions place session_id only on the request or nested init.
            if(buddy){
                if(!AgentBuddy.Frame(e,type,native,ref session))continue;
            }else if(e.TryGetProperty("isReplay",out var old)&&old.ValueKind==JsonValueKind.True||
                     e.TryGetProperty("is_replay",out var replay)&&replay.ValueKind==JsonValueKind.True)continue;
            bool assistantError=type=="assistant"&&(
                e.TryGetProperty("error",out var failure)&&failure.ValueKind is not (JsonValueKind.False or JsonValueKind.Null)||
                e.TryGetProperty("isApiErrorMessage",out var apiError)&&apiError.ValueKind==JsonValueKind.True);
            if(restoring&&sent){
                // --resume may stream unmarked history, including previous API
                // failures. A matching user prompt is not a turn boundary: two
                // legitimate consecutive prompts can be byte-for-byte identical.
                if(type=="user")pendingText="";
                if(type=="stream_event"||type=="control_request"||type=="tool_progress"){
                    fresh=true;pendingText="";
                }else if(type=="system"&&S(e,"subtype")=="init"){
                    pendingText="";
                }
                if(!fresh&&(type is "error" or "result"||assistantError)){
                    // Some CLI builds don't label the last replayed error/result.
                    // Drain adjacent replay frames without waiting for process EOF
                    // (the SDK keeps stdin open). Time is never proof of a reply:
                    // the caller still has to verify a new on-disk turn.
                    using var read=CancellationTokenSource.CreateLinkedTokenSource(token);
                    read.CancelAfter(300);
                    try{
                        while(await input.ReadLineAsync(read.Token) is {} next){
                            read.Token.ThrowIfCancellationRequested();
                            if(next.Length>8_000_000)throw new AgentAcp.Problem(name+" 返回内容过长");
                            if(!next.StartsWith('{'))continue;
                            using var test=JsonDocument.Parse(next);
                            var root=test.RootElement;
                            string kind=S(root,"type"),probe=session;
                            if(kind is not ("user" or "assistant" or "stream_event" or "control_request" or "tool_progress" or "error" or "result")&&
                               !(kind=="system"&&S(root,"subtype")=="init"))continue;
                            if(!AgentBuddy.Frame(root,kind,native,ref probe))continue;
                            buffered=next;
                            break;
                        }
                    }
                    catch(OperationCanceledException)when(!token.IsCancellationRequested){}
                    token.ThrowIfCancellationRequested();
                    if(buffered!=null){pendingText="";continue;}
                }
            }
            if(type=="error"){
                if(line.Contains("No conversation",StringComparison.OrdinalIgnoreCase)||
                   line.Contains("session not found",StringComparison.OrdinalIgnoreCase))
                    throw new AgentAcp.Problem(name+" 在原项目中找不到这条会话。已停止，未另建会话。");
                string issue=Explain(e,"客户端返回错误，已停止，未自动重发");
                if(!e.TryGetProperty("retryable",out var retry)||retry.ValueKind!=JsonValueKind.True||
                   issue.Contains("计费状态")||issue.Contains("使用权限")||
                   issue.Contains("余额不足")||issue.Contains("授权未通过")||issue.Contains("未通过授权")||issue.Contains("登录")||
                   buddy&&(issue.Contains("额度受限")||issue.Contains("思考程度")||issue.Contains("上下文")||issue.Contains("不再提供")))
                    throw new AgentAcp.Problem(name+" · "+issue);
                pulse("","客户端正在重试连接","");continue;
            }
            if(type=="control_response"&&!sent&&e.TryGetProperty("response",out var init)&&S(init,"request_id")=="init-0"){
                if(S(init,"subtype")!="success")throw new AgentAcp.Problem(name+" · "+Explain(init,"初始化未完成，请检查电脑端状态。"));
                if(init.TryGetProperty("response",out var fields))modelName=S(fields,"currentModelId");
                // During --resume the bound model may not be offered for new
                // chats. Only an unambiguous active selection can authorize it.
                if(selectedModel!=""&&(modelName!=selectedModel||
                   buddy&&fields.EnumerateObject().Count(f=>f.NameEquals("currentModelId"))!=1))
                    throw new AgentAcp.Problem(name+" 未确认所选模型，未发送。请刷新模型列表。");
                token.ThrowIfCancellationRequested();
                pulse("",!buddy||session!=""?"电脑已确认会话，正在发送":
                    restoring?"客户端已就绪，正在续接原会话":"客户端已就绪，正在发送","");
                await Send(new{type="user",message=new{role="user",content},parent_tool_use_id=(string?)null,session_id=native});
                sent=true;continue;
            }
            if(type=="control_request"&&e.TryGetProperty("request",out var request)){
                object result=new{behavior="deny",message="此操作未获授权"};
                bool allowed=false;
                string cid=S(e,"request_id");
                bool eligible=sent&&(!buddy||cid.Length is >0 and <=256&&controls.Count<1024&&controls.Add(cid))&&S(request,"subtype")=="can_use_tool";
                if(eligible&&S(request,"tool_name")=="AskUserQuestion"&&request.TryGetProperty("input",out var args)&&Form(args) is {} form){
                    var values=await ask(form);
                    if(values.Count==form.Fields.Length&&form.Fields.All(f=>values.ContainsKey(f.Id))&&form.Fields.Select(f=>f.Question).Distinct().Count()==form.Fields.Length){
                        var answers=form.Fields.ToDictionary(f=>f.Question,f=>values[f.Id]);
                        result=new{behavior="allow",updatedInput=new{questions=args.GetProperty("questions"),answers}};
                        allowed=true;
                    }
                }else if(buddy&&eligible&&approve!=null&&session!=""&&AgentBuddy.ReadRequest(request,projectRoot) is {} question){
                    if(await approve(question)&&!token.IsCancellationRequested&&AgentBuddy.ReadRequest(request,projectRoot)==question){
                        allowed=true;
                        result=new{behavior="allow",updatedInput=request.GetProperty("input")};
                    }
                }
                token.ThrowIfCancellationRequested();
                if(!allowed)denied=true;
                await Send(new{type="control_response",response=new{subtype="success",request_id=cid,response=result}});
                continue;
            }
            if(!sent)continue;
            if(buddy){
                if(AgentBuddy.Progress(e) is {Length:>0} stage)pulse(answer,stage,"");
                if(type=="result"&&AgentBuddy.Effort(e) is {Length:>0} actual)confirmedEffort=actual;
            }
            if(type=="user"){answer="";delta.Clear();}
            // WorkBuddy already checked both documented ID fields above.
            if(!buddy&&Guid.TryParseExact(S(e,"session_id"),"D",out var id)){
                if((session!=""&&session!=id.ToString())||(native!=""&&native!=id.ToString()))throw new AgentAcp.Problem(name+" 会话标识不一致");
                session=id.ToString();
            }
            if(type=="stream_event"&&e.TryGetProperty("event",out var part)){
                if(S(part,"type")=="message_start")delta.Clear();
                if(S(part,"type")=="content_block_delta"&&part.TryGetProperty("delta",out var chunk)){
                    var kind=S(chunk,"type");
                    if(kind=="text_delta"&&delta.Length<180000)delta.Append(S(chunk,"text"));
                    if(Environment.TickCount64-update>100){
                        if(kind=="thinking_delta")pulse(answer,"正在思考","");
                        if(kind=="text_delta"&&delta.Length!=0)pulse(delta.ToString(),name+" 正在回复","");
                        update=Environment.TickCount64;
                    }
                }
            }
            if(assistantError)throw new AgentAcp.Problem(name+" · "+Explain(e,"客户端返回错误，未重发。"));
            if(type=="assistant"&&e.TryGetProperty("message",out var msg)&&msg.ValueKind==JsonValueKind.Object&&msg.TryGetProperty("content",out var c)&&c.ValueKind==JsonValueKind.Array){
                var visible=string.Join("\n",c.EnumerateArray().Where(t=>S(t,"type")=="text").Select(t=>S(t,"text")));
                // The headless client replays old assistant snapshots after --resume.
                // Only current streaming deltas and the final receipt belong in this turn.
                if(restoring){
                    // A replayed assistant snapshot can never replace a fresh
                    // stream or reach the progress UI. This candidate may only
                    // be used with a matching append in the original log.
                    if(visible.Length>0)pendingText=visible[..Math.Min(180000,visible.Length)];
                    if(!fresh)continue;
                }else if(visible.Length>0){
                    answer=visible[..Math.Min(180000,visible.Length)];pulse(answer,name+" 正在回复","");
                }
                if(c.EnumerateArray().Any(t=>S(t,"type")=="tool_use"))pulse(answer,"正在请求工具","");
                else if(visible.Length==0&&c.EnumerateArray().Any(t=>S(t,"type")=="thinking"))pulse(answer,"正在思考","");
            }
            if(type=="result"){
                if((e.TryGetProperty("is_error",out var error)&&error.ValueKind==JsonValueKind.True)||S(e,"subtype").StartsWith("error")){
                    throw new AgentAcp.Problem(name+" · "+Explain(e,"未完成本轮，请检查所选模型与账号状态"));
                }
                if(S(e,"result") is {Length:>0} text)answer=text[..Math.Min(180000,text.Length)];
                else if(restoring)answer=delta.Length>0?delta.ToString():requireBuddyHistory?pendingText:"";
                // A missing session id is not a claim that the client resumed.
                // A live caller with a verified pre-send boundary must confirm
                // the new user/assistant pair before publishing this candidate.
                if(restoring&&requireBuddyHistory&&session=="")session=native;
                if(answer==""||session=="")throw new AgentAcp.Problem(name+" 未返回完整会话，未切换其他智能体");
                return new(session,answer,denied?"部分操作未授权":"",AgentJobs.SupportedModel(modelName)?modelName:"",confirmedEffort);
            }
        }
        throw new AgentAcp.Problem(name+" 会话已退出，请检查对应客户端和登录状态");
    }
}
