using System;
using System.Threading;
using System.Threading.Tasks;

namespace TidePanel;

// The saved fixed route is authoritative. A failed proof never switches the
// user's public exposure or invalidates a phone. An empty route is automatic.
internal static class SmartConnect {
    internal enum Decision { Retry, Reconnected, Pair }
    internal static Decision AfterProof(string selected,string? now,string initialPhone,string currentPhone,
                                       bool replace,string origin,string currentOrigin){
        if(origin.Length==0||selected!=now||initialPhone!=currentPhone||origin!=currentOrigin||
           selected!=""&&selected!=origin)return Decision.Retry;
        return initialPhone!=""&&!replace?Decision.Reconnected:Decision.Pair;
    }
    internal static async Task<string> ReadyAsync(string selected,Func<Task> ensureQuick,
        Func<(string Origin,bool Live)> status,Func<bool> alive,Action<string> note,CancellationToken ct,
        Func<string,CancellationToken,Task<string>>? proof=null,Func<int,CancellationToken,Task>? wait=null){
        wait??=Task.Delay;
        bool quick=selected=="";
        proof??=quick?FixedLink.VerifyQuickAsync:FixedLink.VerifyAsync;
        ct.ThrowIfCancellationRequested();
        if(quick)await ensureQuick();
        // Don't relaunch an active tunnel on DNS propagation delays. Re-read
        // the current address so we can follow a recovery already in flight.
        for(int attempt=0;attempt<(quick?4:3);attempt++){
            ct.ThrowIfCancellationRequested();
            string origin=selected;
            if(quick){
                for(int tick=0;;tick++){
                    ct.ThrowIfCancellationRequested();
                    var entry=status();
                    if(entry.Live&&entry.Origin!=""){origin=entry.Origin;break;}
                    if(tick>=60||!alive())return "";
                    if(tick%4==0)note("正在准备免账号公网连接…");
                    await wait(500,ct);
                }
            }
            note(attempt==0?"正在验证是否连回这台电脑…":"正在重试连接 · "+(attempt+1));
            var error=await proof(origin,ct);
            ct.ThrowIfCancellationRequested();
            var after=status();
            if(error==""&&after.Origin==origin&&(!quick||after.Live))return origin;
            if(error.StartsWith("该地址没有",StringComparison.Ordinal)||error.StartsWith("入口返回 403",StringComparison.Ordinal))break;
            if(attempt+1<(quick?4:3))await wait(900*(attempt+1),ct);
        }
        return "";
    }
}
