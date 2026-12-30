using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;

internal static partial class AgentJobs {
    // Client choices must originate from this computer, never a global hard-coded catalog.
    internal static bool ManualModel(string agent)=>false;
    internal static bool ValidSelection(string agent,string model,string effort){
        if(!Known(agent)||!SupportedModel(model)||effort!=""&&!Levels(agent).Contains(effort))return false;
        if(model=="")return true;
        return agent switch{
            "mini" or "qwen"=>model.StartsWith("qwen",StringComparison.OrdinalIgnoreCase)&&model.Contains(':'),
            "dsh"=>model.StartsWith("deepseek-")||model.Contains("::"),
            "zcode" or "openclaw"=>false,
            _=>true
        };
    }
    // Protocol validation ceiling, not the list rendered in the handset picker.
    internal static string[] Levels(string agent)=>agent switch{
        "codex"=>["none","minimal","low","medium","high","xhigh","max","ultra"],
        "dsh"=>["off","low","high","max"],
        "agy"=>["none","low","medium","high","xhigh","max"],
        "claude"=>["low","medium","high","xhigh","max"],
        "copilot"=>["none","minimal","low","medium","high","xhigh","max"],
        "buddycn" or "buddyglobal"=>["minimal","low","medium","high","xhigh","max"],
        "opencode" or "mimo"=>["none","minimal","low","medium","high","xhigh","max"],
        "pi"=>["off","minimal","low","medium","high","xhigh"],
        _=>[]
    };
    internal sealed record ModelOption(string Id,string[] Efforts,bool Default=false,string Name="",string SelectedEffort="",
        Dictionary<string,string>? EffortLabels=null);
    // Display metadata only: never derive an API value, ordering or availability from a label.
    // Codex 26.1218: composer.mode.local.reasoning.*.label (low.label.v2).
    // WorkBuddy 5.13.2 / WorkBuddy AI 5.13.4: model.effort.*.label in both chat pickers.
    internal static Dictionary<string,string> DesktopEffortLabels(string agent,string[] levels,string? language=null){
        language??=System.Globalization.CultureInfo.CurrentUICulture.Name;
        bool zh=language is "zh" or "zh-CN" or "zh-Hans" or "zh-SG";
        bool en=language=="en"||language.StartsWith("en-",StringComparison.OrdinalIgnoreCase);
        string Label(string key)=>agent switch{
            "codex" when zh=>key switch{
                "none"=>"无","minimal"=>"极低","low"=>"轻度","medium"=>"中","high"=>"高",
                "xhigh"=>"极高","max"=>"Max","ultra"=>"Ultra",_=>key},
            "buddycn" or "buddyglobal" when zh=>key switch{
                "minimal" or "low"=>"低","medium"=>"中","high"=>"高","xhigh"=>"超高","max"=>"极致",_=>key},
            "codex" or "buddycn" or "buddyglobal" when en=>key switch{
                "none"=>"None","minimal"=>"Minimal","low"=>agent=="codex"?"Light":"Low","medium"=>"Medium","high"=>"High",
                "xhigh"=>"Extra High","max"=>"Max","ultra"=>"Ultra",_=>key},
            _=>key
        };
        return levels.Distinct().ToDictionary(k=>k,Label);
    }
    internal static Dictionary<string,string> MenuEffortLabels(ModelOption? effective,ModelOption[] models,string[] levels){
        var labels=new Dictionary<string,string>();
        foreach(var key in levels){
            if(effective!=null)labels[key]=effective.EffortLabels?.GetValueOrDefault(key)??key;
            else if(models.Length>0&&models[0].EffortLabels?.GetValueOrDefault(key) is {} name&&
                    models.All(m=>m.Efforts.Contains(key)&&m.EffortLabels?.GetValueOrDefault(key)==name))
                labels[key]=name;
        }
        return labels;
    }
    static string EffortLabel(string value,string key){
        value=value.Trim();
        if(value.Length is 0 or >48||value.Contains("://")||value.Any(c=>char.IsControl(c)||
           char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))return key;
        return value;
    }
    // Antigravity starts a new ACP process per turn. session/resume restores text but can
    // reset the effort to 'high'. Carry only confirmed settings of this same native thread.
    internal static (string model,string effort) AgySelection(PhoneJob row,string native,IEnumerable<PhoneJob> history){
        if(row.Agent!="agy"||native=="")return (row.Model,row.Effort);
        var last=history.LastOrDefault(h=>h.Request!=row.Request&&h.Owner==row.Owner&&h.Epoch==row.Epoch&&h.Agent==row.Agent&&
            h.Thread==row.Thread&&h.Native==native&&h.Status=="done"&&h.AppliedModel!=""&&SupportedModel(h.AppliedModel));
        if(last==null||row.Model!=""&&row.Model!=last.AppliedModel)return (row.Model,row.Effort);
        return (last.AppliedModel,row.Effort==""&&Levels("agy").Contains(last.AppliedEffort)?last.AppliedEffort:row.Effort);
    }
    internal static (string model,string effort) ResumeSelection(PhoneJob row,string native,IEnumerable<PhoneJob> history,AgentSources.Entry? entry){
        if(row.Agent=="agy"&&native!=""&&entry is {Agent:"agy",Model.Length:>0}&&entry.Id==native&&
           !AgentAgyAppRecords.IsApp(entry)&&SupportedModel(entry.Model)){
            if(row.Model!=""&&row.Model!=entry.Model)return (row.Model,row.Effort);
            return (entry.Model,row.Effort!=""?row.Effort:Levels("agy").Contains(entry.Effort)?entry.Effort:"");
        }
        return AgySelection(row,native,history);
    }
    // A model saved by the desktop may no longer be offered as a choice for
    // *new* tasks. Let --resume restore it, but require exact SDK confirmation
    // of the saved model before sending even one byte of the user's prompt.
    internal static bool FollowBuddyNative(PhoneJob row,AgentSources.Entry? entry,string native,
        string model,string effort,ModelOption[] catalog)=>
        AgentClients.Buddy(row.Agent)&&row.Existing&&entry is {BuddyDesktop:true}&&entry.Agent==row.Agent&&
        entry.Id==native&&entry.Key==row.Thread&&entry.Model!=""&&entry.Model==model&&SupportedModel(model)&&
        row.Model==""&&row.Effort==""&&entry.Effort==effort&&catalog.Length>0&&!Listed(model,effort,catalog);
    sealed record Catalog(long Stamp,ModelOption[] Items);
    static readonly ConcurrentDictionary<string,SemaphoreSlim> discovery=new();
    static readonly ConcurrentDictionary<string,Catalog> available=new();
    static readonly ConcurrentDictionary<string,long> lastProbe=new();
    static readonly ConcurrentDictionary<string,bool> images=new();
    static readonly ConcurrentDictionary<string,bool> needsLogin=new();
    internal static bool NeedsLogin(string agent)=>needsLogin.GetValueOrDefault(agent);
    internal static bool ImageSupported(string agent)=>agent!="dsh"||images.GetValueOrDefault(agent);
    internal static async Task<ModelOption[]> Models(string agent,CancellationToken stop,bool refresh=false){
        if(!Known(agent))return [];
        var mutex=discovery.GetOrAdd(agent,_=>new(1,1));
        await mutex.WaitAsync(stop);
        try{
            bool passive=agent is "opencode" or "mimo" or "dsh";
            long ttl=passive?3600000:180000;
            available.TryGetValue(agent,out var old);
            if(!refresh&&old!=null&&Environment.TickCount64-old.Stamp<ttl)return old.Items;
            if(lastProbe.TryGetValue(agent,out long last)&&Environment.TickCount64-last<(refresh?2500:NeedsLogin(agent)?300000:8000))return old?.Items??[];
            lastProbe[agent]=Environment.TickCount64;
            // Cold DSH provider refresh can outlast 25s. The handset allows 65s
            // for this read-only lookup, including transport and process cleanup.
            using var t=CancellationTokenSource.CreateLinkedTokenSource(stop);t.CancelAfter(agent=="dsh"?52000:16000);
            try{
                var items=(await Discover(agent,t.Token)).Where(m=>m.Id!=""&&ValidSelection(agent,m.Id,""))
                    .DistinctBy(x=>x.Id).Take(300).ToArray();
                if(items.Length>0){
                    available[agent]=new(Environment.TickCount64,items);
                    return items;
                }
            }catch(Exception)when(!stop.IsCancellationRequested){}
            // A failed refresh must not give a stale model to a new account.
            available.TryRemove(agent,out _);return [];
        }finally{mutex.Release();}
    }
    internal static bool Listed(string model,string effort,ModelOption[] list){
        if(model==""&&effort=="")return true;
        if(model!="")return list.Any(x=>x.Id==model&&(effort==""||x.Efforts.Contains(effort)));
        var primary=list.FirstOrDefault(m=>m.Default);
        return primary!=null?primary.Efforts.Contains(effort):list.Length>0&&list.All(m=>m.Efforts.Contains(effort));
    }
    internal static string DshCode(string option){
        try{
            var v=JsonSerializer.Deserialize<string[]>(option);
            if(v==null||v.Length!=2||string.IsNullOrEmpty(v[0])||string.IsNullOrEmpty(v[1])||v.Any(x=>!SupportedModel(x)||x.Contains("::")))return "";
            return v[0]=="deepseek-official"?v[1]:v[0]+"::"+v[1];
        }catch(JsonException){return "";}
    }
    internal static string DshValue(string id)=>JsonSerializer.Serialize(id.Contains("::")?id.Split("::"):new[]{"deepseek-official",id});
    static string V(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var x)&&x.ValueKind==JsonValueKind.String?x.GetString()??"":"";
    static IEnumerable<JsonElement> Many(JsonElement e,string key){
        if(e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var x)&&x.ValueKind==JsonValueKind.Array)
            foreach(var el in x.EnumerateArray())yield return el;
    }
    static string Friendly(string name,string id)=>name.Length is >0 and <=120&&!name.Any(char.IsControl)&&!name.Contains("://")?name:id;
    internal static ModelOption[] FromSdk(string agent,JsonElement response,string[] supported){
        var list=new List<ModelOption>();
        var selected=V(response,"currentModelId");
        foreach(var item in Many(response,"models")){
            var id=V(item,"id");if(id=="")id=V(item,"value");
            if(!SupportedModel(id)||id=="")continue;
            var name=V(item,"displayName");if(name=="")name=V(item,"name");
            bool declared=item.TryGetProperty("supportedEffortLevels",out _);
            var levels=Many(item,"supportedEffortLevels").Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).Intersect(Levels(agent)).ToArray();
            if(!declared&&AgentClients.Buddy(agent))levels=supported.Intersect(Levels(agent)).ToArray();
            if(item.TryGetProperty("supportsEffort",out var explicitLevel)&&explicitLevel.ValueKind==JsonValueKind.False)levels=[];
            if(AgentClients.Buddy(agent)){
                string current=selected==id?AgentBuddy.Effort(response):"";
                if(current=="")current=AgentBuddy.Effort(item);
                if(current=="")current=V(item,"defaultReasoningEffort");
                list.Add(new(id,levels,selected==id||selected==""&&id=="default",Friendly(name,id),levels.Contains(current)?current:"",
                    DesktopEffortLabels(agent,levels)));
                continue;
            }
            list.Add(new(id,levels,selected==id||selected==""&&id=="default",Friendly(name,id),EffortLabels:DesktopEffortLabels(agent,levels)));
        }
        return list.ToArray();
    }
    static IEnumerable<JsonElement> Choices(JsonElement field){
        foreach(var opt in Many(field,"options")){
            if(V(opt,"value")!="")yield return opt;
            else foreach(var part in Many(opt,"options"))if(V(part,"value")!="")yield return part;
        }
    }
    internal static string[] BuddyLevels(string agent,string help){
        if(!AgentClients.Buddy(agent))return [];
        var clean=Regex.Replace(help,@"\x1B\[[0-9;]*m","");
        var match=Regex.Match(clean,@"(?m)^[ \t]*--effort[ \t]+<level>[^\r\n(（]*[(（]([a-z,，、 \t]+)[)）]");
        if(!match.Success)return [];
        return match.Groups[1].Value.Split([',','，','、'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Intersect(Levels(agent)).ToArray();
    }
    // --help is a property of the installed CLI, not an account's model list.
    // Probe once per edition/build. Never cache account, login or model data here.
    sealed record BuddyHelpStamp(string Script,long Launcher,long Bundle);
    static readonly ConcurrentDictionary<string,(BuddyHelpStamp Build,string[] Levels)> buddyHelp=new();
    static BuddyHelpStamp? BuddyBuild(string js){
        try{
            var launcher=new FileInfo(js);
            if(launcher.Directory?.Parent is not {} cli||!launcher.Exists)return null;
            var bundle=new FileInfo(Path.Combine(cli.FullName,"dist","codebuddy-lite-wb.mjs"));
            if(!bundle.Exists)return null;
            return new(launcher.FullName,launcher.LastWriteTimeUtc.Ticks,bundle.LastWriteTimeUtc.Ticks);
        }catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
    }
    static async Task<string[]> BuddyCapabilities(string agent,string js,string cwd,CancellationToken ct){
        var stamp=BuddyBuild(js);
        if(stamp!=null&&buddyHelp.TryGetValue(agent,out var cached)&&cached.Build==stamp)return cached.Levels;
        var info=new ProcessStartInfo(ClientPath(agent)){UseShellExecute=false,WorkingDirectory=cwd,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
        info.ArgumentList.Add(js);info.ArgumentList.Add("--help");
        AgentClients.Configure(info,agent);
        using var client=Process.Start(info)!;
        try{
            _=AgentOutput.Diagnostic(client.StandardError);
            var help=await client.StandardOutput.ReadToEndAsync(ct);
            await client.WaitForExitAsync(ct);
            var levels=client.ExitCode==0?BuddyLevels(agent,help):[];
            if(stamp!=null&&levels.Length>0&&stamp==BuddyBuild(js))buddyHelp[agent]=(stamp,levels);
            return levels;
        }finally{try{if(!client.HasExited)client.Kill(true);}catch{}}
    }
    internal static ModelOption[] FromAcp(string agent,JsonElement session){
        var fields=Many(session,"configOptions").ToArray();
        var model=fields.FirstOrDefault(e=>V(e,"id")=="model");
        var effort=fields.FirstOrDefault(e=>V(e,"id") is "reasoning_effort" or "thought_level" or "effort" or "thinking_level");
        var ids=Choices(model).ToArray();
        var labels=new Dictionary<string,string>();
        var allowed=Levels(agent);
        foreach(var choice in Choices(effort)){
            var key=V(choice,"value");
            if(allowed.Contains(key))labels.TryAdd(key,EffortLabel(V(choice,"name"),key));
        }
        var permitted=labels.Keys.ToArray();
        var result=new List<ModelOption>();
        if(ids.Length==0&&session.TryGetProperty("models",out var legacy)&&legacy.ValueKind==JsonValueKind.Object){
            foreach(var opt in Many(legacy,"availableModels")){
                string id=V(opt,"modelId");
                if(id!=""&&SupportedModel(id))result.Add(new(id,permitted,id==V(legacy,"currentModelId"),Friendly(V(opt,"name"),id),EffortLabels:labels));
            }
        }
        foreach(var option in ids){
            string value=V(option,"value");
            string id=agent=="dsh"?DshCode(value):value;
            if(id==""||!SupportedModel(id))continue;
            string label=V(option,"name"),active=V(effort,"currentValue"),chosen=V(model,"currentValue");
            var efforts=permitted;
            if(agent=="mimo"){
                var cut=id.LastIndexOf('/');
                if(cut>0&&Levels(agent).Contains(id[(cut+1)..])&&ids.Any(e=>V(e,"value")==id[..cut]))continue;
                efforts=Levels(agent).Where(k=>ids.Any(e=>V(e,"value")==id+"/"+k)).ToArray();
                if(chosen.StartsWith(id+"/")&&efforts.Contains(chosen[(id.Length+1)..])){active=chosen[(id.Length+1)..];chosen=id;}
            }
            result.Add(new(id,efforts,value==chosen,Friendly(label,id),efforts.Contains(active)?active:"",
                agent=="mimo"?efforts.ToDictionary(k=>k,k=>labels.GetValueOrDefault(k,k)):labels));
        }
        return result.ToArray();
    }
    internal static ModelOption[] FromAgy(string text){
        text=Regex.Replace(text,@"\x1b\[[0-9;]*m","");
        var matches=Regex.Matches(text,@"(?m)^[ \t]*([a-zA-Z0-9_.:/@+-]+)[ \t]+([^\r\n]+)\r?$");
        var ids=new Dictionary<string,(string Name,Dictionary<string,string> Labels)>();
        foreach(Match m in matches){
            string id=m.Groups[1].Value,label=m.Groups[2].Value.Trim();int pos=id.LastIndexOf('-');
            string effort=pos>0&&Levels("agy").Contains(id[(pos+1)..])?id[(pos+1)..]:"";
            string effortName=effort;
            if(effort!=""){
                id=id[..pos];
                var suffix=Regex.Match(label,@"\s*[(（]([^()（）]+)[)）]$");
                if(suffix.Success){
                    effortName=EffortLabel(suffix.Groups[1].Value,effort);
                    label=label[..suffix.Index];
                }
            }
            if(!SupportedModel(id)||!id.Contains('-')&&!id.Contains('/')&&!m.Groups[1].Value.Contains('-')&&!m.Value.Contains('\t')||
               id.Equals("model",StringComparison.OrdinalIgnoreCase)||id.Equals("id",StringComparison.OrdinalIgnoreCase))continue;
            if(!ids.ContainsKey(id))ids[id]=(Friendly(label,id),[]);
            if(effort!="")ids[id].Labels.TryAdd(effort,effortName);
        }
        // The CLI has its own display order (e.g. High, XHigh, Medium, Low).
        // Levels is a validation ceiling, not the order of the native picker.
        return ids.Select(x=>new ModelOption(x.Key,x.Value.Labels.Keys.ToArray(),false,x.Value.Name,
            EffortLabels:x.Value.Labels)).ToArray();
    }
    // WorkBuddy keeps stdio open after rejecting initialization. Only the
    // response to our own discovery request is terminal; unrelated events are
    // neither proof of login nor a reason to clear another edition's state.
    internal static bool BuddyCatalogResult(JsonElement envelope,string requestId,out JsonElement catalog,out bool login){
        catalog=default;login=false;
        if(V(envelope,"type")!="control_response"||!envelope.TryGetProperty("response",out var reply)||
           V(reply,"request_id")!=requestId)return false;
        if(V(reply,"subtype")=="success"){
            if(reply.TryGetProperty("response",out var data)&&data.ValueKind==JsonValueKind.Object)
                catalog=data.Clone();
        }else login=AgentBuddy.Issue(reply)=="请先在电脑登录该智能体";
        return true;
    }
    static async Task<ModelOption[]> Discover(string agent,CancellationToken ct){
        string exe=ClientPath(agent);
        if(!File.Exists(exe))return [];
        var cwd=Path.Combine(Home,"Tasks");Directory.CreateDirectory(cwd);
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=cwd,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        AgentClients.Configure(info,agent);
        string js=AgentClients.Script(agent);
        if(agent=="claude"){
            var status=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=cwd,RedirectStandardError=true,
                RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,ArgumentList={"auth","status","--json"}};
            using var probe=Process.Start(status)!;
            try{
                _=AgentOutput.Diagnostic(probe.StandardError);
                var raw=await probe.StandardOutput.ReadToEndAsync(ct);
                using var json=JsonDocument.Parse(raw);
                if(json.RootElement.TryGetProperty("loggedIn",out var login))needsLogin[agent]=login.ValueKind==JsonValueKind.False;
            }catch(JsonException){}finally{try{if(!probe.HasExited)probe.Kill(true);}catch{}}
        }
        string[] args=agent switch{
            "codex"=>["app-server"],"agy"=>["models"],
            "dsh"=>[js,"--profile","acp"],"opencode" or "mimo"=>["acp"],
            "qwen" or "mini"=>["list"],"copilot"=>["--acp","--stdio"],
            _ when AgentClients.Buddy(agent)=>[..AgentClients.Stream(agent,js,"",""),"--strict-mcp-config","--tools","","--setting-sources","user"],
            _ when AgentClients.Sdk(agent)=>AgentClients.Stream(agent,js,"",""),
            _=>[]
        };
        if(args.Length==0||args[0]=="")return [];
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var p=Process.Start(info)!;
        var drain=AgentOutput.Diagnostic(p.StandardError);
        try{
            var stdin=p.StandardInput;
            async Task Send(object data)=>await stdin.WriteLineAsync(JsonSerializer.Serialize(data).AsMemory(),ct);
            async Task<JsonElement> Result(string id,CancellationToken? stop=null){
                while(await p.StandardOutput.ReadLineAsync(stop??ct) is {} line){
                    if(line.Length>4000000)break;
                    if(!line.StartsWith('{'))continue;
                    using var d=JsonDocument.Parse(line);var v=d.RootElement;
                    if(AgentClients.Buddy(agent)){
                        if(!BuddyCatalogResult(v,id,out var catalog,out var login))continue;
                        needsLogin[agent]=login;
                        if(catalog.ValueKind!=JsonValueKind.Object)break;
                        return catalog;
                    }
                    if(V(v,"type")=="control_response"&&v.TryGetProperty("response",out var r)&&V(r,"request_id")==id&&
                       V(r,"subtype")=="success"&&r.TryGetProperty("response",out var s))return s.Clone();
                    if(!v.TryGetProperty("id",out var rid)||rid.ToString()!=id||v.TryGetProperty("method",out _))continue;
                    if(agent=="copilot"&&v.TryGetProperty("error",out var err)&&V(err,"message").Contains("Authentication required",StringComparison.OrdinalIgnoreCase))
                        needsLogin[agent]=true;
                    if(v.TryGetProperty("result",out var reply))return reply.Clone();
                    break;
                }
                throw new IOException("Model catalogue unavailable");
            }
            if(agent=="codex"){
                await Send(new{id=1,method="initialize",@params=new{clientInfo=new{name="tide_link",title="TideLink",version="0.13"},capabilities=new{experimentalApi=true}}});
                await Result("1");
                await Send(new{method="initialized"});
                var data=new List<ModelOption>();
                string cursor="";
                for(int i=2;i<7;i++){
                    await Send(new{id=i,method="model/list",@params=new{limit=100,includeHidden=false,cursor=cursor==""?null:cursor}});
                    var page=await Result(i.ToString());
                    foreach(var m in Many(page,"data")){
                        var id=V(m,"model");
                        if(id==""||!SupportedModel(id)||m.TryGetProperty("hidden",out var hide)&&hide.ValueKind==JsonValueKind.True)continue;
                        var levels=Many(m,"supportedReasoningEfforts").Select(e=>V(e,"reasoningEffort")).Intersect(Levels(agent)).ToArray();
                        data.Add(new(id,levels,m.TryGetProperty("isDefault",out var b)&&b.ValueKind==JsonValueKind.True,Friendly(V(m,"displayName"),id),V(m,"defaultReasoningEffort"),
                            DesktopEffortLabels(agent,levels)));
                    }
                    string next=V(page,"nextCursor");if(next==""||cursor==next)break;cursor=next;
                }
                return data.ToArray();
            }
            if(AgentClients.Sdk(agent)){
                await Send(new{type="control_request",request_id="catalog",request=new{subtype="initialize",hooks=new{}}});
                var r=await Result("catalog");
                bool probeLevels=AgentClients.Buddy(agent)&&Many(r,"models").Any(m=>(V(m,"id")!=""||V(m,"value")!="")&&
                    !m.TryGetProperty("supportedEffortLevels",out _)&&(!m.TryGetProperty("supportsEffort",out var supported)||supported.ValueKind!=JsonValueKind.False));
                string[] levels=[];
                if(probeLevels){
                    // A missing/timed-out help page may leave effort options
                    // unavailable, but must not erase a verified model list.
                    using var help=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    help.CancelAfter(5500);
                    try{levels=await BuddyCapabilities(agent,js,cwd,help.Token);}
                    catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
                    catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){}
                }
                return FromSdk(agent,r,levels);
            }
            if(agent is "dsh" or "opencode" or "mimo" or "copilot"){
                await Send(new{jsonrpc="2.0",id=1,method="initialize",@params=new{protocolVersion=1,clientCapabilities=new{},clientInfo=new{name="TideLink",version="0.13"}}});
                var init=await Result("1");
                if(agent=="dsh")images[agent]=init.TryGetProperty("agentCapabilities",out var abilities)&&
                    abilities.TryGetProperty("promptCapabilities",out var prompt)&&prompt.TryGetProperty("image",out var image)&&image.ValueKind==JsonValueKind.True;
                await Send(new{jsonrpc="2.0",id=2,method="session/new",@params=new{cwd,mcpServers=Array.Empty<object>()}});
                var session=await Result("2");
                needsLogin[agent]=false;
                var choices=FromAcp(agent,session);
                string key=V(session,"sessionId");
                if(key!=""&&init.TryGetProperty("agentCapabilities",out var caps)&&caps.TryGetProperty("sessionCapabilities",out var methods)&&methods.TryGetProperty("close",out _)){
                    // The menu was already confirmed. A slow close acknowledgement is not a zero-model catalog.
                    try{
                        await Send(new{jsonrpc="2.0",id=3,method="session/close",@params=new{sessionId=key}});
                        using var close=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        close.CancelAfter(1500);
                        await Result("3",close.Token);
                    }catch(OperationCanceledException)when(choices.Length!=0||!ct.IsCancellationRequested){}
                    catch(Exception ex)when(ex is IOException or JsonException){}
                }
                return choices;
            }
            p.StandardInput.Close();
            var text=await p.StandardOutput.ReadToEndAsync(ct);
            if(agent=="agy"){
                await p.WaitForExitAsync(ct);
                string issue=await drain.WaitAsync(ct);
                var result=p.ExitCode==0?FromAgy(text):[];
                needsLogin[agent]=result.Length==0&&(issue.Contains("登录")||AgentOutput.Classify(text).Contains("登录"));
                return result;
            }
            string selected=agent=="mini"?"qwen3:1.7b":"qwen3:8b";
            return Regex.Matches(text,@"(?m)^(qwen[^\s:]*:[\w.-]+)\s+").Select(m=>new ModelOption(m.Groups[1].Value,[],m.Groups[1].Value==selected,m.Groups[1].Value)).ToArray();
        }finally{
            try{p.StandardInput.Close();}catch{}
            try{if(!p.HasExited&&!p.WaitForExit(600))p.Kill(true);}catch{}
        }
    }
}
