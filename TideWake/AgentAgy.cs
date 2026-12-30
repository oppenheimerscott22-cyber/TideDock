using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

// Official agy acp, not the separate Google Antigravity App or IDE stores.
// The browser/desktop Remote Control protocol is not an ACP transport.
internal sealed partial class AgentAcp {
    bool Ag=>client=="Antigravity";
    string agModel="",agEffort="",agLevelKey="thought_level",agNote="";

    static string AgyResume(JsonElement init){
        if(init.TryGetProperty("agentCapabilities",out var caps)&&caps.ValueKind==JsonValueKind.Object&&
            caps.TryGetProperty("sessionCapabilities",out var methods)&&methods.ValueKind==JsonValueKind.Object&&
            (!methods.TryGetProperty("resume",out var resume)||resume.ValueKind is JsonValueKind.False or JsonValueKind.Null)){
            // A load-only client can replay this exact session. Do not retry
            // session/resume failures with a fork, new session or different id.
            if(caps.TryGetProperty("loadSession",out var load)&&load.ValueKind==JsonValueKind.True)return "session/load";
            throw new Problem("反重力 CLI 未声明可续接会话，消息未发送");
        }
        return "session/resume";
    }
    static IEnumerable<JsonElement> AgyOptions(JsonElement data){
        if(data.ValueKind==JsonValueKind.Object&&data.TryGetProperty("configOptions",out var opts)&&opts.ValueKind==JsonValueKind.Array)
            foreach(var option in opts.EnumerateArray())yield return option;
    }
    static (string Model,string Level) AgyChoices(JsonElement data){
        string model="",effort="";
        foreach(var option in AgyOptions(data)){
            var value=S(option,"currentValue");
            switch(S(option,"id")){
                case "model":model=AgentJobs.SupportedModel(value)?value:"";break;
                case "thought_level":case "thinking_level":effort=AgentJobs.Levels("agy").Contains(value)?value:"";break;
            }
        }
        return(model,effort);
    }
    void AgyConfig(JsonElement data){
        var (model,level)=AgyChoices(data);
        if(model!=""&&model!=agModel){agModel=model;agEffort="";}
        foreach(var item in AgyOptions(data)){
            if(S(item,"id") is "thought_level" or "thinking_level"){
                agLevelKey=S(item,"id");
                agEffort=level;
            }
        }
    }
    static void AgyError(JsonElement error,string method){
        if(error.ValueKind!=JsonValueKind.Object||!error.TryGetProperty("code",out var field)||
           field.ValueKind!=JsonValueKind.Number||!field.TryGetInt32(out int code))return;
        switch(code){
            case -32000:throw new Problem("反重力 CLI 需要在电脑登录，未切换账号");
            case -32002:throw new Problem("反重力 CLI 未找到此会话。ACP 仅支持 CLI 和 ACP 会话，不包含 App 或 IDE 的独立会话，未另开对话。");
            case -32601 when method is "session/resume" or "session/load" or "session/list":
                throw new Problem("此版本的反重力 CLI 没有开放原会话接口，请更新 CLI");
            case -32602 when method=="session/set_config_option":
                throw new Problem("反重力不支持刚选择的模型与思考程度组合，请刷新模型列表。消息未发送。");
        }
    }
    static string AgyStop(string reason)=>reason switch{
        "cancelled"=>"反重力本轮已取消",
        "max_tokens"=>"反重力达到本轮输出上限，回复可能不完整",
        "max_turn_requests"=>"反重力达到本轮调用次数上限",
        "refusal"=>"反重力没有接受本次请求",
        "end_turn"=>"反重力本轮未返回正文，请检查电脑端的模型状态",
        _=>"反重力本轮没有正常结束，未自动重发"
    };
    static readonly Regex Sensitive=new(@"password|passphrase|passcode|credential|api[- _]?key|(?:access|refresh|auth)[- _]?token|private[- _]?key|secret|bearer\s+|one.time.code|recovery.code|payment|credit.card|密码|密钥|验证码|口令|令牌|助记词|私钥|银行卡|支付凭证",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static bool SafeAgyPermission(string title,string detail,JsonElement options,string id)=>
        title.Length+detail.Length<3600&&detail is not ("null" or "{}")&&
        !Sensitive.IsMatch(title)&&!Sensitive.IsMatch(detail)&&options.EnumerateArray().Count(x=>S(x,"optionId")==id)==1;

    // Forms and tool approvals have disjoint methods, IDs, and result types.
    // Do not advertise URL mode or ask for credentials. Only expose supported
    // flat fields. Map display labels back to the schema's exact enum values.
    const string Omit="跳过此项";
    sealed record Input(string Name,string Kind,JsonElement Spec,Dictionary<string,object> Choices,bool Optional);
    static bool Has(JsonElement e,string key,out JsonElement value)=>e.TryGetProperty(key,out value)&&value.ValueKind!=JsonValueKind.Null;
    static bool Fields(JsonElement p,out AgentQuestions? form,out List<Input> inputs){
        form=null;inputs=[];
        string message=S(p,"message").Trim();
        if(message.Length is 0 or >3200||p.GetRawText().Length>50000||!p.TryGetProperty("requestedSchema",out var schema)||
           S(schema,"type")!="object"||!schema.TryGetProperty("properties",out var fields)||fields.ValueKind!=JsonValueKind.Object||
           Sensitive.IsMatch(message)||Sensitive.IsMatch(schema.ToString()))return false;
        var mandatory=new HashSet<string>();
        if(Has(schema,"required",out var required)){
            if(required.ValueKind!=JsonValueKind.Array)return false;
            foreach(var field in required.EnumerateArray()){
                if(field.ValueKind!=JsonValueKind.String||!fields.TryGetProperty(field.GetString()!,out _))return false;
                mandatory.Add(field.GetString()!);
            }
        }
        // agy 1.6 emits a oneOf selector and an alternative free-text field
        // without "required". These are alternatives, not two mandatory answers.
        bool several=fields.EnumerateObject().Skip(1).Any();
        var list=new List<object>();
        foreach(var property in fields.EnumerateObject()){
            var spec=property.Value;
            string name=property.Name,kind=S(spec,"type"),title=S(spec,"title"),desc=S(spec,"description");
            if(name.Length is 0 or >128||name!=name.Trim()||!AgentJobs.ValidPrompt(name)||inputs.Count>=12||
               inputs.Any(f=>f.Name==name)||kind is not ("string" or "boolean" or "integer" or "number" or "array")||
               Has(spec,"format",out _)||Has(spec,"pattern",out _)||
               spec.TryGetProperty("isSecret",out var secret)&&secret.ValueKind!=JsonValueKind.False)return false;
            bool multi=kind=="array",optional=several&&!mandatory.Contains(name);
            JsonElement shape=spec;
            if(multi&&(!spec.TryGetProperty("items",out shape)||shape.ValueKind!=JsonValueKind.Object||
               S(shape,"type") is not ("" or "string")))return false;
            var options=new Dictionary<string,object>();
            bool Add(string label,object value)=>label.Trim()==label&&label.Length is >0 and <=512&&options.Count<(optional?23:24)&&
                (!optional||label!=Omit)&&options.TryAdd(label,value);
            if(kind=="boolean"){Add("是",true);Add("否",false);}
            if(Has(shape,"enum",out var values)){
                if(!multi&&kind!="string"||values.ValueKind!=JsonValueKind.Array||values.GetArrayLength()==0)return false;
                bool named=Has(shape,"enumNames",out var names)&&names.ValueKind==JsonValueKind.Array&&names.GetArrayLength()==values.GetArrayLength();
                foreach(var v in values.EnumerateArray()){
                    if(v.ValueKind!=JsonValueKind.String)return false;
                    string label=named&&names[options.Count].ValueKind==JsonValueKind.String?names[options.Count].GetString()!:v.GetString()!;
                    if(!Add(label,v.GetString()!))return false;
                }
            }
            if(Has(shape,multi?"anyOf":"oneOf",out var variants)){
                if(!multi&&kind!="string"||options.Count!=0||variants.ValueKind!=JsonValueKind.Array||variants.GetArrayLength()==0)return false;
                foreach(var v in variants.EnumerateArray()){
                    string value=S(v,"const"),label=S(v,"title");
                    if(value==""||!Add(label!=""?label:value,value))return false;
                }
            }
            if(multi&&options.Count==0)return false;
            inputs.Add(new(name,kind,spec,options,optional));
            string field=title!=""?title:desc!=""?desc:name;
            string question=message==field?message:message+"\n"+field;
            if(title!=""&&desc!=""&&desc!=title&&desc!=message)question+="\n"+desc;
            if(kind is "integer" or "number")question+=kind=="integer"?"（整数）":"（数字）";
            if(multi)question+="（可多选，多个选项请用逗号分隔）";
            if(optional)question+="（可选）";
            var labels=options.Keys.ToList();if(optional)labels.Add(Omit);
            list.Add(new{id=name,question,options=labels.Select(label=>new{label,description=""})});
        }
        form=AgentQuestions.Parse(JsonSerializer.SerializeToElement(list));
        return form!=null;
    }
    static object? Answer(Input field,string answer){
        if(!AgentJobs.ValidPrompt(answer)||answer.Length>2048||Sensitive.IsMatch(answer))return null;
        var spec=field.Spec;
        bool Fits(string key,decimal value,bool minimum)=>!Has(spec,key,out var bound)||
            bound.ValueKind==JsonValueKind.Number&&bound.TryGetDecimal(out var n)&&(minimum?value>=n:value<=n);
        if(field.Kind=="array"){
            string[] labels=field.Choices.ContainsKey(answer)?[answer]:answer.Split([',','，','\n'],StringSplitOptions.TrimEntries);
            if(labels.Distinct().Count()!=labels.Length||!Fits("minItems",labels.Length,true)||!Fits("maxItems",labels.Length,false)||
               labels.Any(x=>!field.Choices.ContainsKey(x)))return null;
            return labels.Select(x=>field.Choices[x]).ToArray();
        }
        if(field.Choices.Count>0)return field.Choices.GetValueOrDefault(answer);
        if(field.Kind=="string")return Fits("minLength",answer.Length,true)&&Fits("maxLength",answer.Length,false)?answer:null;
        if(!decimal.TryParse(answer,NumberStyles.Float,CultureInfo.InvariantCulture,out var number)||
            field.Kind=="integer"&&decimal.Truncate(number)!=number||!Fits("minimum",number,true)||!Fits("maximum",number,false))return null;
        return number;
    }
    async Task AgyAsk(string method,JsonElement id,JsonElement request,CancellationToken ct){
        if(method!="session/prompt"||inquire==null||session==""||!request.TryGetProperty("params",out var p)||
           S(p,"sessionId")!=session||S(p,"mode")!="form"||p.TryGetProperty("requestId",out _)||p.TryGetProperty("url",out _)){
            await Send(new{jsonrpc="2.0",id,error=new{code=-32602,message="Unsupported elicitation mode or scope"}});
            return;
        }
        if(Fields(p,out var form,out var inputs)){
            var answers=await inquire(form!);
            ct.ThrowIfCancellationRequested();
            var content=new Dictionary<string,object>();
            bool valid=answers.Count>0&&answers.Keys.All(k=>inputs.Any(f=>f.Name==k));
            foreach(var field in inputs){
                if(field.Optional&&(!answers.TryGetValue(field.Name,out var choice)||choice==Omit||string.IsNullOrWhiteSpace(choice)))continue;
                if(!answers.TryGetValue(field.Name,out var answer)||Answer(field,answer) is not {} value){valid=false;break;}
                content.Add(field.Name,value);
            }
            if(valid&&content.Count>0){
                await Send(new{jsonrpc="2.0",id,result=new{action="accept",content}});
                Phase("已提交回答");return;
            }
            agNote=answers.Count==0?"反重力提问已跳过或超时":"回答与反重力表单选项不符，未提交";
        }else agNote="反重力请求的表单没有受支持的普通字段，未提交";
        await Send(new{jsonrpc="2.0",id,result=new{action="cancel"}});
    }
}
