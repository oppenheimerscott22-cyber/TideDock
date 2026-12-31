using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TidePanel;

// Shared by Settings and TideWake. Only a public HTTPS origin is stored.
// The connector and its token belong to the user's named tunnel, not to Tide.
internal static class FixedLink {
    internal const string Local="http://127.0.0.1:48176";
    internal static bool TryNormalize(string? input,out string origin){
        origin="";
        if(input is null||input.Length>300)return false;
        string host=input.Trim();
        if(host.StartsWith("https://",StringComparison.OrdinalIgnoreCase))host=host[8..];
        if(host.EndsWith('/'))host=host[..^1];
        if(host.Length is <4 or >253)return false;
        foreach(char c in host)if(!char.IsAsciiLetterOrDigit(c)&&c!='-'&&c!='.')return false;
        host=host.ToLowerInvariant();
        string[] labels=host.Split('.');
        if(labels.Length<2||labels[^1].Length<2)return false;
        foreach(var label in labels)if(label.Length is <1 or >63||label[0]=='-'||label[^1]=='-')return false;
        foreach(char c in labels[^1])if(!char.IsAsciiLetter(c))return false;
        if(labels[^1] is "localhost" or "local" or "internal" or "lan" or "home" or "invalid" or "test" or "example" or "onion"
            ||host=="trycloudflare.com"||host.EndsWith(".trycloudflare.com",StringComparison.Ordinal))return false;
        origin="https://"+host;
        return true;
    }
    static string FileAt(string home){
        if(!Directory.Exists(home)||File.GetAttributes(home).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("互联目录不可用。");
        string path=Path.Combine(home,"origin.txt");
        var target=new FileInfo(path);
        if(Directory.Exists(path)||target.LinkTarget!=null||target.Exists&&(target.Length>512||target.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new InvalidDataException("固定地址文件异常。");
        return path;
    }
    internal static string Read(string home){
        string path=FileAt(home);
        if(!File.Exists(path))return "";
        using var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(s.Length>512)throw new InvalidDataException();
        using var reader=new StreamReader(s,Encoding.UTF8);
        if(!TryNormalize(reader.ReadToEnd(),out string origin))throw new InvalidDataException("固定地址无效。");
        return origin;
    }
    internal static void Save(string home,string origin)=>NamedLink.Select(home,origin,null);
    internal static void WriteOrigin(string home,string origin){
        if(origin!=""&&(!TryNormalize(origin,out var canonical)||origin!=canonical))throw new InvalidDataException("请使用完整的 HTTPS 域名。");
        Directory.CreateDirectory(home);
        string dest=FileAt(home);
        if(origin==""){File.Delete(dest);return;}
        string stage=Path.Combine(home,"origin."+Guid.NewGuid().ToString("N")+".stage");
        try{
            using(var f=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(Encoding.ASCII.GetBytes(origin));f.Flush(true);
            }
            File.Move(stage,dest,true);
        }finally{if(File.Exists(stage))File.Delete(stage);}
    }
    static HttpClient NewClient(bool useProxy)=>new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,UseProxy=useProxy,ConnectTimeout=TimeSpan.FromSeconds(4),
        PooledConnectionLifetime=TimeSpan.FromMinutes(2)
    }){Timeout=TimeSpan.FromSeconds(7),MaxResponseContentBufferSize=1024};
    // No tunnel token, device id, pairing code, or authorization header is ever
    // sent to the candidate. A landing page containing "/pair" is not a proof.
    internal static async Task<string> VerifyAsync(string origin,CancellationToken ct){
        if(!TryNormalize(origin,out var canonical)||canonical!=origin)return "请填写固定公网域名，不含端口、路径或参数。";
        using var local=NewClient(false);
        using var remote=NewClient(true);
        remote.DefaultRequestHeaders.UserAgent.ParseAdd("TideLink/0.15.4");
        return await VerifyAsync(origin,ct,local,remote).ConfigureAwait(false);
    }
    internal static async Task<string> VerifyAsync(string origin,CancellationToken ct,HttpClient local,HttpClient remote){
        if(!TryNormalize(origin,out var canonical)||origin!=canonical)return "固定地址无效。";
        return await CompareOrigin(origin,ct,local,remote).ConfigureAwait(false);
    }
    // A quick address can be probed, never persisted as a fixed address. Only
    // one exact HTTPS label is accepted; do not follow redirects or send keys.
    internal static async Task<string> VerifyQuickAsync(string origin,CancellationToken ct){
        using var local=NewClient(false);
        using var remote=NewClient(true);
        remote.DefaultRequestHeaders.UserAgent.ParseAdd("TideLink/0.15.5");
        return await VerifyQuickAsync(origin,ct,local,remote).ConfigureAwait(false);
    }
    internal static Task<string> VerifyQuickAsync(string origin,CancellationToken ct,HttpClient local,HttpClient remote){
        if(!System.Text.RegularExpressions.Regex.IsMatch(origin,@"\Ahttps://[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.z1)?\.trycloudflare\.com\z"))
            return Task.FromResult("临时地址无效。");
        return CompareOrigin(origin,ct,local,remote);
    }
    static async Task<string> CompareOrigin(string origin,CancellationToken ct,HttpClient local,HttpClient remote){
        ct.ThrowIfCancellationRequested();
        var path="/origin-check/"+Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        bool ready=false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try{
            var expected=await local.GetByteArrayAsync(Local+path,timeout.Token).ConfigureAwait(false);
            if(expected.Length!=64)return "电脑端未就绪，请先更新或启动互联服务。";
            ready=true;
            using var response=await remote.GetAsync(origin+path,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK)
                return "入口返回 "+(int)response.StatusCode+"。请检查隧道状态、路由和访问策略。";
            await response.Content.LoadIntoBufferAsync(1024,timeout.Token).ConfigureAwait(false);
            var actual=await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            return CryptographicOperations.FixedTimeEquals(expected,actual)?"":"该地址没有连到这台电脑，请核对域名和服务地址。";
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return ready?"公网验证超时，请稍后重试。":"本机服务未响应。";}
        catch(HttpRequestException){return ready?"公网连接失败，请核对 DNS、HTTPS 证书和隧道。":"请先启动或更新本机互联服务。";}
        catch(IOException){return "连接中断，请重新验证。";}
    }
}
