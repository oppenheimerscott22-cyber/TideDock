using System.Text.Json;

// One live, non-secret questionnaire per turn. Answers never authorize tools.
internal sealed class AgentQuestions {
    internal sealed record Option(string Label,string Description);
    internal sealed record Field(string Id,string Question,Option[] Options);
    internal readonly string Ticket=AgentLedger.NewId();
    internal readonly Field[] Fields;
    internal readonly TaskCompletionSource<Dictionary<string,string>> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    AgentQuestions(Field[] fields){Fields=fields;}
    static string Text(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()?.Trim()??"":"";
    internal static AgentQuestions? Parse(JsonElement list){
        if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength() is <1 or >12||list.GetRawText().Length>50000)return null;
        var fields=new List<Field>();
        foreach(var q in list.EnumerateArray()){
            var id=Text(q,"id");var text=Text(q,"question");
            if(id.Length is 0 or >128||fields.Any(f=>f.Id==id)||text.Length is 0 or >4000||!AgentJobs.ValidPrompt(text)
                ||q.TryGetProperty("isSecret",out var secret)&&secret.ValueKind!=JsonValueKind.False)return null;
            var opts=new List<Option>();
            if(q.TryGetProperty("options",out var values)&&values.ValueKind!=JsonValueKind.Null){
                if(values.ValueKind!=JsonValueKind.Array||values.GetArrayLength()>24)return null;
                foreach(var opt in values.EnumerateArray()){
                    string label=Text(opt,"label"),detail=Text(opt,"description");
                    if(label.Length is 0 or >512||detail.Length>1600||!AgentJobs.ValidPrompt(label))return null;
                    opts.Add(new(label,detail));
                }
            }
            fields.Add(new(id,text,opts.ToArray()));
        }
        return new(fields.ToArray());
    }
    internal bool Respond(string ticket,JsonElement body){
        if(ticket!=Ticket||body.ValueKind!=JsonValueKind.Object)return false;
        var answers=new Dictionary<string,string>();
        foreach(var prop in body.EnumerateObject()){
            if(prop.Value.ValueKind!=JsonValueKind.String||!Fields.Any(f=>f.Id==prop.Name))return false;
            var value=prop.Value.GetString()!.Trim();
            if(value.Length>2048||!AgentJobs.ValidPrompt(value)||!answers.TryAdd(prop.Name,value))return false;
        }
        return (answers.Count==0||answers.Count==Fields.Length)&&Result.TrySetResult(answers);
    }
}
internal static partial class AgentJobs {
    static async Task<Dictionary<string,string>> AskUser(PhoneJob row,AgentQuestions form,Func<bool> live,CancellationToken token){
        Slot? slot;
        lock(gate){
            slot=For(row.Request);
            if(!live()||slot==null||!slot.Accepts(row)||slot.Stop.IsCancellationRequested||slot.Form!=null||slot.Decision!=null)return [];
            slot.Form=form;
            Report(slot.Row with {Detail="等待你在手机上回答"});
        }
        try{
            var answers=await form.Result.Task.WaitAsync(TimeSpan.FromMinutes(15),token);
            return live()&&!token.IsCancellationRequested?answers:[];
        }catch(TimeoutException){return [];}
        finally{
            lock(gate){
                slot.Form=null;
                if(slot.Row.Busy)Report(slot.Row with {Detail="正在继续处理"});
            }
        }
    }
    static async Task Respond(HttpContext ctx,string rid,string owner,long epoch,Func<bool> live){
        var req=ctx.Request;
        if(req.ContentLength is not (>0 and <=131072)||!live()){ctx.Response.StatusCode=400;return;}
        try{
            using var doc=await JsonDocument.ParseAsync(req.Body,new JsonDocumentOptions{MaxDepth=3},ctx.RequestAborted);
            lock(gate){
                var slot=For(rid);
                ctx.Response.StatusCode=slot is {Form:not null}&&slot.Key.Matches(owner,epoch,req.Query)&&slot.Row.Busy&&live()&&!slot.Stop.IsCancellationRequested
                    &&slot.Form.Respond(req.Query["answer"].ToString(),doc.RootElement)?202:409;
            }
        }catch(JsonException){ctx.Response.StatusCode=400;}
    }
}
