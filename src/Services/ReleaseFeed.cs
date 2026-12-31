#if !TIDE_STORE
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TideDock.Services;

// No executable locations or command-line arguments are accepted from release notes.
internal sealed record DesktopRelease(Version Number,string Notes,long Size,string Digest) {
    internal string FileName=>ReleaseFeed.InstallerName(Number);
    internal bool Domestic {get;init;}
    internal Uri Url=>Domestic ? new($"https://cnb.cool/oppen-lab/TideDock/-/releases/download/v{Number}/{FileName}") : ReleaseFeed.InstallerUrl(Number);
}

internal static class ReleaseFeed {
    const string Repo="oppenheimerscott22-cyber/TideDock";
    internal const string Latest="https://api.github.com/repos/"+Repo+"/releases/latest";
    static readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=1_048_576
    };
    internal static readonly Version Current=Version.Parse(typeof(ReleaseFeed).Assembly.GetName().Version!.ToString(3));
    internal static string InstallerName(Version v)=>$"TideDesktop-Setup-{v}-win-x64.exe";
    internal static void TrimCache(string folder,Version installed){
        try{
            var dir=new DirectoryInfo(folder);
            if(!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint)!=0)return;
            foreach(var file in dir.EnumerateFiles("TideDesktop-Setup-*")){
                try{
                    if((file.Attributes & FileAttributes.ReparsePoint)!=0)continue;
                    var m=Regex.Match(file.Name,@"\ATideDesktop-Setup-(\d+\.\d+\.\d+)-win-x64\.exe(\.[0-9a-f]{32}\.part)?\z");
                    if(!m.Success || !Version.TryParse(m.Groups[1].Value,out var v))continue;
                    if(m.Groups[2].Success){
                        if(file.LastWriteTimeUtc>DateTime.UtcNow.AddDays(-2))continue;
                    }else if(v>installed || file.Name!=InstallerName(v))continue;
                    file.Delete();
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static Uri InstallerUrl(Version v)=>new($"https://github.com/{Repo}/releases/download/v{v}/{InstallerName(v)}");
    internal static bool Offer(Version version,Version current,string ignored,bool manual)=>
        version>current && (manual || ignored!=version.ToString());

    internal static DesktopRelease? Parse(string json,Version current){
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())return null;
        string tag=root.GetProperty("tag_name").GetString()??"";
        if(!Regex.IsMatch(tag,@"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z"))throw new InvalidDataException();
        var v=Version.Parse(tag[1..]);
        if(tag!="v"+v || v.Major>=65535 || v.Minor>=65535 || v.Build>=65535)throw new InvalidDataException();
        // Legacy v1.0.0 had a two-part filename. Never parse/download an older asset.
        if(v<=current)return null;
        string notes=root.TryGetProperty("body",out var body)?body.GetString()??"":"";
        notes=Regex.Replace(notes.Replace("\r",""),@"[\x00-\x09\x0b-\x1f\u202a-\u202e\u2066-\u2069]"," ").Trim();
        if(notes.Length>4000)notes=notes[..4000]+"…";
        if(notes=="")notes="此版本未附更新说明。";
        var assets=root.GetProperty("assets").EnumerateArray().Where(asset=>
            asset.GetProperty("name").GetString()==InstallerName(v)).ToArray();
        if(assets.Length!=1)throw new InvalidDataException();
        var file=assets[0];
        if(file.GetProperty("state").GetString()!="uploaded" ||
           file.GetProperty("browser_download_url").GetString()!=InstallerUrl(v).AbsoluteUri)throw new InvalidDataException();
        long size=file.GetProperty("size").GetInt64();
        string digest=file.GetProperty("digest").GetString()??"";
        if(size is < 1_048_576 or > 536_870_912 || !Regex.IsMatch(digest,@"\Asha256:[a-fA-F0-9]{64}\z"))
            throw new InvalidDataException();
        return new(v,notes,size,digest[7..].ToUpperInvariant());
    }

    static HttpRequestMessage Request(Uri uri,string type){
        var req=new HttpRequestMessage(HttpMethod.Get,uri);
        req.Headers.UserAgent.ParseAdd("TideDesktop/"+Current);
        req.Headers.Accept.ParseAdd(type);
        return req;
    }
    internal const string Key="MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAExlA/Fc1YQjibYdI8RmTkT6k59NLCBQkYd7DqLQfxXZUwg82PYkv60/an6fxM+V/XzCPep8pTyquzJZKqGVnPVA==";
    internal static DesktopRelease? Signed(string json,Version current){
        using var doc=JsonDocument.Parse(json);
        var bytes=doc.RootElement.GetProperty("payload").GetBytesFromBase64();
        var sig=doc.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var signer=ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Key),out _);
        if(!signer.VerifyData(bytes,sig,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence))throw new InvalidDataException("signature");
        return Parse(Encoding.UTF8.GetString(bytes),current);
    }
    internal static Task<DesktopRelease?> Check(CancellationToken token)=>CheckChannel("auto",token);
    static bool Recoverable(Exception ex)=>ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException or JsonException or KeyNotFoundException or FormatException or CryptographicException or InvalidOperationException or OverflowException;
    internal static async Task<DesktopRelease?> CheckChannel(string mode,CancellationToken token){
        async Task<DesktopRelease?> Read(bool cn){
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(9));
            var uri=cn?"https://cnb.cool/oppen-lab/TideDock/-/git/raw/tide-updates/latest.json":
                "https://raw.githubusercontent.com/"+Repo+"/tide-updates/latest.json";
            using var req=Request(new(uri),"*/*");
            req.Headers.CacheControl=new(){NoCache=true};
            using var reply=await http.SendAsync(req,HttpCompletionOption.ResponseContentRead,timeout.Token).ConfigureAwait(false);
            reply.EnsureSuccessStatusCode();
            var result=Signed(await reply.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false),Current);
            return result==null?null:result with{Domestic=cn};
        }
        if(mode is not ("cn" or "github"))mode="auto";
        bool domestic=mode=="cn";
        if(mode!="auto"){
            try{return await Read(domestic);}
            catch(Exception e)when(!token.IsCancellationRequested && Recoverable(e)){return await Read(!domestic);}
        }
        var a=Read(true);var b=Read(false);
        var first=await Task.WhenAny(a,b);var second=first==a?b:a;
        DesktopRelease? x;
        try{x=await first;}catch(Exception e)when(!token.IsCancellationRequested && Recoverable(e)){return await second;}
        DesktopRelease? y;
        try{y=await second;}catch(Exception e)when(!token.IsCancellationRequested && Recoverable(e)){return x;}
        if(x!=null && x.Number==y?.Number && x.Digest!=y.Digest)throw new InvalidDataException("conflict");
        return x==null || y!=null && y.Number>x.Number?y:x;
    }
    internal static bool TrustedRedirect(Uri uri)=>uri.IsAbsoluteUri && uri.Scheme=="https" && uri.IsDefaultPort
        && uri.UserInfo=="" && uri.Fragment=="" && uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    internal static bool AllowedHop(Uri uri,bool domestic)=>domestic
        ? uri.IsAbsoluteUri && uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo=="" && uri.Fragment==""
          && uri.IdnHost=="asset.cnb.cool" && uri.AbsolutePath.StartsWith("/assets/",StringComparison.Ordinal)
        : TrustedRedirect(uri);

    static async Task<HttpResponseMessage> GetAsset(DesktopRelease release,CancellationToken token){
        var url=release.Url;
        for(int i=0;i<4;i++){
            using var req=Request(url,"application/octet-stream");
            var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(response.StatusCode==HttpStatusCode.OK)return response;
            var location=response.Headers.Location;
            response.Dispose();
            if((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || location==null || !AllowedHop(location,release.Domestic))
                throw new HttpRequestException("Release download not available");
            url=location;
        }
        throw new HttpRequestException("Too many redirects");
    }
    internal static async Task Verify(Stream stream,DesktopRelease release,CancellationToken token){
        if(stream.Length!=release.Size)throw new InvalidDataException("size");
        string hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
        if(hash!=release.Digest)throw new InvalidDataException("digest");
    }
    internal static async Task<string> Download(DesktopRelease release,string folder,IProgress<int> report,CancellationToken token){
        try{return await Fetch(release,folder,report,token);}
        catch(Exception ex)when(!token.IsCancellationRequested && (ex is HttpRequestException or OperationCanceledException or InvalidDataException || ex is IOException && ex.Message!="space")){
            token.ThrowIfCancellationRequested();
            report.Report(0);
            return await Fetch(release with{Domestic=!release.Domestic},folder,report,token);
        }
    }
    static async Task<string> Fetch(DesktopRelease release,string folder,IProgress<int> report,CancellationToken token){
        if(release.Number<=Current)throw new InvalidDataException("version");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct=timeout.Token;
        Directory.CreateDirectory(folder);
        var disk=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
        if(disk.AvailableFreeSpace<release.Size+600L*1024*1024)throw new IOException("space");
        string path=Path.Combine(folder,release.FileName);
        string partial=path+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            using var response=await GetAsset(release,ct).ConfigureAwait(false);
            if(response.Content.Headers.ContentLength is long length && length!=release.Size)throw new InvalidDataException("length");
            await using var src=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using(var dst=new FileStream(partial,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,131072,true)){
                byte[] buffer=new byte[131072];long total=0;int previous=-1;
                while(true){
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    int n=await src.ReadAsync(buffer.AsMemory(),ct).ConfigureAwait(false);
                    if(n==0)break;
                    total+=n;if(total>release.Size)throw new InvalidDataException("length");
                    await dst.WriteAsync(buffer.AsMemory(0,n),ct).ConfigureAwait(false);
                    int pct=(int)(total*100/release.Size);
                    if(pct!=previous){previous=pct;report.Report(pct);}
                }
                await dst.FlushAsync(ct).ConfigureAwait(false);
                dst.Position=0;await Verify(dst,release,ct).ConfigureAwait(false);
            }
            // Keep Windows' normal reputation checks for an Internet download.
            if(disk.DriveFormat=="NTFS")
                await File.WriteAllTextAsync(partial+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\nHostUrl="+release.Url+"\r\n",Encoding.ASCII,ct).ConfigureAwait(false);
            File.Move(partial,path,true);
            return path;
        }finally{try{File.Delete(partial);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal static ProcessStartInfo InstallCommand(string file,string root,string token){
        var start=new ProcessStartInfo(file){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(file)!};
        start.ArgumentList.Add("/SILENT");
        start.ArgumentList.Add("/NORESTART");
        start.ArgumentList.Add("/LOG="+Path.Combine(Path.GetDirectoryName(file)!,"install-"+token+".log"));
        start.ArgumentList.Add("/DIR="+Path.GetFullPath(root));
        start.ArgumentList.Add("/TIDEUPDATE="+token);
        return start;
    }
    // Installer must signal readiness before the application yields its mutex.
    // If Windows blocks the file or the user cancels, the current desk stays alive.
    internal static async Task<bool> Handoff(DesktopRelease release,string file,string root,CancellationToken token){
        string nonce=Guid.NewGuid().ToString("N");
        using var gate=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\TideDock.Update."+nonce,out bool created);
        if(!created || release.Number<=Current || Path.GetFileName(file)!=release.FileName)throw new InvalidDataException();
        await using var lease=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);
        await Verify(lease,release,token).ConfigureAwait(false);
        var info=FileVersionInfo.GetVersionInfo(file);
        if(new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart)!=release.Number)
            throw new InvalidDataException("installer version");
        token.ThrowIfCancellationRequested();
        using var setup=Process.Start(InstallCommand(file,root,nonce))??throw new IOException();
        for(int i=0;i<600;i++){
            if(gate.WaitOne(0))return true;
            if(setup.HasExited)return false;
            await Task.Delay(200,token).ConfigureAwait(false);
        }
        return false;
    }
}
#endif
