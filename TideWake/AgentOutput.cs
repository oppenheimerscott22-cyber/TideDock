using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Codex can exit 0 after a failed tool call. Only parse public response fields.
// Never forward reasoning, shell output, environment values or raw stderr.
internal sealed class AgentOutput(string agent){
    readonly StringBuilder raw=new();
    internal string Session{get;private set;}="";
    internal string Answer{get;private set;}="";
    internal string Warning{get;private set;}="";
    internal bool Failed{get;private set;}
    internal string Reason{get;private set;}="";
    static string Field(JsonElement x,string field)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(field,out var val)&&val.ValueKind==JsonValueKind.String?val.GetString()??"":"";
    internal static string Classify(string text){
        if(Regex.IsMatch(text,@"insufficient[ _-]+(?:balance|funds|credits?)|balance (?:is )?(?:insufficient|exhausted)|余额不足|账户欠费|余额已用尽",RegexOptions.IgnoreCase))
            return "当前模型余额不足。可在电脑核对账户，或手动选择其他模型。";
        if(Regex.IsMatch(text,@"\bpayment[ _-]+required\b|\bHTTP(?:/\d(?:\.\d)?)?\s+402\b",RegexOptions.IgnoreCase))
            return "模型服务要求核对计费状态，具体原因请以服务商提示为准。";
        if(Regex.IsMatch(text,"ECONNRESET|ETIMEDOUT|ENOTFOUND|EAI_AGAIN|connection (reset|refused|aborted)|connection.*wsarecv|timed out|failed to connect|network error|TLS handshake|fetch failed|UND_ERR_(CONNECT_TIMEOUT|SOCKET)|socket hang up|连接超时|网络异常",RegexOptions.IgnoreCase))return "电脑到模型服务的网络中断，请检查网络后重试";
        if(Regex.IsMatch(text,@"\bENOSPC\b|no space left on device|disk (is )?full|磁盘空间不足",RegexOptions.IgnoreCase))return "电脑磁盘空间不足，请清理后再试";
        if(Regex.IsMatch(text,@"\b429\b|quota exceeded|rate limit|insufficient balance|余额不足",RegexOptions.IgnoreCase))return "额度不足或请求过于频繁";
        if(Regex.IsMatch(text,@"not (?:authenticated|signed in)|please (?:use /login|sign in)|run ['""]?copilot login|use ['""]?/login|no authentication|未登录|请先登录",RegexOptions.IgnoreCase))return "请先在电脑登录该智能体";
        if(Regex.IsMatch(text,"app runtime provisioning|sandbox failed|CreateProcess|MXC launcher",RegexOptions.IgnoreCase))return "电脑执行环境未能启动，检查沙箱服务";
        if(Regex.IsMatch(text,@"\b401\b|unauthori[sz]ed|not logged in|please log in|(?:authentication|login|sign[ _-]?in)[ _-]+required|unauthenticated",RegexOptions.IgnoreCase))return "请先在电脑登录该智能体";
        if(Regex.IsMatch(text,@"\b403\s+(?:Forbidden|access denied)|\bmodel_not_allowed\b|无权访问该模型|无模型访问权限",RegexOptions.IgnoreCase))return "当前账户没有此模型的使用权限，请在电脑核对";
        if(Regex.IsMatch(text,"unknown (argument|option)|unexpected argument|flag provided but not defined",RegexOptions.IgnoreCase))return "本机命令行版本与参数不匹配";
        return "";
    }
    internal static async Task<string> Diagnostic(TextReader errors){
        string code="";
        while(await errors.ReadLineAsync() is {} line){
            var c=Classify(line);if(c!=""&&!code.Contains("余额"))code=c;
        }
        return code;
    }
    void SessionId(string id){
        if(Guid.TryParseExact(id,"D",out var g))Session=g.ToString();
        else if(agent is "opencode" or "mimo" or "zcode"&&Regex.IsMatch(id,@"\Asess?_[a-zA-Z0-9_-]{8,100}\z"))Session=id;
    }
    void Identity(JsonElement e){
        if(Session.Length>0)return;
        foreach(var k in new[]{"sessionId","session_id","sessionID","conversationId","conversation_id"}){
            SessionId(Field(e,k));if(Session!="")break;
        }
    }
    void Event(string line){
        try{
            using var doc=JsonDocument.Parse(line);
            var v=doc.RootElement;
            var kind=Field(v,"type");
            if(kind is "error" or "session.error"){Failed=true;Reason=Classify(line);return;}
            if(agent is "opencode" or "mimo"&&kind=="text"&&v.TryGetProperty("part",out var part)){
                Identity(v);Identity(part);if(raw.Length<100000)raw.AppendLine(Field(part,"text"));
            }
            if(agent=="pi"&&kind=="message_end"&&v.TryGetProperty("message",out var msg)&&Field(msg,"role")=="assistant"&&msg.TryGetProperty("content",out var blocks)&&blocks.ValueKind==JsonValueKind.Array){
                Answer=string.Join("\n",blocks.EnumerateArray().Where(b=>Field(b,"type")=="text").Select(b=>Field(b,"text")));
            }
            if(agent=="copilot"){
                if(kind is "session.start" or "session.resume" or "result")Identity(v);
                if(v.TryGetProperty("data",out var data)){
                    if(kind is "session.start" or "session.resume")Identity(data);
                    if(kind=="assistant.message"&&Field(data,"content") is {Length:>0} text)Answer=text;
                }
                if(kind=="result"&&Field(v,"result") is {Length:>0} final)Answer=final;
            }
        }catch(JsonException){}
    }
    internal async Task Read(TextReader stdout,Action<string>? onText=null){
        if(agent is "qwen" or "mini"){
            var buf=new char[1024];int read;long at=0;
            while((read=await stdout.ReadAsync(buf,0,buf.Length))>0){
                if(raw.Length<180000)raw.Append(buf,0,read);
                if(Environment.TickCount64-at>150){onText?.Invoke(raw.ToString());at=Environment.TickCount64;}
            }
            Answer=Regex.Replace(raw.ToString(),@"\x1B\[[0-?]*[ -/]*[@-~]","");return;
        }
        bool finished=false;
        while(await stdout.ReadLineAsync() is {} line){
            if(agent is "opencode" or "mimo" or "copilot" or "pi"){Event(line);if(agent is "opencode" or "mimo"&&raw.Length>0)onText?.Invoke(raw.ToString());if(agent=="copilot"&&Answer!="")onText?.Invoke(Answer);continue;}
            if(agent!="codex"){
                if(raw.Length<200000)raw.AppendLine(line[..Math.Min(200000-raw.Length,line.Length)]);
                continue;
            }
            try{
                using var doc=JsonDocument.Parse(line);
                var v=doc.RootElement;
                switch(Field(v,"type")){
                    case "thread.started":SessionId(Field(v,"thread_id"));break;
                    case "turn.completed":finished=true;break;
                    case "turn.failed":Failed=true;Reason=Classify(line);break;
                    case "item.completed" when v.TryGetProperty("item",out var item):
                        var type=Field(item,"type");
                        if(type=="agent_message")Answer=Field(item,"text");
                        if(type=="command_execution"&&Field(item,"status")=="failed"){
                            var message=Classify(Field(item,"aggregated_output"));
                            if(message!="")Warning=message;
                            else if(item.TryGetProperty("exit_code",out var code)&&code.TryGetInt32(out int n)&&n<0)Warning="电脑命令未能启动，以下仅为智能体回复";
                        }
                        break;
                }
            }catch(JsonException){}
        }
        if(agent=="codex"){if(!finished)Failed=true;return;}
        if(agent is "copilot" or "pi")return;
        if(agent=="openclaw"){
            try{
                using var doc=JsonDocument.Parse(raw.ToString());
                var result=doc.RootElement;
                if(result.TryGetProperty("result",out var inner))result=inner;
                if(result.TryGetProperty("payloads",out var payloads)&&payloads.ValueKind==JsonValueKind.Array)
                    Answer=string.Join("\n",payloads.EnumerateArray().Select(p=>Field(p,"text")));
            }catch(JsonException){Failed=true;}
            return;
        }
        if(agent is "claude" or "agy" or "zcode"){
            try{
                using var doc=JsonDocument.Parse(raw.ToString());
                var v=doc.RootElement;
                if(v.ValueKind!=JsonValueKind.Object){Failed=true;return;}
                if(agent=="zcode"&&(Field(v,"type") is "error" or "session.error"||
                    v.TryGetProperty("error",out var failure)&&failure.ValueKind is not (JsonValueKind.False or JsonValueKind.Null)&&failure.ToString()!="")){
                    Failed=true;Reason=Classify(raw.ToString());return;
                }
                Identity(v);
                Answer=Field(v,"result");
                if(agent is "agy" or "zcode"&&Answer==""){
                    foreach(var k in new[]{"response","answer","output","text","message"}){
                        if(Field(v,k) is {Length:>0} value){Answer=value;break;}
                    }
                }
                if(v.TryGetProperty("is_error",out var err)&&err.ValueKind==JsonValueKind.True){Failed=true;Reason=Classify(Answer);}
            }catch(JsonException){
                // A non-JSON stdout must never mask a precise stderr failure or become chat text.
                Failed=true;Reason=Classify(raw.ToString());
            }
        }else Answer=Regex.Replace(raw.ToString(),@"\x1B\[[0-?]*[ -/]*[@-~]","");
    }
}
