using System.Security.Cryptography;
using System.Text;
using System.Net;
var keyPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","phone.key");
Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
if(args.Length==1&&args[0]=="--window-bindings"){
    // Used only by the local settings form. Never send device identifiers or keys to the form.
    if(!OperatingSystem.IsWindows())return;
    try{
        var fields=File.ReadAllText(Path.ChangeExtension(keyPath,"session")).Trim().Split(':');
        if(fields.Length is not (2 or 3)||!long.TryParse(fields[0],out var until)||until<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())return;
        if(fields.Length==3&&fields[2]!=Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters","BootId",null)?.ToString())return;
        foreach(var keyId in new[]{"agy","buddycn","buddyglobal"}){
            var file=Target.All[keyId].File;
            if(Path.IsPathFullyQualified(file)&&File.Exists(file))
                Console.WriteLine(keyId+":"+AgentWindow.Binding(fields[1],keyId,file));
        }
    }catch{}
    return;
}
if(!File.Exists(keyPath))File.WriteAllText(keyPath,Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
var key=File.ReadAllText(keyPath).Trim();
if(key.Length!=64)throw new InvalidDataException();
if(args.Contains("--check")){
    foreach(var t in Target.All.Values)Console.WriteLine(t.Label+" "+t.Status());
    return;
}
var b=WebApplication.CreateBuilder();
b.Logging.ClearProviders();
b.WebHost.ConfigureKestrel(o=>{o.Listen(IPAddress.Loopback,48176);o.Limits.MaxRequestBodySize=1024;});
var app=b.Build();
var recovery=new LinkRecovery(Path.GetDirectoryName(keyPath)!);
AgentJobs.Ledger.Recover();
var pairPath=Path.ChangeExtension(keyPath,"pair");
var gate=new object();
var exporting=new SemaphoreSlim(1,1);
long historyReady=0;
var sessionFile=Path.ChangeExtension(keyPath,"session");
var bootId=OperatingSystem.IsWindows()?Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters","BootId",null)?.ToString():null;
bootId??=Guid.NewGuid().ToString();
string Fingerprint(string auth)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(auth)));
bool Authorized(string auth){
    if(CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth),Encoding.UTF8.GetBytes("Bearer "+key)))return true;
    if(auth.Length!=71||!auth.StartsWith("Bearer "))return false;
    lock(gate)try{
        var record=File.ReadAllText(sessionFile).Split(':');
        return (record.Length==2||record.Length==3&&record[2]==bootId)&&long.TryParse(record[0],out var end)&&end>DateTimeOffset.UtcNow.ToUnixTimeSeconds()&&CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(record[1]),Encoding.ASCII.GetBytes(Fingerprint(auth)));
    }catch(IOException){return false;}
}
app.MapPost("/pair",(HttpContext c)=>{
    var auth=c.Request.Headers.Authorization.ToString();
    if(!auth.StartsWith("Pair ")||auth.Length!=69)return Results.Unauthorized();
    lock(gate){
        try{
            var digest=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(auth[5..])));
            bool remember=false,bootOnly=false;
            using(var f=new FileStream(pairPath,FileMode.Open,FileAccess.Read,FileShare.None)){
                using var reader=new StreamReader(f);
                var fields=reader.ReadToEnd().Split(':');
                remember=fields.Length==3&&fields[2]=="keep";
                bootOnly=fields.Length==3&&fields[2]=="boot";
                if((!remember&&!bootOnly&&fields.Length!=2)||!long.TryParse(fields[0],out var expires)||expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()||fields[1]!=digest)return Results.Unauthorized();
            }
            File.Delete(pairPath);
            var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            long end=remember||bootOnly?long.MaxValue:DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds();
            File.WriteAllText(sessionFile+".new",end+":"+Fingerprint("Bearer "+token)+(bootOnly?":"+bootId:""));
            File.Move(sessionFile+".new",sessionFile,true);
            AgentWindow.ForgetAll(Path.Combine(Path.GetDirectoryName(sessionFile)!,"Link"));
            c.Response.Headers["X-Tide-Pair"]=bootOnly?"boot":remember?"keep":"temporary";
            return Results.Text(token);
        }catch(IOException){return Results.Unauthorized();}
    }
});
app.Use(async (ctx,next)=>{
    ctx.Response.Headers.CacheControl="no-store";
    ctx.Response.Headers["Referrer-Policy"]="no-referrer";
    ctx.Response.Headers["Content-Security-Policy"]="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'";
    // Compare responses at loopback and the proposed public endpoint. This is
    // not a login and cannot yield a bearer, a pairing code or a stable id.
    if(ctx.Request.Method=="GET"&&ctx.Request.Path.Value is string check&&
       check.Length==46&&check.StartsWith("/origin-check/",StringComparison.Ordinal)&&
       check.AsSpan(14).IndexOfAnyExcept("0123456789ABCDEF")<0){
        await ctx.Response.WriteAsync(Convert.ToHexString(HMACSHA256.HashData(Encoding.ASCII.GetBytes(key),
            Encoding.ASCII.GetBytes("tide-origin-check-v1:"+check[14..]))));return;
    }
    if(ctx.Request.Method=="GET"&&ctx.Request.Path.Value is string path&&System.Text.RegularExpressions.Regex.IsMatch(path,@"^/locator/[A-F0-9]{32}$")){
        try{
            var fields=File.ReadAllText(sessionFile).Trim().Split(':');
            if(fields.Length is 2 or 3&&long.TryParse(fields[0],out var expiry)&&expiry>DateTimeOffset.UtcNow.ToUnixTimeSeconds()&&(fields.Length==2||fields[2]==bootId)){
                await ctx.Response.WriteAsync(Convert.ToHexString(Locator.Derive(fields[1],"proof:"+path[9..])));return;
            }
        }catch(IOException){}
        ctx.Response.StatusCode=404;return;
    }
    if(ctx.Request.Path!="/" && ctx.Request.Path!="/pair" && !Authorized(ctx.Request.Headers.Authorization.ToString())){
        ctx.Response.StatusCode=401;return;
    }
    if(ctx.Request.Path.StartsWithSegments("/link")){
        var auth=ctx.Request.Headers.Authorization.ToString();
        if(!Authorized(auth)||auth=="Bearer "+key){ctx.Response.StatusCode=403;return;}
        if(ctx.Request.Path=="/link/state"){
            var deviceId=Fingerprint(auth);
            recovery.Received(ctx.Request.Host.Host,deviceId);
            var notice=recovery.RouteNotice(ctx.Request.Host.Host,deviceId);
            if(notice.Length!=0)ctx.Response.Headers["X-Tide-Route"]=notice;
            if(ctx.Request.Method=="GET"&&ctx.Request.Headers["X-Tide-Fast"]=="1"){
                ctx.Response.Headers["X-Tide-Reserve"]=recovery.ReserveNotice(ctx.Request.Host.Host,deviceId);
                ctx.Response.Headers.CacheControl="private, no-store";
            }
            ctx.Items["peerId"]=Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),"TideWake-sync-id-v1"u8));
            ctx.Items["locator"]=Locator.Endpoint(Path.GetDirectoryName(keyPath)!);
        }
        if(ctx.Request.Path=="/link/task"){
            if(ctx.Request.Method=="POST"&&ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {} size)size.MaxRequestBodySize=12*1024*1024;
            var links=Path.Combine(Path.GetDirectoryName(keyPath)!,"Link");
            var id=Fingerprint(auth);
            recovery.Received(ctx.Request.Host.Host,id);
            var lease=AgentAccess.Current(links,id);
            var epoch=lease.Epoch;
            bool Live()=>lease.Allowed&&Authorized(auth)&&lease==AgentAccess.Current(links,id);
            if(!Live()){ctx.Response.StatusCode=403;return;}
            bool CanResume()=>Live()&&AgentSources.Enabled(id);
            await AgentJobs.Handle(ctx,id,epoch,Live,CanResume);return;
        }
        var owner=Fingerprint(auth);
        ctx.Items["isCurrent"]=(Func<bool>)(()=>Authorized(auth));
        if(ctx.Request.Path=="/link/conversations"){
            bool CanSync()=>Authorized(auth)&&AgentSources.Enabled(owner);
            if(ctx.Request.Method!="POST"||!CanSync()){ctx.Response.StatusCode=403;return;}
            // A cold Antigravity ACP handshake must not block all other providers' reads.
            if(ctx.Request.Query["source"].ToString() is "agy" or "others"){
                await AgentArchive.Warm(ctx.RequestAborted,focused:ctx.Request.Query["source"]=="agy"&&ctx.Request.Query["id"].Count>0);
                if(!CanSync()){ctx.Response.StatusCode=403;return;}
            }
            if(!await exporting.WaitAsync(3000,ctx.RequestAborted)){ctx.Response.StatusCode=429;return;}
            try{
                if(AgentJobs.Known(ctx.Request.Query["source"].ToString())||ctx.Request.Query["source"]=="others"){
                    var source=ctx.Request.Query["source"].ToString();
                    string conversation=ctx.Request.Query["id"].ToString();
                    string revision=ctx.Request.Query["revision"].ToString();
                    if(revision.Length>64||revision.Any(ch=>!char.IsAsciiHexDigit(ch))){ctx.Response.StatusCode=400;return;}
                    if(conversation.Length>0&&!System.Text.RegularExpressions.Regex.IsMatch(conversation,"^[A-F0-9]{32}$")){ctx.Response.StatusCode=400;return;}
                    if(!CanSync()){ctx.Response.StatusCode=403;return;}
                    var result=await Task.Run(()=>AgentJobs.Ledger.Feed(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),owner,source,conversation,ctx.RequestAborted,known:revision),ctx.RequestAborted);
                    if(!CanSync()){ctx.Response.StatusCode=403;return;}
                    await ctx.Response.WriteAsJsonAsync(result,ctx.RequestAborted);return;
                }
                if(ctx.Request.Query.ContainsKey("source")){ctx.Response.StatusCode=400;return;}
                if(Environment.TickCount64<historyReady){ctx.Response.StatusCode=429;return;}
                historyReady=Environment.TickCount64+30000;
                var text=await Task.Run(()=>TidePanel.TideHistory.Render(out _),ctx.RequestAborted);
                if(!CanSync()){ctx.Response.StatusCode=403;return;}
                ctx.Response.ContentType="text/plain; charset=utf-8";
                await ctx.Response.WriteAsync(text,ctx.RequestAborted);
            }finally{exporting.Release();}
            return;
        }
        if(ctx.Request.Path=="/link/state"){
            ctx.Items["agentTrust"]=AgentJobs.Trusted(owner);
            var grant=AgentAccess.Current(Path.Combine(Path.GetDirectoryName(keyPath)!,"Link"),owner);
            ctx.Items["activity"]=grant.Allowed?AgentJobs.Recent(owner,grant.Epoch.Ticks):Array.Empty<object>();
            ctx.Items["sync"]=AgentSources.Enabled(owner);
        }
        if(ctx.Request.Path=="/link/close"&&ctx.Request.Method=="POST"&&ctx.Request.Query["files"]=="1"){
            var folder=Path.Combine(Path.GetDirectoryName(keyPath)!,"Link");
            if(!Authorized(auth)){ctx.Response.StatusCode=403;return;}
            foreach(var leaf in new[]{"history-allow","accepted","invite","request"}){
                var file=Path.Combine(folder,leaf);
                if(File.Exists(file)&&File.ReadAllText(file)==owner)File.Delete(file);
            }
            ctx.Response.StatusCode=204;return;
        }
        if(ctx.Request.Path=="/link/close"&&ctx.Request.Method=="POST"&&AgentJobs.Trusted(owner)){
            var folder=Path.Combine(Path.GetDirectoryName(keyPath)!,"Link");
            foreach(var leaf in new[]{"agent-native","agent-allow","history-allow","accepted","invite","request"})File.Delete(Path.Combine(folder,leaf));
            AgentWindow.ForgetAll(folder);
            ctx.Response.StatusCode=204;return;
        }
        await Relay.Handle(ctx,owner,Path.GetDirectoryName(keyPath)!);
        return;
    }
    await next();
});
app.MapGet("/",()=>Results.Content("""
<!doctype html><html lang=zh-CN><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>潮汐 · 远程唤起</title>
<style>body{margin:9vh auto;width:88%;max-width:430px;background:#0b1019;color:#eef5ff;font:16px system-ui}small,p{color:#a6b8cf;line-height:1.7}section{display:flex;align-items:center;justify-content:space-between;padding:18px;background:#182231;border:1px solid #334055;margin:12px 0;border-radius:22px}button,input{padding:12px 16px;border:none;border-radius:24px;font:inherit;background:#aff4df;color:#08261e}input{width:55%;background:white}button:disabled{opacity:.5}h1{font-size:26px}</style>
<small>TIDE　/　LINK</small><h1>潮汐互联</h1><p>应用唤起 · 电脑须在线</p>
<form><input type=password placeholder="输入本机配对密钥" autocomplete=off> <button>连接</button></form>
<main></main><p id=msg role=status></p><small>只启动应用，不更改代理或 VPN。已运行不代表远程连接已就绪。</small>
<script>
let form=document.querySelector('form'),main=document.querySelector('main'),msg=document.querySelector('#msg'),key=sessionStorage.tide||localStorage.tideDevice||'';
async function load(id){
try{
let r=await fetch(id?'/start/'+id:'/status',{method:id?'POST':'GET',headers:{Authorization:'Bearer '+key},signal:AbortSignal.timeout(10000)});
if(!r.ok){form.hidden=false;main.replaceChildren();msg.textContent='请检查配对密钥';return}
if(id){msg.textContent=await r.text();setTimeout(()=>load(),4000);return}
sessionStorage.tide=key;form.hidden=true;main.replaceChildren();
for(let [id,v] of Object.entries(await r.json())){
let row=document.createElement('section'),name=document.createElement('div'),s=document.createElement('small'),btn=document.createElement('button');
s.textContent=v.status;name.append(v.label,document.createElement('br'),s);btn.textContent='启动';btn.disabled=['已运行','未安装'].includes(v.status);
btn.onclick=()=>{if(confirm('启动 '+v.label+'？')){btn.disabled=true;load(id)}};row.append(name,btn);main.append(row)}
let b=document.createElement('button');b.textContent='刷新状态';b.onclick=()=>{msg.textContent='';load()};main.append(b)
}catch{msg.textContent='电脑连接中断，请检查穿透连接并刷新页面'}}
form.onsubmit=e=>{e.preventDefault();key=form.elements[0].value.trim();form.reset();msg.textContent='';load()};
async function pair(){
 const code=location.hash.slice(6);history.replaceState(null,'','/');
 try{
 const r=await fetch('/pair',{method:'POST',headers:{Authorization:'Pair '+code},redirect:'error',signal:AbortSignal.timeout(12000)});
 if(!r.ok)throw Error();key=await r.text();localStorage.removeItem('tideDevice');
 if(['keep','boot'].includes(r.headers.get('X-Tide-Pair')))localStorage.tideDevice=key;
 await load()
 }catch{msg.textContent='配对失败，请重新生成二维码并扫描。'}
}
if(location.hash.startsWith('#pair='))pair();else if(key)load()
</script></html>
""","text/html; charset=utf-8"));
app.MapGet("/status",()=>Target.All.ToDictionary(x=>x.Key,x=>new{x.Value.Label,Status=x.Value.Status(),
    CommandLine=x.Key switch{
        "dsh"=>File.Exists(LocalApps.Find("node",@"nodejs\node.exe"))&&File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"npm\node_modules\@deepseek-ai\dsh\lib\bin.js")),
        "opencode"=>File.Exists(LocalApps.Find("opencode",@"OpenCode\bin\opencode2.exe")),
        _=>false}}));
app.MapPost("/start/{id}",(string id)=>Target.All.TryGetValue(id,out var t)?Results.Text(t.Launch()):Results.NotFound());
// Never expose an unrelated listener when the local port is already occupied.
app.Lifetime.ApplicationStarted.Register(()=>{
    _=recovery.Run(app.Lifetime.ApplicationStopping);
    _=Task.Run(()=>recovery.RunStandby(app.Lifetime.ApplicationStopping));
});
_=AgentJobs.Desk(app.Lifetime.ApplicationStopping);
app.Run();
