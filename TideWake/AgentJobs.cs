using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using TidePanel;
internal static partial class AgentJobs {
    static readonly object gate=new();
#if TIDE_ISOLATED_CHECK
    static readonly string Home=Path.Combine(CheckPaths.Root,"isolated-task-host");
    static readonly string ProfileRoot=Path.Combine(Home,"fixture-profile");
#else
    static readonly string ProfileRoot=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#if TIDE_LIVE_CHECK
    // This switch is defined only by the isolated, explicit console smoke runner.
    static readonly string Home=Directory.CreateTempSubdirectory("TideAgentLive-").FullName;
#else
    static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake");
#endif
#endif
    internal static readonly AgentLedger Ledger=new(Path.Combine(Home,"AgentActivity"));
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="MessageBoxTimeoutW",ExactSpelling=true)]
    static extern int Ask(IntPtr owner,string body,string title,uint style,ushort lang,uint timeout);
    static readonly Dictionary<string,string> Labels=new(){
        ["codex"]="Codex（只读）",["dsh"]="DSH",["agy"]="Antigravity",["opencode"]="OpenCode",
        ["copilot"]="GitHub Copilot",["claude"]="Claude Code",["qwen"]="Ollama · Qwen3 8B",["mini"]="Ollama · Qwen3 1.7B",
        ["buddycn"]="WorkBuddy 国内版",["buddyglobal"]="WorkBuddy 国际版",["mimo"]="MiMo Code",["zcode"]="ZCode",["pi"]="Pi",["openclaw"]="OpenClaw"
    };
    internal static bool Trusted(string id)=>AgentAccess.Current(Path.Combine(Home,"Link"),id).Trusted;
    internal static bool Known(string agent)=>Labels.ContainsKey(agent);
    internal static async Task Handle(HttpContext ctx,string owner,DateTime epoch,Func<bool> live,Func<bool> sync){
        var r=ctx.Request;var res=ctx.Response;
        string rid=r.Query["request"].ToString(),agent=r.Query["agent"].ToString();
        // A receipt probe can never fall through to the mutation handlers.
        if(r.Query.ContainsKey("resume")&&r.Method!="GET"){res.StatusCode=400;return;}
        if(r.Query.ContainsKey("steer")||r.Query.ContainsKey("steerTurn")){
            await Supplement(ctx,owner,epoch.Ticks,live);return;
        }
        if(r.Query.ContainsKey("window")){
            // Retired clients must not start window sharing or fall through to a dialogue POST.
            res.StatusCode=410;return;
        }
        if(r.Query.ContainsKey("desktop")){
            await AgentDesktop.Handle(ctx,agent,()=>live()&&Trusted(owner));return;
        }
        if(rid!=""&&!AgentLedger.Valid(rid)){res.StatusCode=400;return;}
        if(r.Query["bar"]=="1"){await Bar(ctx,owner,live);return;}
        if(r.Method=="GET"){await Query(ctx,owner,epoch,live,rid);return;}
        if(r.Method=="POST"&&r.Query.ContainsKey("answer")){await Respond(ctx,rid,owner,epoch.Ticks,live);return;}
        if(r.Method=="POST"&&r.Query["open"]=="1"&&Known(agent)){
            if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
            if(agent=="dsh"){res.StatusCode=409;return;}
            AutoOpen(agent);res.StatusCode=204;return;
        }
        if(r.Method=="POST"&&(r.Query["cancel"]=="1"||r.Query.ContainsKey("approve"))){
            lock(gate){
                var slot=For(rid);
                if(slot==null||!slot.Key.Matches(owner,epoch.Ticks,r.Query)||!live()||!slot.Row.Busy){res.StatusCode=409;return;}
                if(r.Query["cancel"]=="1")slot.Stop.Cancel();
                else if(!Trusted(owner)||!Choose(rid,r.Query["approve"].ToString(),r.Query["allow"]=="1")){res.StatusCode=409;return;}
            }
            res.StatusCode=202;return;
        }
        var thread=r.Query["thread"].ToString();var origin=r.Query["origin"].ToString();
        if(r.Method!="POST"||!Known(agent)||!AgentClients.Matches(agent,r.Query["engine"].ToString())||r.ContentLength is not (>0 and <=12582912)||
           rid!=""&&!AgentLedger.Valid(thread)||rid==""&&(thread!=""||origin!="")||
           origin!=""&&((agent is not ("codex" or "dsh")&&!AgentSources.Supports(agent))||origin!=thread)){res.StatusCode=400;return;}
        using var rd=new StreamReader(r.Body,new UTF8Encoding(false,true),false);
        string prompt;string filename="",image="";
        try{
            prompt=(await rd.ReadToEndAsync()).Replace("\r\n","\n").Trim();
            if(r.Query["envelope"]=="1"){
                using var doc=JsonDocument.Parse(prompt);
                prompt=doc.RootElement.GetProperty("text").GetString()?.Trim()??"";
                filename=doc.RootElement.GetProperty("name").GetString()??"";
                image=doc.RootElement.GetProperty("image").GetString()??"";
                if(!Regex.IsMatch(filename,@"\A[\p{L}\p{N}._ ()-]{1,120}\z")||!AgentFiles.Valid(agent,image)){res.StatusCode=400;return;}
            }
        }catch(Exception e)when(e is DecoderFallbackException or JsonException or InvalidOperationException or KeyNotFoundException){res.StatusCode=400;return;}
        if(!ValidPrompt(prompt)){res.StatusCode=400;return;}
        bool preapproved=Trusted(owner);
        if(!preapproved&&prompt.Length>700){res.StatusCode=413;return;}
        if(rid==""){rid=AgentLedger.NewId();thread=AgentLedger.NewId();}
        var model=r.Query["model"].ToString();var effort=r.Query["effort"].ToString();var project=r.Query["project"].ToString();
        if(!ValidSelection(agent,model,effort)||project!=""&&(!preapproved||Project(owner)?.Key!=project)){res.StatusCode=400;return;}
        bool existing=r.Query["existing"]=="1";
        var row=new PhoneJob(owner,epoch.Ticks,rid,thread,agent,prompt,origin,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),Project:project,Model:model,Effort:effort,FileName:filename,Existing:existing);
        res.StatusCode=Start(row,live,sync,preapproved,image);
    }
    internal static bool ValidPrompt(string text)=>text.Length is >0 and <=32768&&!Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}-[\n\t\u200d]]");
    static string Copilot(string local){
        var dir=Path.Combine(local,@"github-copilot-sdk\cli");
        var found=LocalApps.Find("copilot-cli",@"GitHub Copilot CLI\copilot.exe");
        if(found!="")return found;
        return Directory.Exists(dir)?new DirectoryInfo(dir).EnumerateDirectories().Where(x=>!x.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(x=>x.LastWriteTimeUtc).Select(x=>Path.Combine(x.FullName,"copilot.exe")).FirstOrDefault(File.Exists)??"":"";
    }
    internal static string ClientPath(string agent){
#if TIDE_ISOLATED_CHECK
        if(CheckPaths.Scripted)return agent=="codex"?Path.Combine(AppContext.BaseDirectory,"TideLinkCheck.exe"):"";
#endif
        var root=Environment.GetEnvironmentVariable("TIDE_CODEX_ROOT")??"";
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return agent switch{
            "codex"=>AgentDiscovery.Codex(root),
            "dsh" or "buddycn" or "buddyglobal" or "zcode" or "pi" or "openclaw"=>AgentClients.Node(),
            "mimo"=>AgentClients.Mimo(),
            "opencode"=>LocalApps.Find("opencode",@"OpenCode\bin\opencode2.exe",@"OpenCode\opencode.exe"),
            "agy"=>LocalApps.Find("agy",@"Antigravity\bin\agy.exe",@"Antigravity\agy.exe"),
            "copilot"=>Copilot(local),
            "claude"=>LocalApps.Find("claude-cli",@"Cherry Studio\resources\app.asar.unpacked\node_modules\@anthropic-ai\claude-agent-sdk-win32-x64\claude.exe"),
            "qwen" or "mini"=>LocalApps.Find("ollama",@"Ollama\ollama.exe"),
            _=>""
        };
    }
    internal static string[] Args(string agent,string task,string js,string native,bool mxc)=>agent switch{
        "codex"=>["app-server","-c","features.default_mode_request_user_input=true",..mxc?new[]{"--enable","prefer_mxc"}:Array.Empty<string>()],
        "dsh"=>[js,"--profile","acp"],
        "agy"=>["--mode","plan","--disable-slash-commands","acp"],
        "opencode" or "mimo"=>["run","--agent","plan","--format","json",..native!=""?new[]{"--session",native}:Array.Empty<string>(),task],
        "claude" or "buddycn" or "buddyglobal"=>AgentClients.Stream(agent,js,native,""),
        "zcode"=>[js,"--mode","plan","--json",..native!=""?new[]{"--resume",native}:Array.Empty<string>(),"--prompt",task],
        "pi"=>[js,"--mode","json","--no-tools","--no-extensions","--no-session","-p",task],
        "openclaw"=>[js,"agent","--session-id",native,"--message",task,"--json"],
        "copilot"=>["--plan","--output-format","json",..native!=""?new[]{"--resume="+native}:Array.Empty<string>(),"--prompt",task],
        "mini" or "qwen"=>["run",agent=="mini"?"qwen3:1.7b":"qwen3:8b","--hidethinking"],
        _=>throw new ArgumentException()
    };
    static async Task Run(PhoneJob j,Func<bool> live,Func<bool> sync,bool trusted,CancellationToken token,string image){
        string agent=j.Agent,label=Labels[agent];
        bool linked=j.Origin!="";
        bool Active()=>live()&&(!trusted||j.FromPc||Trusted(j.Owner))&&(!linked||sync()&&(!AgentSources.Supports(agent)||AgentSources.Enabled(j.Owner)))&&(j.Project==""||Project(j.Owner)?.Key==j.Project);
        bool Stopped()=>token.IsCancellationRequested||Ledger.Cancelled(j.Request);
        void Set(string status,string answer="",string detail=""){
            j=j with{Status=status,Answer=answer,Detail=detail};
            if(!j.Busy)j=j with{Stamp=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()};
            Report(j);
        }
        AgentCodex.DesktopAccess? queueAccess=null;
        string aliasKey="";
        bool FullAccess()=>trusted&&(linked||aliasKey!=""&&sync())&&j.Project==""&&j.Agent=="codex"&&j.Existing&&
            Active()&&AgentAccess.Native(Path.Combine(Home,"Link"),j.Owner,j.Epoch);
        void Abort(){
            if(queueAccess is {Submitted:true} q){
                Set(q.Removed?"cancelled":"unknown",q.PendingText);return;
            }
            Set(Stopped()?"cancelled":"declined",Stopped()?"已停止任务":"电脑未确认、授权已结束或设备已断开");
        }
        try{
            if(!Active()||Stopped()){Abort();return;}
            var home=ProfileRoot;
            bool desktop=sync()&&(agent is "codex" or "dsh"||AgentSources.Supports(agent)&&AgentSources.Enabled(j.Owner));
            if(desktop&&agent=="agy"&&linked&&AgentAgyApp.Running()&&
               AgentAgyApp.Index(home).FirstOrDefault(e=>e.Key==j.Origin) is {} appEntry){
                bool Permitted()=>trusted&&Active()&&!Stopped()&&AgentAccess.Native(Path.Combine(Home,"Link"),j.Owner,j.Epoch);
                if(!Permitted()){Set("declined","手机没有跟随电脑原会话的授权，未发送。");return;}
                if(Ledger.All(j.Owner,agent).Any(r=>r.Thread==j.Thread&&r.Native!=""&&r.Native!=appEntry.Id)){
                    Set("failed","电脑 App 原会话编号不匹配，未发送。");return;
                }
                var requested=j.Model!=""||j.Effort!="";
                var chooser=requested?await AgentAppPicker.Read(appEntry,token,true):null;
                var wire=requested?chooser!.Select(j.Model,j.Effort):"";
                if(wire==null){Set("failed","反重力原会话的模型或档位已变化，请刷新后重选。未发送。");return;}
                var response=await AgentAgyApp.Continue(appEntry,j,image,Permitted,phase=>Set("running","",phase),token,wire);
                if(response.State=="done"){
                    string? actual=await AgentAgyApp.Current(appEntry,token);
                    if(!Permitted()){Set("unknown","授权已更改，请在电脑确认本轮结果。未重发。");return;}
                    var verified=AgentAppPicker.Build(actual,chooser?.Items??[]);
                    j=j with{Native=appEntry.Id,AppliedModel=verified.Bound,AppliedEffort=verified.Effort};
                    if(requested&&wire!=actual){
                        Set("partial",response.Text,"电脑原会话已回复，实际模型或档位未与选择匹配。请刷新，未重发。");return;
                    }
                }
                Set(response.State,response.Text,"反重力 · 桌面 App 原会话");
                return;
            }
            if(desktop&&agent=="agy"&&(linked||j.Existing)){
                await AgentArchive.Warm(token);
                if(AgentArchive.Unavailable){Set("failed","反重力暂未返回电脑会话。请稍后刷新，未发送、未另开会话。");return;}
            }
            var routes=new AgentRoutes(home,agent,desktop);
            if(AgentSources.BuddyUnavailable(routes.Extra)&&(linked||j.Existing)){
                Set("failed","WorkBuddy 原会话目录暂不可用，请稍后刷新。消息未发送，也没有另建会话。");return;
            }
            var prev=routes.Project(Ledger.All(j.Owner,agent).Where(x=>x.Request!=j.Request)).Where(x=>x.Thread==j.Thread).ToArray();
            string native=prev.LastOrDefault(x=>x.Native!="")?.Native??"";
            string source=routes.Source(j,prev);
            linked=source!="";
            if(!routes.CanContinue(j,source,native,prev)){
                Set("failed","没有找到匹配的原会话。请刷新电脑会话列表；消息未发送，也没有另建会话。");return;
            }
            if(!Active()||!trusted&&Ask(IntPtr.Zero,$"手机请求 {label} 执行一次任务，并将回答发回手机。\n{(linked?"将续接电脑会话。":"")}请核对下方完整内容。两分钟未确认将取消。\n\n「{j.Prompt}」\n\n仅同意这一次？","潮汐互联 · 电脑任务确认",0x40000|0x100|0x30|4,0,120000)!=6||!Active()||Stopped()){Abort();return;}
            Set("starting");
            if(!j.FromPc&&agent is "mini" or "qwen")AutoOpen(agent);
            if(agent is "qwen" or "mini"&&!await AgentDiscovery.LocalAvailable(agent,j.Model,token)){
                Set("failed","尚未确认本机已安装所选 Qwen 模型。未发送、未下载，请检查 Ollama 后刷新模型列表。");
                return;
            }
            if(Stopped()||!Active()){Abort();return;}
            if(linked&&AgentClients.Buddy(agent)&&routes.Extra.FirstOrDefault(x=>x.Key==source) is {BuddyDesktop:true} buddyTask){
                bool Permitted()=>trusted&&Active()&&!Stopped()&&AgentAccess.Native(Path.Combine(Home,"Link"),j.Owner,j.Epoch);
                if(!Permitted()){Set("declined","请在这台电脑授权跟随原会话。未发送。");return;}
                if(!j.Existing||j.Thread!=buddyTask.Key||j.Origin!=buddyTask.Key||j.Project!=""||image!=""||
                   prev.Any(x=>x.Native!=""&&x.Native!=buddyTask.Id)){
                    Set("failed","请直接打开对应版本的电脑原任务，沿用原项目并发送文字。未新建任务。");return;
                }
                var outcome=await AgentBuddyDesktop.Continue(home,buddyTask,j,Permitted,phase=>Set("running","",phase),token);
                if(outcome.Status is "done" or "partial")j=j with{Native=buddyTask.Id,AppliedModel=outcome.Model,AppliedEffort=outcome.Effort};
                Set(outcome.Status,outcome.Answer,outcome.Detail);
                return;
            }
            var workspace=j.Project==""?null:Project(j.Owner);
            if(j.Project!=""&&workspace?.Key!=j.Project){Abort();return;}
            bool codex=agent=="codex";
            var cwd=Path.Combine(Home,"Tasks");
            Directory.CreateDirectory(cwd);
            if(workspace!=null)cwd=workspace.Root;
            var exe=ClientPath(agent);
            var js=AgentClients.Script(agent);
            bool script=agent is "dsh" or "buddycn" or "buddyglobal" or "pi" or "openclaw" or "zcode";
            if(!Path.IsPathFullyQualified(exe)||!File.Exists(exe)||script&&!File.Exists(js)){Set("failed","电脑端未找到 "+label+" 的对话组件，没有转发至其他智能体");return;}
            var info=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=cwd,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardInputEncoding=new UTF8Encoding(false),CreateNoWindow=true};
            // A resumed conversation must never fall through to creating a different native session.
            if(linked&&!sync()){Abort();return;}
            AgentSources.Entry? entry=null;
            if(linked&&AgentSources.Supports(agent)){
                if(!AgentSources.Enabled(j.Owner)){Abort();return;}
                entry=routes.Extra.FirstOrDefault(x=>x.Key==source);
                native=entry?.Id??"";
                if(entry!=null&&AgentAgyAppRecords.IsApp(entry)){
                    Set("failed","反重力桌面 App 需要原会话标识和电脑授权，未转给 CLI。");return;
                }
                if(native==""){Set("failed","这条会话暂时无法续接。消息没有转发，也没有另建会话。");return;}
                if(AgentClients.Buddy(agent)||agent=="agy"||agent is "opencode" or "mimo" or "zcode"){
                    var original=agent=="agy"?entry!.Path:AgentClients.Buddy(agent)?AgentBuddy.Workdir(entry!):entry!.Folder;
                    if(original==""||!AgentArchive.Local(original)){
                        Set("failed","原会话的电脑工作目录已移动或不可用。未发送，也没有另建会话。");return;
                    }
                    if(workspace!=null&&!AgentBuddy.Same(workspace.Root,original)){
                        Set("failed","所选项目与原会话不是同一目录。请取消项目选择或选择原项目。");return;
                    }
                    cwd=info.WorkingDirectory=original;
                }
            }
            if(codex&&(source!=""||native!="")){
                var target=source!=""?source:ConversationFeed.Hash(native);
                if(!linked&&routes.IsDesktop(target)&&AgentRoutes.BoundCodex(j,native,prev))aliasKey=target;
                var original=routes.Files?.Info.GetValueOrDefault(target);
                if(original?.Archived==true){Set("failed","Codex 原会话已归档，请先在电脑取消归档。消息未发送。");return;}
                var result=ConversationFeed.ResolveCodex(home,target,FullAccess());
                if(result=="busy"){Set("failed","该会话仍在电脑端执行，请等当前轮次结束");return;}
                if(result==""){Set("failed","未找到原会话，未擅自创建新会话");return;}
                if(original?.Cwd is {Length:>0} folder){
                    if(!AgentArchive.Local(folder)){
                        Set("failed","Codex 原工作目录已移动或不可用，未切换到其他目录。消息未发送。");return;
                    }
                    if(workspace!=null&&!AgentBuddy.Same(folder,workspace.Root)){
                        Set("failed","所选项目与 Codex 原会话目录不一致。请选回原项目或取消项目选择。消息未发送。");return;
                    }
                    cwd=info.WorkingDirectory=folder;
                }else if(workspace!=null){
                    Set("failed","暂时无法核对原会话的项目目录，未发送。请刷新后再试。");return;
                }
                native=result;
            }
            if(agent=="dsh"&&source!=""&&native==""){
                native=routes.Files?.ByNative.FirstOrDefault(x=>x.Value==source).Key??"";
                if(native==""){Set("failed","未找到可恢复的 DSH 会话，没有另建副本");return;}
            }
            if(agent=="openclaw"&&native=="")native=Guid.ParseExact(j.Thread,"N").ToString();
            AgentClients.Configure(info,agent);
            if(agent is "claude" or "copilot"){
                await Models(agent,token);
                if(NeedsLogin(agent)){Set("failed",label+" · 请先在电脑登录该智能体，再点刷新。消息未发送。");return;}
            }
            if(agent=="agy"&&native!=""){
                if(AgentAgyAppRecords.IsApp(native)){Set("failed",AgentAgyApp.Offline);return;}
                entry??=routes.Extra.FirstOrDefault(e=>e.Id==native);
                if(entry!=null&&source==""){
                    if(!AgentArchive.Local(entry.Path)||workspace!=null&&!AgentBuddy.Same(workspace.Root,entry.Path)){
                        Set("failed","原会话项目不可用或已变化。未发送。");return;
                    }
                    cwd=info.WorkingDirectory=entry.Path;
                }
            }
            var (effectiveModel,effectiveEffort)=ResumeSelection(j,native,prev,entry);
            bool followNative=false;
            // Validate an effort-only change against the imported model, not
            // against the account's default (the two often support different levels).
            var selectedSource=routes.Files?.Info.GetValueOrDefault(source!=""?source:routes.Key(native));
            string checkModel=codex&&effectiveModel==""&&selectedSource?.Model is {Length:>0} sessionModel&&SupportedModel(sessionModel)?sessionModel:"";
            if(AgentClients.Buddy(agent)&&native!=""&&effectiveModel==""){
                if(sync()&&AgentSources.Enabled(j.Owner)){
                    entry??=AgentSources.BuddyEntry(home,agent,native);
                    var bound=AgentSources.BuddySelection(entry);
                    effectiveModel=bound.Item1;
                    if(effectiveModel!=""&&effectiveEffort=="")effectiveEffort=bound.Item2;
                }
                if(effectiveModel=="")effectiveModel=prev.LastOrDefault(x=>x.Native==native&&x.Status=="done")?.AppliedModel??"";
            }
            if(agent=="opencode"&&effectiveModel==""&&effectiveEffort!=""){
                effectiveModel=entry?.Model??"";
                if(effectiveModel=="")effectiveModel=(await Models(agent,token)).FirstOrDefault(x=>x.Default)?.Id??"";
                if(effectiveModel==""){Set("failed","请先选择 OpenCode 模型，再指定思考程度。消息未发送。");return;}
            }
            if(effectiveModel!=""||effectiveEffort!=""){
                Set("starting","","正在核对电脑模型");
                var catalog=await Models(agent,token);
                followNative=FollowBuddyNative(j,entry,native,effectiveModel,effectiveEffort,catalog);
                if(!followNative&&!Listed(checkModel!=""?checkModel:effectiveModel,effectiveEffort,catalog)){
                    Set("failed",catalog.Length==0?"暂未从电脑取得模型列表，未发送。请检查连接后刷新。":"该模型或思考程度已不可用，未发送。请刷新电脑模型。");return;
                }
            }
            if(agent=="zcode"){
                var config=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(js)!,@"..\config\provider\zcode-builtin.json"));
                if(File.Exists(config))info.Environment["ZCODE_BUILTIN_PROVIDER_CONFIG_FILE"]=config;
            }
            // Native clients carry their own transcript. Never paste a second transcript,
            // or a phone-specific prefix, into the desktop user's actual question.
            string task=agent is "mini" or "qwen" or "pi"?AgentLedger.Context(prev,j.Prompt):j.Prompt;
            bool bundled=codex&&File.Exists(Path.Combine(Path.GetDirectoryName(exe)!,"codex-windows-sandbox-service.exe"));
            var args=Args(agent,task,js,native,bundled).ToList();
            if(AgentClients.Sdk(agent))args=AgentClients.Stream(agent,js,native,followNative?"":effectiveModel).ToList();
            // A history grant selects a conversation, not permission to use its project's tools.
            if(AgentClients.Buddy(agent)){
                args.AddRange(["--strict-mcp-config","--tools",workspace==null?"AskUserQuestion":"AskUserQuestion,Read","--setting-sources","user"]);
            }
            if(effectiveModel!=""&&agent is "opencode" or "mimo" or "copilot" or "pi"){
                var selected=agent=="opencode"&&effectiveEffort!=""?effectiveModel+"#"+effectiveEffort:effectiveModel;
                args.InsertRange(agent=="copilot"?0:1,["--model",selected]);
            }
            if(!followNative&&effectiveEffort!=""&&AgentClients.Sdk(agent))
                args.InsertRange(AgentClients.Buddy(agent)?1:0,["--effort",effectiveEffort]);
            if(j.Effort!=""){
                if(agent=="copilot")args.InsertRange(0,["--reasoning-effort",j.Effort]);
                if(agent=="mimo")args.InsertRange(1,["--variant",j.Effort]);
                if(agent=="pi")args.InsertRange(1,["--thinking",j.Effort]);
            }
            if(agent is "mini" or "qwen"&&j.Model!="")args[1]=j.Model;
            if(!codex&&agent!="dsh"&&agent!="mini"&&agent!="qwen"&&task.Length>28000){Set("failed","此智能体命令行单次内容过长，请缩短输入或附件");return;}
            foreach(string a in args)info.ArgumentList.Add(a);
            if(!Active()||Stopped()){Abort();return;}
            var buddyMark=AgentClients.Buddy(agent)&&native!=""&&sync()?AgentBuddy.Capture(home,agent,native,cwd,requireDesktop:entry is {BuddyDesktop:true}):null;
            bool resumedBuddy=AgentClients.Buddy(agent)&&native!="";
            if(resumedBuddy&&(buddyMark is not {Valid:true}||!sync()||!AgentSources.Enabled(j.Owner))){
                Set("failed",label+" · 未核对到原会话和工作目录。请刷新，消息未发送。");return;
            }
            if(resumedBuddy&&entry is {BuddyDesktop:true}){
                var latest=AgentSources.BuddyEntry(home,agent,native);
                if(latest is not {BuddyDesktop:true}||latest.Key!=entry.Key||!AgentBuddy.Same(entry.Folder,latest.Folder)||
                    j.Model==""&&(latest.Model!=entry.Model||j.Effort==""&&latest.Effort!=entry.Effort)){
                    Set("failed",label+" · 电脑上的原会话或模型已变化。请刷新后再发。");return;
                }
            }
            if(!Active()||Stopped()){Abort();return;}
            using var p=Process.Start(info)!;
            try{
                var transcript=new AgentOutput(agent);
                var errors=AgentOutput.Diagnostic(p.StandardError);
                void Pulse(string body,string step,string diff){
                    lock(gate){
                        if(!Active()||Stopped()||For(j.Request) is not {} slot||!slot.Accepts(j)||slot.Row.Challenge!=""||slot.Form!=null)return;
                        j=slot.Row with{Answer=body,Status="running",Detail=step,Diff=diff};Report(j,true);
                    }
                }
                if(agent is "dsh" or "agy"||codex||AgentClients.Sdk(agent)){
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                    long activity=Environment.TickCount64;
                    void Beat(string body,string step,string diff){
                        Interlocked.Exchange(ref activity,Environment.TickCount64);
                        Pulse(body,step,diff);
                    }
                    Task<bool> Approve(string q)=>Confirm(j,q,Active,timeout.Token);
                    Set("running","",native==""?"正在建立原生会话":"正在续接原生会话");
                    var rpcJob=j;
                    if(codex&&native!=""&&ConversationFeed.Hash(native)==(aliasKey==""?j.Thread:aliasKey)&&FullAccess()){
                        if(aliasKey!="")rpcJob=j with{Thread=aliasKey};
                        queueAccess=new AgentCodex.DesktopAccess((_,_,ct)=>Task.FromResult(!ct.IsCancellationRequested&&FullAccess()),
                            FullAccess,()=>{
                                if(Stopped()||!FullAccess())throw new OperationCanceledException();
                                j=j with{Native=native,DesktopQueue=true,Detail="正在提交给电脑原会话"};
                                Report(j);
                                // Never enqueue unless this specific request has a durable receipt.
                                if(Ledger.Read(j.Request) is not {DesktopQueue:true} saved||saved.Owner!=j.Owner||
                                   saved.Native!=native||saved.Thread!=j.Thread||saved.Epoch!=j.Epoch||!saved.Busy)
                                    throw new AgentAcp.Problem("本机无法保存投递凭据。消息未发送。");
                            },state=>Pulse("",state,""));
                    }
                    Steering? BeginSteering()=>trusted&&!j.FromPc?Steering.Open(j,()=>!timeout.IsCancellationRequested&&Active()&&!Stopped()):null;
                    var work=codex?new AgentCodex(p.StandardOutput,p.StandardInput,Pulse,Approve,form=>AskUser(j,form,Active,timeout.Token),BeginSteering).Execute(cwd,native,rpcJob,workspace?.Write==true,image,timeout.Token,queueAccess)
                        :AgentClients.Sdk(agent)?new AgentStream(p.StandardOutput,p.StandardInput,Beat,form=>AskUser(j,form,Active,timeout.Token),label,AgentClients.Buddy(agent)?effectiveModel:"",AgentClients.Buddy(agent)&&workspace!=null?Approve:null,workspace?.Root??"",requireBuddyHistory:buddyMark is {Valid:true}).Execute(task,native,timeout.Token,image)
                        :new AgentAcp(p.StandardOutput,p.StandardInput,Pulse,Approve,agent=="agy"?"Antigravity":"DSH",agent=="agy"?form=>AskUser(j,form,Active,timeout.Token):null,verifyAgySource:agent=="agy"&&native!="").Execute(cwd,native,task,()=>Active()&&!Stopped(),timeout.Token,image,effectiveModel,effectiveEffort);
                    while(!work.IsCompleted){
                        if(!Active()||Stopped()||queueAccess is {Submitted:true}&&!FullAccess()){
                            timeout.Cancel();
                            try{await work.WaitAsync(TimeSpan.FromSeconds(queueAccess is {Submitted:true}?3:1));}catch{}
                            Abort();return;
                        }
                        if(AgentClients.Sdk(agent)){
                            lock(gate)if(For(j.Request) is {Form:not null} or {Decision:not null})Interlocked.Exchange(ref activity,Environment.TickCount64);
                            if(Environment.TickCount64-Interlocked.Read(ref activity)>240000){
                                timeout.Cancel();try{await work.WaitAsync(TimeSpan.FromSeconds(1));}catch{}
                                Set("failed",label+" 已有 4 分钟没有响应。本轮已停止，没有自动重发。");return;
                            }
                        }
                        await Task.WhenAny(work,Task.Delay(350));
                    }
                    bool draining=false;
                    try{
                        var result=await work;
                        if(!Active()||Stopped()){Abort();return;}
                        if(native!=""&&result.Session!=native)throw new AgentAcp.Problem(label+" 返回的会话标识不一致，已停止关联。未自动重发。");
                        j=j with{Native=result.Session,AppliedModel=result.Model,AppliedEffort=result.Effort};
                        var notice=result.Warning;
                        if(resumedBuddy&&(!sync()||!AgentSources.Enabled(j.Owner))){Abort();return;}
                        if(AgentClients.Buddy(agent)&&sync()&&result.Session!=""&&(notice==""||resumedBuddy)){
                            // Stream input signals EOF only after the final result. Drain the
                            // remaining protocol traffic while the native history writer closes.
                            p.StandardInput.Close();
                            _=p.StandardOutput.ReadToEndAsync();
                            draining=true;
                            Pulse("","正在核对本轮回复","");
                            try{
                                var receipt=await AgentBuddy.WaitForHistory(home,agent,result.Session,j.Prompt,result.Answer,j.Stamp,()=>Active()&&sync()&&!Stopped(),token,buddyMark);
                                if(receipt.Stored)result=result with{
                                    Model=receipt.Model!=""?receipt.Model:result.Model,
                                    Effort=receipt.Effort!=""?receipt.Effort:receipt.Model!=""&&receipt.Model!=result.Model?"":result.Effort};
                                j=j with{Native=result.Session,AppliedModel=result.Model,AppliedEffort=result.Effort};
                                if(receipt.Error is {} detail)throw new AgentAcp.Problem(label+" · "+AgentBuddy.Explain(detail,result.Model==""?effectiveModel:result.Model));
                                if(!receipt.Stored){
                                    if(native!=""){Set("unknown",label+" · 尚未确认原会话写入，请先刷新。未自动重发。");return;}
                                    notice="已收到回复，电脑原会话暂未确认保存。请勿重复发送。";
                                }
                            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                                if(resumedBuddy){Set("unknown","原会话的本轮写入还未核实。请先刷新，未自动重发。");return;}
                                notice="已收到回复，未能核对电脑记录。";
                            }
                            if(!Active()||Stopped()||resumedBuddy&&(!sync()||!AgentSources.Enabled(j.Owner))){Abort();return;}
                            j=j with{Native=result.Session,AppliedModel=result.Model,AppliedEffort=result.Effort};
                        }
                        var finalDetail=notice!=""?notice:result.Note!=""?result.Note:j.DesktopQueue?"电脑原会话已回复":"原生会话";
                        Set(notice==""?"done":"partial",result.Answer,finalDetail);
                    }catch(AgentCodex.Unconfirmed ex){Set(queueAccess?.Removed==true?"cancelled":"unknown",ex.Message);}
                    catch(AgentAcp.Problem ex){Set("failed",ex.Message);}
                    catch(OperationCanceledException)when(!Stopped()){Set("failed",label+" 响应超时，未自动重发");}
                    if(!draining)p.StandardInput.Close();
                    if(!p.HasExited){
                        if(!draining)_=p.StandardOutput.ReadToEndAsync();
                        await Task.WhenAny(p.WaitForExitAsync(),Task.Delay(AgentClients.Buddy(agent)&&!draining?9000:1500));
                    }
                    return;
                }
                var output=transcript.Read(p.StandardOutput,partial=>Pulse(partial,"正在生成",""));
                if(codex||agent is "mini" or "qwen")await p.StandardInput.WriteLineAsync(task);
                p.StandardInput.Close();
                Set("running","",native!=""?"原生会话续接":codex?"电脑只读执行":"潮汐会话");

                while(!p.HasExited){
                    if(!Active()||Stopped()){Abort();return;}
                    await Task.Delay(350);
                }
                await output.WaitAsync(TimeSpan.FromSeconds(5));
                string issue=await errors.WaitAsync(TimeSpan.FromSeconds(5));
                if(!Active()||Stopped()){Abort();return;}
                string text=transcript.Answer.Trim();
                if(p.ExitCode!=0||text==""||transcript.Failed){
                    Set("failed",label+" · "+(transcript.Reason!=""?transcript.Reason:issue!=""?issue:"未完成执行，请检查电脑端登录与环境")+"（退出码 "+p.ExitCode+"）");return;
                }
                if(native.Length!=0&&transcript.Session!=""&&transcript.Session!=native){Set("failed","智能体返回了其他会话，已停止关联");return;}
                j=j with{Native=transcript.Session==""?native:transcript.Session,
                    AppliedModel=agent is "mini" or "qwen"?args[1]:""};
                var warning=transcript.Warning;
                if(warning==""&&native!=""&&transcript.Session=="")
                    warning="已收到回复，客户端未回报会话标识，请核对电脑记录。";
                Set(warning==""?"done":"partial",text,warning!=""?warning:j.Native!=""?"原生会话":"潮汐会话 · 近期上下文");
            }finally{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}}
        }catch(OperationCanceledException){Abort();}
        catch(System.ComponentModel.Win32Exception e){Set("failed",label+" 启动失败 · Windows "+e.NativeErrorCode);}
        catch(Exception e){Set("failed",label+" 执行中断 · "+e.GetType().Name);}
    }
}
