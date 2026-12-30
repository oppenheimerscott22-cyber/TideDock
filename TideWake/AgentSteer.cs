using System.Security.Cryptography;
using System.Text;

internal static partial class AgentJobs {
    // One short-lived mailbox per acknowledged app-server turn. A follow-up
    // question may start a new turn under the same phone request, so address
    // the mailbox with a fresh opaque key, never a phone-supplied Codex id.
    internal sealed class Steering : IDisposable {
        sealed record Delivery(string Hash,TaskCompletionSource<int> Reply);
        readonly Dictionary<string,Delivery> receipts=new(StringComparer.Ordinal);
        readonly Slot slot;
        Func<bool>? active;
        TaskCompletionSource wake=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Delivery? current;
        string text="",sent="";
        long expires;
        internal readonly string Key=AgentLedger.NewId();
        Steering(Slot slot,Func<bool> active){this.slot=slot;this.active=active;}

        internal static Steering? Open(PhoneJob row,Func<bool> active){
            lock(gate){
                if(row.Agent!="codex"||row.FromPc||row.DesktopQueue||For(row.Request) is not {} s||
                   !s.Accepts(row)||s.Row.Status!="running"||s.Stop.IsCancellationRequested||
                   !Trusted(row.Owner)||!active())return null;
                s.Steer?.Dispose();
                var box=s.Steer=new Steering(s,active);
                s.Publish(s.Row);
                return box;
            }
        }
        // Called under AgentJobs.gate. No web handler writes to the subprocess.
        bool Live=>active!=null&&slot.Steer==this&&For(slot.Key.Request)==slot&&slot.Row.Status=="running"&&
            !slot.Row.DesktopQueue&&!slot.Stop.IsCancellationRequested&&slot.Decision==null&&slot.Form==null&&
            slot.Row.Challenge==""&&active();
        int Used=>slot.Row.Supplements?.Sum(s=>s.Length)??0;
        internal bool Available=>current==null&&receipts.Count<32&&Used<131072&&Live;
        internal Task<int> Submit(string id,string prompt){
            var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt)));
            if(receipts.TryGetValue(id,out var seen))return seen.Hash==hash?seen.Reply.Task:Task.FromResult(409);
            if(!Available)return Task.FromResult(409);
            if(Used+prompt.Length>131072)return Task.FromResult(413);
            current=new Delivery(hash,new(TaskCreationOptions.RunContinuationsAsynchronously));
            receipts.Add(id,current);
            expires=Environment.TickCount64+8000;
            text=prompt;
            slot.Publish(slot.Row);
            wake.TrySetResult();
            return current.Reply.Task;
        }
        internal Task Signal{get{lock(gate)return wake.Task;}}
        internal string Take(){
            lock(gate){
                if(text=="")return "";
                wake=new(TaskCreationOptions.RunContinuationsAsynchronously);
                if(!Live||!Trusted(slot.Key.Owner)||Environment.TickCount64>=expires){Finish(409);return "";}
                sent=text;text="";
                return sent;
            }
        }
        internal void Finish(int status){
            lock(gate){
                if(current==null)return;
                if(status is 408 or 422)active=null;
                if(slot.Steer==this&&slot.Row.Busy){
                    var row=slot.Row;
                    if(status==200&&sent!="")row=row with{Supplements=[..row.Supplements??[],sent]};
                    slot.Publish(row);
                }
                current.Reply.TrySetResult(status);
                current=null;text=sent="";
            }
        }
        public void Dispose(){
            lock(gate){
                if(active==null)return;
                active=null;
                // A written request without a matching receipt is ambiguous.
                // Never move it to the next turn or submit it as a fresh task.
                if(current!=null)Finish(text==""?408:409);
                else if(slot.Steer==this&&slot.Row.Busy)slot.Publish(slot.Row);
            }
        }
    }

    static async Task Supplement(HttpContext ctx,string owner,long epoch,Func<bool> live){
        var r=ctx.Request;var res=ctx.Response;var q=r.Query;
        string rid=q["request"].ToString(),id=q["steer"].ToString(),key=q["steerTurn"].ToString();
        if(r.Method!="POST"||r.ContentLength is not (>0 and <=131072)||q.Count!=6||
           q["agent"]!="codex"||q["engine"]!=AgentClients.Engine("codex")||
           !AgentLedger.Valid(rid)||!AgentLedger.Valid(id)||id==rid||!AgentLedger.Valid(key)||
           !AgentLedger.Valid(q["thread"].ToString())){res.StatusCode=400;return;}
        if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
        string prompt;
        using var reader=new StreamReader(r.Body,new UTF8Encoding(false,true),false);
        try{prompt=(await reader.ReadToEndAsync(ctx.RequestAborted)).Replace("\r\n","\n").Trim();}
        catch(DecoderFallbackException){res.StatusCode=400;return;}
        if(!ValidPrompt(prompt)){res.StatusCode=400;return;}
        Task<int> outcome;
        lock(gate){
            var slot=For(rid);
            if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
            if(slot?.Steer is not {} box||box.Key!=key||!slot.Key.Matches(owner,epoch,q)){res.StatusCode=409;return;}
            outcome=box.Submit(id,prompt);
        }
        int status;
        try{status=await outcome.WaitAsync(TimeSpan.FromSeconds(9),ctx.RequestAborted);}
        catch(TimeoutException){status=408;}
        if(!live()||!Trusted(owner)){res.StatusCode=403;return;}
        res.StatusCode=status;
        await res.WriteAsJsonAsync(new{status=status switch{200=>"accepted",408=>"unconfirmed",422=>"rejected",_=>"conflict"},steer=id});
    }
}
