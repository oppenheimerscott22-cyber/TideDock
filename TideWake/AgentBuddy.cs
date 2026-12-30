using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics;

// WorkBuddy indexes session IDs by edition AND working directory.
// Paths are established from the native log on the host, never from a mobile payload.
internal static class AgentBuddy {
    static string S(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    internal static void BindSession(JsonElement envelope,string expected,ref string current){
        if(envelope.ValueKind!=JsonValueKind.Object)return;
        // Inspect every occurrence rather than letting a later duplicate key
        // hide a different id. Null/empty are placeholders in some builds.
        foreach(var property in envelope.EnumerateObject()){
            if(!property.NameEquals("session_id")&&!property.NameEquals("sessionId"))continue;
            var field=property.Value;
            if(field.ValueKind==JsonValueKind.Null)continue;
            if(field.ValueKind==JsonValueKind.String&&field.ValueEquals(""))continue;
            var raw=field.ValueKind==JsonValueKind.String?field.GetString()!:"";
            if(!Guid.TryParseExact(raw,"D",out var id)||id==Guid.Empty||
               current!=""&&!current.Equals(raw,StringComparison.OrdinalIgnoreCase)||
               expected!=""&&!expected.Equals(raw,StringComparison.OrdinalIgnoreCase))
                throw new AgentAcp.Problem("WorkBuddy 返回的不是指定的原会话，已停止，未自动重发。");
            current=expected.Length>0?expected:id.ToString("D");
        }
    }
    // Only protocol envelopes are authoritative. Never inspect a user's text,
    // tool arguments, subagent payload or a model's structured output for IDs.
    static bool ReplayFlag(JsonElement item)=>item.ValueKind==JsonValueKind.Object&&(
        item.TryGetProperty("isReplay",out var a)&&a.ValueKind==JsonValueKind.True||
        item.TryGetProperty("is_replay",out var b)&&b.ValueKind==JsonValueKind.True);
    internal static bool Frame(JsonElement e,string type,string expected,ref string session){
        if(ReplayFlag(e))return false;
        string child=type switch{
            "user" or "assistant"=>"message","stream_event"=>"event",
            "control_request"=>"request","control_response"=>"response",_=>""};
        JsonElement nested=default,init=default;
        if(child!=""&&e.TryGetProperty(child,out nested)){
            if(ReplayFlag(nested))return false;
            if(type=="control_response"&&nested.ValueKind==JsonValueKind.Object&&
               S(nested,"request_id")=="init-0"&&nested.TryGetProperty("response",out init)&&ReplayFlag(init))return false;
        }
        string matched=session;
        BindSession(e,expected,ref matched);
        BindSession(nested,expected,ref matched);
        BindSession(init,expected,ref matched);
        session=matched;
        return true;
    }
    internal static bool StoredFrame(JsonElement e,string expected){
        if(ReplayFlag(e))return false;
        string id="";
        try{BindSession(e,expected,ref id);}
        catch(AgentAcp.Problem){return false;}
        return id!="";
    }
    // No tool parameters, private thoughts, task descriptions or progress output
    // leave the desktop. Only map documented SDK stages.
    internal static string Progress(JsonElement msg){
        string type=S(msg,"type");
        if(type=="stream_event"&&msg.TryGetProperty("event",out var e)){
            if(S(e,"type")=="message_start")return "模型正在处理";
            if(S(e,"type")=="content_block_start"&&e.TryGetProperty("content_block",out var part))
                return S(part,"type") switch{
                    "thinking" or "redacted_thinking"=>"正在思考",
                    "tool_use"=>"正在准备工具",
                    "text"=>"正在生成回复",
                    _=>""
                };
        }
        return (type,S(msg,"subtype")) switch{
            ("system","init")=>"已连接电脑客户端",
            ("system","compact_boundary")=>"上下文整理完成",
            ("system","task_started")=>"子任务已开始",
            ("system","task_progress") or ("tool_progress",_)=>"工具正在处理",
            ("system","task_notification")=>"子任务状态已更新",
            ("system","status") when S(msg,"status")=="compacting"=>"正在整理上下文",
            ("tool_use_summary",_)=>"工具已返回",
            _=>""
        };
    }
    // With no explicit project there is no approval callback. Plan mode remains
    // read-only; never pass shell, writes, arbitrary MCP, hidden or linked files.
    internal static string? ReadRequest(JsonElement request,string root){
        if(S(request,"tool_name")!="Read"||!request.TryGetProperty("input",out var input)||
           input.ValueKind!=JsonValueKind.Object||!AgentArchive.Local(root))return null;
        try{
            var keys=new HashSet<string>();
            foreach(var field in input.EnumerateObject()){
                if(!keys.Add(field.Name))return null;
                if(field.Name=="file_path")continue;
                if(field.Name is not ("limit" or "offset")||field.Value.ValueKind!=JsonValueKind.Number||
                    !field.Value.TryGetInt32(out int n)||n<0)return null;
            }
            string raw=S(input,"file_path").Replace('/','\\');
            if(raw.Length is <4 or >1024||!char.IsAsciiLetter(raw[0])||raw[1]!=':'||raw[2]!='\\'||
               raw.Skip(2).Any(c=>c==':'||char.IsControl(c))||!AgentJobs.ValidPrompt(raw)||TidePanel.TideHistory.Title(raw)=="")return null;
            var file=new FileInfo(raw);
            string prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+"\\";
            if(!Same(file.FullName,raw)||!file.FullName.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
            string relative=file.FullName[prefix.Length..];
            if(relative.Split('\\').Any(s=>s.StartsWith('.')||s.EndsWith(' ')||s.EndsWith('.'))||
                Regex.IsMatch(relative,@"(?i)secret|credential|password|token|private[_-]?key|api[_-]?key")||
                !Regex.IsMatch(file.Extension,@"(?i)^\.(txt|md|cs|csproj|java|kt|xml|c|cpp|h|hpp|js|jsx|ts|tsx|css|html|py|rs|go)$")||
                file.Directory==null||!AgentArchive.Local(file.Directory.FullName)||!file.Exists||
                (file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))!=0)return null;
            var question="WorkBuddy 请求读取所选项目中的文件（仅本次）：\n"+relative;
            foreach(string key in new[]{"offset","limit"})if(input.TryGetProperty(key,out var value))question+="\n"+key+" = "+value.GetInt32();
            return question;
        }catch(Exception e)when(e is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException){return null;}
    }
    internal static string Effort(JsonElement entry){
        if(entry.ValueKind!=JsonValueKind.Object)return "";
        foreach(var key in new[]{"reasoningEffort","reasoning_effort","effortLevel","effort"}){
            if(entry.TryGetProperty(key,out var raw)&&raw.ValueKind==JsonValueKind.String&&
               raw.GetString() is "minimal" or "low" or "medium" or "high" or "xhigh" or "max")return raw.GetString()!;
        }
        return "";
    }
    // The SDK can put a quoted upstream example or a request number into the
    // message. Never use that alone as a diagnosis of the user's account.
    static string DiagnosticText(string text){
        const RegexOptions opts=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
        text=Regex.Replace(text,"“[^”\\r\\n]*”|「[^」\\r\\n]*」|\"[^\"\\r\\n]*\"|['][^'\\r\\n]*[']|\x60[^\x60\\r\\n]*\x60"," ",opts);
        text=Regex.Replace(text,@"\b(?:example|sample|not|without|no)[\s:：_-]+(?:(?:an?|due to|caused by)\s+)*(?:(?:authentication|login|sign[ _-]?in)[ _-]+required|unauthenticated|please (?:log in|sign in))\b|(?:示例|举例|例如|并非|不是)[\s:：]*(?:请先登录|未登录|login_required|sign in required)"," ",opts);
        text=Regex.Replace(text,@"(?:并非|不是|没有|不存在|排除|非因|示例[：:]?|\b(?:not|no|without|example:?)\b)[\s:：]*(?:(?:an?|due to|caused by|because of|账户|模型|服务商)[\s:]*)*(?:insufficient[ _-]+(?:balance|funds|credits?)|余额不足|账户欠费|余额已用尽|unauthori[sz]ed|未登录)"," ",opts);
        return Regex.Replace(text,@"\b(?:401|429)\b"," ",opts);
    }
    static string StatusIssue(string code)=>code switch{
        "401" or "429"=>AgentOutput.Classify(code),
        "403"=>"当前账户没有此模型的使用权限，请在电脑核对",
        "500" or "502" or "503" or "504"=>"模型服务暂时不可用，请稍后再试。",
        _=>""
    };
    // Ignore usage counts, model metadata, earlier prompts and tool payloads.
    // They can contain numbers such as 401/402/429 or quoted error strings.
    internal static string Issue(JsonElement error){
        int remaining=96;
        string Visit(JsonElement el,int depth){
            if(depth>6||--remaining<0)return "";
            if(el.ValueKind==JsonValueKind.String){
                string text=el.GetString()??"";
                text=text[..Math.Min(text.Length,8192)];
                var status=Regex.Match(text,@"^\s*(?:(?:HTTP(?:/\d(?:\.\d)?)?|status(?:[ _-]?code)?|error|code|response|API error)[\s:=\-]+)?(401|402|403|429|500|502|503|504)\b",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
                string http=status.Groups[1].Value;
                // A duration, token count or retry interval can also start with a
                // three-digit number. Structured status fields still win above.
                if(status.Success&&status.Value.Trim()==http&&
                   Regex.IsMatch(text[status.Length..],@"^\s*(?:ms\b|s\b|seconds?\b|tokens?\b|bytes?\b|requests?\b|毫秒|秒|个令牌|次请求)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    http="";
                string cause=StatusIssue(http);
                if(cause!="")return cause;
                // Providers can wrap the actual JSON error in a string after an HTTP status.
                int start=text.IndexOf('{');
                if(start>=0&&text.AsSpan().TrimEnd().EndsWith("}")&&(status.Success||text.AsSpan(0,start).Trim().IsEmpty)){
                    try{
                        using var embedded=JsonDocument.Parse(text[start..],new JsonDocumentOptions{MaxDepth=12});
                        string nested=Visit(embedded.RootElement,depth+1);
                        if(nested!="")return nested;
                        text=text[..start];
                    }catch(JsonException){}
                }
                text=DiagnosticText(text);
                if(Regex.IsMatch(text,@"\b(?:model[ _-](?:not[ _-]found|not[ _-]available|unsupported)|unknown[ _-]model|invalid[ _-]model)\b|模型不存在|不支持此模型",RegexOptions.IgnoreCase))
                    return "当前客户端或服务商不再提供这个模型，请刷新模型列表。";
                if(Regex.IsMatch(text,@"(?:invalid|unsupported|unknown)[ _-](?:reasoning[ _-])?effort|effort.{0,30}(?:not supported|unsupported)|不支持此思考",RegexOptions.IgnoreCase))
                    return "此模型不支持所选思考程度，请刷新后选择跟随模型。";
                if(Regex.IsMatch(text,@"\b(?:context_length_exceeded|context (?:length|window) exceeded|prompt too long)\b|上下文超限",RegexOptions.IgnoreCase))
                    return "这条会话的上下文超出模型上限，请先在电脑整理原会话。";
                if(Regex.IsMatch(text,@"\b(?:insufficient_quota|quota_exceeded|resource_exhausted)\b|额度已用尽",RegexOptions.IgnoreCase))
                    return "模型服务返回额度受限，请核对该模型的配额。";
                string reason=AgentOutput.Classify(text);
                return http=="402"&&reason==""?"模型服务返回 402，需核对该模型的计费状态。":reason;
            }
            if(el.ValueKind==JsonValueKind.Array){
                foreach(var entry in el.EnumerateArray()){
                    if(remaining<=0)break;
                    if(entry.ValueKind==JsonValueKind.Object&&entry.TryGetProperty("type",out var kind)&&
                       kind.ValueKind==JsonValueKind.String&&kind.GetString() is "thinking" or "tool_use" or "tool_result")continue;
                    string item=Visit(entry,depth+1);if(item!="")return item;
                }
            }
            if(el.ValueKind!=JsonValueKind.Object)return "";
            bool payment=false;
            foreach(string key in new[]{"httpStatus","statusCode","status_code","status","code"}){
                if(!el.TryGetProperty(key,out var val)||val.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))continue;
                string code=val.ToString();
                if(code=="402"){payment=true;continue;}
                string issue=StatusIssue(code);
                if(issue!="")return issue;
            }
            foreach(string key in new[]{"error","errors","code","message","detail","reason","description","error_description","result","content","text","cause","response","body","data","status","statusCode","status_code","httpStatus"}){
                if(!el.TryGetProperty(key,out var val))continue;
                string nested=Visit(val,depth+1);if(nested!="")return nested;
            }
            return payment?"模型服务返回 402，需核对该模型的计费状态。":"";
        }
        return Visit(error,0);
    }
    // Built-in WorkBuddy credits and a user-configured provider have independent billing
    // and sign-in contexts. Do not infer either from the other, or print raw vendor errors.
    internal static string Explain(string issue,string model){
        bool custom=model.StartsWith("custom-local:",StringComparison.Ordinal);
        var tag=model switch{
            "fast-model"=>"内置 Fast","balanced-model"=>"内置 Balanced",
            "primary-model"=>"内置 Primary","deep-model"=>"内置 Deep",
            "auto"=>"内置 Auto",_ when custom=>"自定义模型",_=>"当前模型"
        };
        if(issue.Contains("额度受限"))return custom?"自定义模型的服务商返回额度受限，请核对模型配额。":tag+" · "+issue;
        if(custom&&issue.Contains("余额不足"))
            return "自定义模型的服务商返回余额不足。请核对该模型的计费账户，不是 WorkBuddy 积分提示。";
        if(issue.Contains("计费状态"))
            return custom?"自定义模型服务商要求核对计费状态，未判定为 WorkBuddy 积分不足。":tag+" · "+issue;
        if(issue.Contains("余额不足"))return tag+" · "+issue;
        if(issue=="请先在电脑登录该智能体")
            return custom?"自定义模型的服务商未通过授权。请在电脑对应版本的模型设置里核对服务商，然后刷新模型列表。":
                tag+" 的本次命令行授权未通过。请在电脑核对对应版本的 CLI 登录和模型授权，再刷新模型。此提示不代表桌面已退出登录。";
        if(issue.Contains("使用权限"))return custom?"自定义模型的服务商未授予此模型的使用权限，请核对服务商侧的模型授权。":tag+" · "+issue;
        return issue;
    }
    internal static bool Same(string path,string other){
        static string LocalName(string s)=>Path.TrimEndingDirectorySeparator(
            s.StartsWith(@"\\?\",StringComparison.Ordinal)&&s.Length>6&&char.IsAsciiLetter(s[4])&&s[5]==':'&&s[6]=='\\'?s[4..]:s);
        return path.Length>0&&other.Length>0&&LocalName(path).Equals(LocalName(other),StringComparison.OrdinalIgnoreCase);
    }
    internal static bool FolderMatches(string project,string cwd){
        if(cwd.Length<4||!char.IsAsciiLetter(cwd[0])||cwd[1]!=':'||cwd[2]!='\\')return false;
        var key=Path.TrimEndingDirectorySeparator(cwd).Replace(":","").Replace('\\','-');
        return key.Equals(project,StringComparison.OrdinalIgnoreCase)||
            Regex.Replace(key,@"[^\p{L}\p{N}_.-]","-").Equals(project,StringComparison.OrdinalIgnoreCase);
    }
    internal static string Workdir(AgentSources.Entry entry){
        if(!AgentClients.Buddy(entry.Agent)||!Guid.TryParseExact(entry.Id,"D",out _))return "";
        try{
            var file=new FileInfo(entry.Path);
            if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||file.Directory==null||
               !file.Name.Equals(entry.Id+".jsonl",StringComparison.OrdinalIgnoreCase)||!AgentArchive.Local(file.Directory.FullName))return "";
            using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var head=new byte[(int)Math.Min(2_000_000,stream.Length)];
            int n=stream.ReadAtLeast(head,head.Length,false);
            foreach(var line in Encoding.UTF8.GetString(head,0,n).Split('\n').Take(80)){
                if(!line.Contains("\"cwd\""))continue;
                try{
                    using var doc=JsonDocument.Parse(line);
                    var row=doc.RootElement;
                    if(row.ValueKind!=JsonValueKind.Object||!StoredFrame(row,entry.Id)
                        ||!row.TryGetProperty("type",out var type)||!type.ValueEquals("message")
                        ||!row.TryGetProperty("role",out var role)||!role.ValueEquals("user"))continue;
                    string raw=row.GetProperty("cwd").GetString()??"";
                    if(!Path.IsPathFullyQualified(raw)||raw.Length>1024||raw.StartsWith(@"\\")||raw.StartsWith("//")||
                       raw.Skip(2).Any(x=>x==':'||char.IsControl(x)))return "";
                    string path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
                    if(entry.BuddyDesktop&&!Same(entry.Folder,path)||
                       !Same(raw.Replace('/','\\'),path)||!FolderMatches(file.Directory.Name,path)||
                       !AgentArchive.Local(path)||Same(path,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))return "";
                    return path;
                }catch(JsonException){}
            }
        }catch(Exception e)when(e is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or KeyNotFoundException or NotSupportedException){}
        return "";
    }
    // Preserve only a small in-memory boundary around the last pre-send record. A file
    // timestamp is insufficient: identical consecutive prompts and answers are valid.
    internal sealed record Boundary(string Agent,string Native,string File,long Offset,byte[] Fingerprint,string DesktopFolder=""){
        internal bool Valid=>Offset>0&&Fingerprint.Length==32;
        internal bool MatchesDesktop(AgentSources.Entry entry)=>DesktopFolder==""||
            entry.BuddyDesktop&&Same(DesktopFolder,entry.Folder);
    }
    internal static Boundary Capture(string home,string agent,string native,string cwd,bool requireDesktop=false){
        var absent=new Boundary(agent,native,"",0,[]);
        try{
            var entry=AgentSources.BuddyEntry(home,agent,native);
            if(entry==null||requireDesktop&&!entry.BuddyDesktop||!Same(Workdir(entry),cwd))return absent;
            using var stream=File.Open(entry.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            long offset=stream.Length;
            var tail=new byte[(int)Math.Min(256,offset)];
            stream.Position=offset-tail.Length;
            stream.ReadExactly(tail);
            return new(agent,native,entry.Path,offset,System.Security.Cryptography.SHA256.HashData(tail),
                entry.BuddyDesktop?entry.Folder:"");
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return absent;
    }
    internal readonly record struct Receipt(bool Stored,string? Error=null,string Model="",string Effort="");
    // Validate against the current catalogue only once an actual response
    // candidate exists. No full projects scan on each empty polling interval.
    static bool StillBound(AgentSources.Entry entry,string home){
        if(home=="")return !entry.BuddyDesktop||AgentBuddyIndex.Readable(entry);
        var current=AgentSources.BuddyEntry(home,entry.Agent,entry.Id);
        if(current==null||!Same(entry.Path,current.Path))return false;
        if(entry.BuddyDesktop&&(!current.BuddyDesktop||!Same(entry.Folder,current.Folder)))return false;
        return !current.BuddyDesktop||Same(current.Folder,Workdir(current));
    }
    internal static Receipt Committed(AgentSources.Entry entry,string prompt,string answer,long after,Boundary? before=null,string home="",long recoveredUntil=0){
        if(!AgentClients.Buddy(entry.Agent)||answer==""||entry.Stamp<after-1500)return default;
        try{
            var f=new FileInfo(entry.Path);
            if(!f.Exists||f.Attributes.HasFlag(FileAttributes.ReparsePoint)||f.Directory==null||!AgentArchive.Local(f.Directory.FullName))return default;
            using var stream=f.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(before!=null){
                if(!before.Valid||before.Agent!=entry.Agent||before.Native!=entry.Id||!Same(before.File,entry.Path)||!before.MatchesDesktop(entry)||
                   stream.Length<=before.Offset)return default;
                var tail=new byte[(int)Math.Min(256,before.Offset)];
                stream.Position=before.Offset-tail.Length;
                stream.ReadExactly(tail);
                if(!System.Security.Cryptography.SHA256.HashData(tail).AsSpan().SequenceEqual(before.Fingerprint))return default;
            }else stream.Position=Math.Max(0,stream.Length-1_000_000);
            using var reader=new StreamReader(stream);
            string last="",error="",model="",effort="";bool current=false;
            int fresh=0;
            while(reader.ReadLine() is {} line){
                if(!line.Contains("\"message\"")||line.Length>800000)continue;
                try{
                    using var doc=JsonDocument.Parse(line);
                    var row=doc.RootElement;
                    if(row.ValueKind!=JsonValueKind.Object||!StoredFrame(row,entry.Id)||
                       !row.TryGetProperty("type",out var kind)||!kind.ValueEquals("message"))continue;
                    var msg=AgentSources.BuddyText(row);
                    if(msg.role=="user"){
                        if(msg.text==""&&row.TryGetProperty("content",out var content)&&content.ValueKind==JsonValueKind.Array&&
                           content.EnumerateArray().Any(x=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty("type",out var ty)&&ty.ValueEquals("tool_result")))continue;
                        // Only a bounded, late receipt can have subsequent turns.
                        // Live submissions keep the original strict single-user rule.
                        if(before!=null&&current&&fresh==1&&recoveredUntil>0&&row.TryGetProperty("timestamp",out var ts)&&
                            ts.TryGetInt64(out long stamp)&&stamp>recoveredUntil)break;
                        current=msg.text.Trim()==prompt.Trim();last=error=model=effort="";
                        if(before!=null&&(!current||++fresh>1))return default;
                        continue;
                    }
                    if(!current)continue;
                    if(row.TryGetProperty("role",out var role)&&role.ValueEquals("assistant")&&
                        row.TryGetProperty("providerData",out var meta)&&meta.ValueKind==JsonValueKind.Object&&
                        meta.TryGetProperty("error",out var detail)&&detail.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)){
                        error=Issue(detail);
                        if(error=="")error="客户端未完成这轮回复。请检查电脑端的模型状态。";
                        last="";continue;
                    }
                    if(msg.role=="assistant"&&msg.text!=""){
                        last=msg.text;error="";model=msg.model;
                        effort=row.TryGetProperty("providerData",out var provider)?Effort(provider):"";
                    }
                }catch(JsonException){}
            }
            if(error==""&&(!current||last.Length==0||
               !last.Trim().ReplaceLineEndings("\n").Equals(answer.Trim().ReplaceLineEndings("\n"),StringComparison.Ordinal)))return default;
            if(!StillBound(entry,home))return default;
            return error!=""?new(false,error):new(true,null,model,effort);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException){return default;}
    }
    // Some builds announce "result" before the history writer flushes. Do not report a
    // completed sync or tear down the process before the assistant message becomes durable.
    internal static async Task<Receipt> WaitForHistory(string home,string agent,string native,string prompt,string answer,long start,Func<bool> active,CancellationToken token,Boundary? before=null){
        if(native==""||answer=="")return default;
        var end=Environment.TickCount64+18500;
        AgentSources.Entry? entry=null;
        int delay=100;
        while(Environment.TickCount64<end&&!token.IsCancellationRequested&&active()){
            entry??=AgentSources.BuddyEntry(home,agent,native);
            if(entry!=null&&before!=null&&!before.MatchesDesktop(entry))entry=null;
            if(entry!=null){
                var stamp=new DateTimeOffset(File.GetLastWriteTimeUtc(entry.Path)).ToUnixTimeMilliseconds();
                var result=Committed(entry with{Stamp=stamp},prompt,answer,start,before,home);
                if(result.Stored||result.Error!=null)return result;
            }
            await Task.Delay(delay,token);
            delay=Math.Min(900,delay+160);
        }
        return default;
    }
}
