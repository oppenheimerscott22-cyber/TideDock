using System.IO;
using static AI_Island.Services.LinkSession;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AI_Island.Services;

internal sealed class TideLink : IAsyncDisposable {
    internal const long Max=64*1024*1024;
    internal sealed record Offer(string Path,string Name,long Length,DateTime Stamp);
    internal volatile Offer? Outgoing;
    internal volatile string OutText="";
    internal volatile string ReceivedText="";
    internal volatile string? Pending;
    internal volatile string IncomingName="";
    internal volatile bool Paired,MediaAccess,StatsAccess;
    internal Action<string>? Notify;
    internal Func<int,Task<bool>>? Control;
    internal string Address {get;private set;}="";
    internal string Fingerprint {get;private set;}="";
    readonly string invite=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal string Url=>Address+"/#"+invite;
    internal string Pin {get;private set;}="";
    readonly object gate=new();
    string peer="";
    long deadline,expires;
    int uploading,active;
    volatile bool closed;
    WebApplication? server;
    X509Certificate2? certificate;
    readonly CancellationTokenSource stop=new();
    internal static IEnumerable<IPAddress> Addresses(){
        foreach(var n in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up &&
            n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .OrderByDescending(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211))
        foreach(var u in n.GetIPProperties().UnicastAddresses){
            if(u.Address.AddressFamily!=AddressFamily.InterNetwork)continue;
            var b=u.Address.GetAddressBytes();
            if(b[0]==10 || b[0]==172 && b[1]>=16 && b[1]<=31 || b[0]==192 && b[1]==168)yield return u.Address;
        }
    }
    internal async Task Start(IPAddress ip){
        using var rsa=RSA.Create(2048);
        var req=new CertificateRequest("CN=Tide Link",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(ip);req.CertificateExtensions.Add(san.Build());
        using var generated=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2),DateTimeOffset.UtcNow.AddHours(2));
        var pfx=generated.Export(X509ContentType.Pfx);
        try{certificate=X509CertificateLoader.LoadPkcs12(pfx,"",X509KeyStorageFlags.UserKeySet);}finally{CryptographicOperations.ZeroMemory(pfx);}
        Fingerprint=certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ApplicationName=typeof(TideLink).Assembly.GetName().Name,ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>{
            k.Limits.MaxConcurrentConnections=10;k.Limits.MaxRequestBodySize=Max;
            k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(8);
            k.Listen(ip,0,l=>l.UseHttps(certificate));
        });
        using var src=typeof(TideLink).Assembly.GetManifestResourceStream("Tide.Link.html")!;
        string page=new StreamReader(src).ReadToEnd();
        server=builder.Build();
        server.Run(async ctx=>{
            var r=ctx.Request;var h=ctx.Response.Headers;
            h.CacheControl="no-store";h["X-Content-Type-Options"]="nosniff";
            h["Content-Security-Policy"]="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            h["Referrer-Policy"]="same-origin";
            if(!r.IsHttps||Address!="https://"+r.Host.Value||closed){ctx.Response.StatusCode=403;return;}
            if(r.Path=="/" && HttpMethods.IsGet(r.Method)){
                ctx.Response.ContentType="text/html; charset=utf-8";await ctx.Response.WriteAsync(page);return;
            }
            if(!HttpMethods.IsPost(r.Method)||r.Headers.Origin!=Address){ctx.Response.StatusCode=403;return;}
            var key=r.Headers["X-Device"].ToString();
            if(key.Length!=64 || !key.All(Uri.IsHexDigit)){ctx.Response.StatusCode=403;return;}
            long now=Environment.TickCount64;
            if(r.Path=="/pair"){
                lock(gate){
                    if(now>=deadline||Paired||r.Headers["X-Invite"]!=invite||peer!=""&&peer!=key){ctx.Response.StatusCode=403;return;}
                    if(peer==""){peer=key;Pin=RandomNumberGenerator.GetInt32(100000,1000000).ToString();Notify?.Invoke("配对码 "+Pin+" · 请核对手机");}
                }
                await ctx.Response.WriteAsync(Pin);return;
            }
            if(!Paired||key!=peer||now>=expires){ctx.Response.StatusCode=403;return;}
            if(r.Path=="/state"){
                var f=Outgoing;
                await ctx.Response.WriteAsJsonAsync(new{file=f?.Name,text=OutText,media=MediaAccess,stats=StatsAccess?Stats():null});return;
            }
            if(r.Path=="/music"&&MediaAccess&&int.TryParse(r.Headers["X-Action"],out var direction)&&direction is >=-1 and <=1&&Control!=null){
                if(Interlocked.Exchange(ref active,1)!=0){ctx.Response.StatusCode=429;return;}
                try{if(!await Control(direction))ctx.Response.StatusCode=409;await Task.Delay(300);}
                finally{active=0;}return;
            }
            if(r.Path=="/text"&&r.ContentLength is >0 and <=32768){
                using var reader=new StreamReader(r.Body);ReceivedText=await reader.ReadToEndAsync(stop.Token);
                Notify?.Invoke("已收到手机文字 · 点击复制");return;
            }
            if(r.Path=="/download"&&Outgoing is {} offer){
                if(Uri.UnescapeDataString(r.Headers["X-Name"].ToString())!=offer.Name){ctx.Response.StatusCode=409;return;}
                var f=new FileInfo(offer.Path);
                if(!f.Exists||f.Length!=offer.Length||f.LastWriteTimeUtc!=offer.Stamp||f.Attributes.HasFlag(FileAttributes.ReparsePoint)){ctx.Response.StatusCode=409;return;}
                ctx.Response.ContentType="application/octet-stream";
                await ctx.Response.SendFileAsync(offer.Path,0,offer.Length,stop.Token);return;
            }
            if(r.Path=="/upload"&&r.ContentLength is >0 and <=Max){
                if(Pending!=null||Interlocked.Exchange(ref uploading,1)!=0){ctx.Response.StatusCode=409;return;}
                string tmp=Path.Combine(Path.GetTempPath(),"tide-"+Guid.NewGuid().ToString("N")+".tmp");
                try{
                    string name=Uri.UnescapeDataString(r.Headers["X-Name"].ToString());
                    if(name.Length is 0 or >150 ||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name.Trim()!=name||name.Any(c=>char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)){ctx.Response.StatusCode=400;return;}
                    await using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                        await r.Body.CopyToAsync(file,stop.Token);
                        if(file.Length!=r.ContentLength)throw new IOException();
                    }
                    lock(gate){
                        if(closed||Pending!=null){ctx.Response.StatusCode=409;return;}
                        IncomingName=name;Pending=tmp;tmp="";
                    }
                    Notify?.Invoke("手机发来："+name+" · 等待另存");
                }finally{if(tmp!="")try{File.Delete(tmp);}catch{} uploading=0;}
                return;
            }
            ctx.Response.StatusCode=400;
        });
        await server.StartAsync(stop.Token);
        Address=server.Urls.Single();deadline=Environment.TickCount64+120000;
    }
    internal bool Accept(){
        lock(gate){
            if(closed||Paired||peer==""||Environment.TickCount64>=deadline)return false;
            expires=Environment.TickCount64+1800000;Paired=true;return true;
        }
    }
    internal bool Expired=>Address!=""&&Environment.TickCount64>=(Paired?expires:deadline);
    internal void Clear(){
        lock(gate){if(Pending is {} f){if(!synced)File.Delete(f);synced=false;Pending=null;}}
    }
    string shared="",ticket="";
    Offer? last;
    bool synced;
    internal bool Joined=>shared!="";
    internal static string Folder(string name){
        var path=Link(name);
        Directory.CreateDirectory(path);
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException("请选择普通互联目录");
        return path;
    }
    string mobileId="";
    DateTime sent;
    internal void SendMobile(string task){
        if(!Joined||Key()!=shared)throw new IOException("请先连接手机");
        if(task.Length is <1 or >300)throw new IOException("请输入 1 到 300 字");
        if(mobileId!="")throw new IOException("请等待上一条任务结束");
        var id=Guid.NewGuid().ToString("N");
        File.WriteAllText(Link("mobile.new"),shared+"\n"+id+"\n"+task);
        File.Move(Link("mobile.new"),Link("mobile.req"),true);
        mobileId=id;sent=DateTime.UtcNow;
    }
    internal string? MobileReply(){
        if(mobileId=="")return null;
        var file=Link("reply-"+mobileId);
        if(!File.Exists(file)&&DateTime.UtcNow<sent.AddMinutes(5))return null;
        var text=File.Exists(file)?File.ReadAllText(file):"等待超时，请确认手机潮汐在前台。";
        CancelMobile();return text;
    }
    internal void CancelMobile(){
        if(mobileId=="")return;
        File.Delete(Link("mobile.req"));File.Delete(Link("reply-"+mobileId));mobileId="";
    }
    internal void Detach(){
        if(!Joined)return;
        try{CancelMobile();}catch(IOException){}
        shared="";Paired=MediaAccess=StatsAccess=false;
        Outgoing=null;OutText=ReceivedText="";
        try{File.Delete(Link("desk.json"));}catch{}
        Clear();
    }
    internal void Poll(){
        if(closed||server!=null)return;
        var key=Key();
        if(shared!=key){Detach();if(key=="")return;shared=key;Paired=true;Notify?.Invoke("已连接手机 · 可以收发文件和文字");}
        if(!Joined)return;
        var f=Outgoing;
        if(last!=f){last=f;ticket=Guid.NewGuid().ToString("N");}
        var data=new{Key=key,Text=OutText,Media=MediaAccess,Stats=StatsAccess?Stats():null,Path=f?.Path,Name=f?.Name,Size=f?.Length??0,Stamp=f?.Stamp.Ticks??0,Ticket=ticket};
        File.WriteAllText(Link("desk.new"),System.Text.Json.JsonSerializer.Serialize(data));
        File.Move(Link("desk.new"),Link("desk.json"),true);
        string? Take(string file){
            if(!File.Exists(Link(file)))return null;
            var text=File.ReadAllText(Link(file));File.Delete(Link(file));
            return text.StartsWith(key+"\n",StringComparison.Ordinal)?text[(key.Length+1)..]:null;
        }
        if(Take("desk.text") is {} t){ReceivedText=t;Notify?.Invoke("收到手机文字");}
        if(Take("desk.music") is {} m&&MediaAccess&&Control!=null&&int.TryParse(m,out int v)&&v is >=-1 and <=1)_=Control(v);
        if(Take("desk.in") is {} name&&Path.GetFileName(name)==name&&name!=""&&!name.Contains(':')){
            var path=Path.Combine(Link("Files"),name);
            if(File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)){
                synced=true;Pending=path;IncomingName=name;Notify?.Invoke("已同步到互联文件夹："+name);
            }
        }
    }
    static string Stats(){
        var lines=new List<string>{"内存 "+PerfService.MemoryLoad()+"%"};
        foreach(var d in DriveInfo.GetDrives())try{if(d.DriveType==DriveType.Fixed)lines.Add($"{d.Name[..2]} 余 {d.AvailableFreeSpace/1073741824d:0.0} GB");}catch{}
        return string.Join(" · ",lines);
    }
    public async ValueTask DisposeAsync(){
        Detach();
        lock(gate){if(closed)return;closed=true;Paired=false;peer="";Notify=null;}
        stop.Cancel();try{Clear();}catch{}
        if(server!=null){try{await server.StopAsync(new CancellationTokenSource(2000).Token);}catch{}await server.DisposeAsync();}
        certificate?.Dispose();stop.Dispose();
    }
}
