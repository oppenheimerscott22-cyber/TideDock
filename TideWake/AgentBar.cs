using System.IO.Pipes;
using System.Text;
using System.Text.Json;
internal static partial class AgentJobs{
    static async Task Bar(HttpContext ctx,string owner,Func<bool> live){
        var q=ctx.Request.Query;var res=ctx.Response;
        bool read=ctx.Request.Method=="GET";
        if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
        var command=read?(q["icons"]=="1"?"icons":"list"):q["focus"].ToString();
        if(!read&&(ctx.Request.Method!="POST"||!Guid.TryParseExact(command,"N",out _))){res.StatusCode=400;return;}
        try{
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);cancel.CancelAfter(2400);
            using var pipe=new NamedPipeClientStream(".","TideLink.Dock.01."+Environment.UserName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(700,cancel.Token);
            using var wr=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
            using var rd=new StreamReader(pipe,Encoding.UTF8,false,4096,true);
            if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
            await wr.WriteLineAsync(command);
            string? reply=await rd.ReadLineAsync(cancel.Token);
            if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
            if(read&&reply is {Length:>1 and <1500000}&&reply.StartsWith('[')){
                using var doc=JsonDocument.Parse(reply);
                if(q["catalog"]=="1")await Catalog(doc.RootElement);
                else await res.WriteAsJsonAsync(new{apps=doc.RootElement});
            }else if(read&&q["catalog"]=="1")await Catalog(null);
            else if(read)res.StatusCode=503;
            else await res.WriteAsJsonAsync(new{focused=reply=="ok",requested=reply=="requested"});
        }catch(Exception)when(!res.HasStarted&&!ctx.RequestAborted.IsCancellationRequested){
            if(read&&q["catalog"]=="1")await Catalog(null);
            else res.StatusCode=503;
        }
        async Task Catalog(JsonElement? apps){
            if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
            var discovery=await DiscoverClients(ctx.RequestAborted);
            // A paired user can continue existing App conversations without
            // installing the unrelated CLI. Do not advertise new CLI tasks.
            if(discovery.Missing.Contains("agy")&&AgentSources.SyncEnabled(Path.Combine(Home,"Link"),owner)&&AgentAgyApp.Running())
                discovery=discovery with{Missing=discovery.Missing.Where(x=>x!="agy").ToArray()};
            if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
            await res.WriteAsJsonAsync(new{apps=apps??JsonSerializer.SerializeToElement(Array.Empty<string>()),
                dockAvailable=apps!=null,missing=discovery.Missing,pending=discovery.Pending});
        }
    }
    internal static Task<AgentDiscovery.Result> DiscoverClients(CancellationToken token)=>
        AgentDiscovery.Find(Labels.Keys,ClientPath,AgentClients.Script,token);
}
