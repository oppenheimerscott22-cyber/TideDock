using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TidePanel;

// The existing pinned binary runs only for a user-selected tunnel. A separate
// image path keeps temporary tunnel discovery and cleanup unambiguous.
internal sealed class NamedLink : IDisposable {
    internal const string Pin="6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264";
    internal const string Invalid="请粘贴此隧道的 Windows 安装命令或隧道令牌，不是 API 密钥。";
    static string Dir(string home)=>Path.Combine(home,"named");
    static string Image(string home)=>Path.Combine(Dir(home),"cloudflared.exe");
    static string Config(string home)=>Path.Combine(home,"named.bin");
    static string Stamp(Process p)=>p.Id+":"+p.StartTime.ToUniversalTime().Ticks;
    static void Guard(string path,long max){
        var fi=new FileInfo(path);
        if(Directory.Exists(path)||fi.LinkTarget!=null||fi.Exists&&(fi.Length>max||fi.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new InvalidDataException();
    }
    static FileStream Lock(string home){
        string path=Path.Combine(home,"named.switch");
        Guard(path,0);
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
    }
    internal static string Extract(string input){
        if(input==null||input.Length>8192)throw new InvalidOperationException(Invalid);
        var match=Regex.Match(input.Trim(),@"\A(?:cloudflared(?:\.exe)?[ \t]+(?:service[ \t]+install|tunnel[ \t]+run[ \t]+--token)[ \t]+)?([A-Za-z0-9+/]{60,4096}={0,2})\z",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(150));
        if(!match.Success)throw new InvalidOperationException(Invalid);
        string value=match.Groups[1].Value;
        byte[]? raw=null;
        try{
            raw=Convert.FromBase64String(value.PadRight((value.Length+3)/4*4,'='));
            using var json=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=4});
            var doc=json.RootElement;
            if(doc.ValueKind==JsonValueKind.Object&&doc.TryGetProperty("a",out var a)&&a.ValueKind==JsonValueKind.String&&a.GetString()?.Length>0&&
               doc.TryGetProperty("t",out var t)&&t.ValueKind==JsonValueKind.String&&Guid.TryParse(t.GetString(),out _)&&
               doc.TryGetProperty("s",out var s)&&s.ValueKind==JsonValueKind.String&&s.GetString()?.Length>0)return value;
        }catch(Exception e)when(e is JsonException or FormatException){}
        finally{if(raw!=null)CryptographicOperations.ZeroMemory(raw);}
        throw new InvalidOperationException(Invalid);
    }
    static byte[] Entropy(string home)=>Encoding.UTF8.GetBytes("Tide-Named-v1|"+Path.GetFullPath(home).ToUpperInvariant());
    internal static byte[] Protect(string home,string token){
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        byte[] bytes=Encoding.ASCII.GetBytes(token);
        try{return ProtectedData.Protect(bytes,Entropy(home),DataProtectionScope.CurrentUser);}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    internal static string Unprotect(string home,byte[] cipher){
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        byte[] bytes=ProtectedData.Unprotect(cipher,Entropy(home),DataProtectionScope.CurrentUser);
        try{return Extract(Encoding.ASCII.GetString(bytes));}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    sealed record Binding(string Origin,string Owner,byte[] Cipher);
    static Binding? Load(string home){
        string file=Config(home);Guard(file,24576);
        if(!File.Exists(file))return null;
        using var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        var b=JsonSerializer.Deserialize<Binding>(f);
        if(b?.Cipher is not {Length:>0 and <16384}||b.Owner==null||!FixedLink.TryNormalize(b.Origin,out var normalized)||normalized!=b.Origin)
            throw new InvalidDataException();
        return b;
    }
    static void Write(string home,Binding? b){
        string dest=Config(home);Guard(dest,24576);
        if(b==null){File.Delete(dest);return;}
        string stage=dest+"."+Guid.NewGuid().ToString("N")+".stage";
        try{
            using(var f=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(f,b);f.Flush(true);
            }
            File.Move(stage,dest,true);
        }finally{if(File.Exists(stage))File.Delete(stage);}
    }
    static Process? Find(string home,string stamp){
        if(!int.TryParse(stamp.Split(':')[0],out int pid)||pid<=0)return null;
        Process? p=null;
        try{
            p=Process.GetProcessById(pid);
            if(!p.HasExited&&Stamp(p)==stamp&&string.Equals(p.MainModule?.FileName,Image(home),StringComparison.OrdinalIgnoreCase))return p;
        }catch(Exception e)when(e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception){}
        p?.Dispose();return null;
    }
    static void CloseChild(Process? p){
        try{if(p!=null&&!p.HasExited)p.Kill();}
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
    }
    static void StopOwned(string home,Binding? b){
        if(b==null)return;
        using var p=Find(home,b.Owner);
        CloseChild(p);
    }
    internal static void Stop(string home){
        if(!File.Exists(Config(home)))return;
        using var l=Lock(home);
        StopOwned(home,Load(home));
    }
    internal static bool IsManaged(string home,string origin){
        if(string.IsNullOrEmpty(origin))return false;
        try{return Load(home)?.Origin==origin;}
        catch{return false;}
    }
    static FileStream Verified(string path){
        Guard(path,128*1024*1024);
        var stream=File.OpenRead(path);
        try{
            if(Convert.ToHexString(SHA256.HashData(stream))!=Pin)throw new InvalidOperationException("内置连接组件校验失败，请更新潮汐。");
            stream.Position=0;return stream;
        }catch{stream.Dispose();throw;}
    }
    static Process Start(string home,byte[] cipher,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        string dir=Dir(home),file=Image(home);
        if(File.GetAttributes(home).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        Directory.CreateDirectory(dir);
        if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        Guard(file,128*1024*1024);
        if(!File.Exists(file)){
            using var src=Verified(Path.Combine(home,"cloudflared.exe"));
            string stage=Path.Combine(dir,Guid.NewGuid().ToString("N")+".stage");
            try{
                using(var f=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))src.CopyTo(f);
                if(!File.Exists(file))File.Move(stage,file);
            }finally{if(File.Exists(stage))File.Delete(stage);}
        }
        using var pin=Verified(file);
        ct.ThrowIfCancellationRequested();
        var psi=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir,
            ArgumentList={"tunnel","--no-autoupdate","--protocol","http2","--loglevel","error","run"}};
        // The pasted text never becomes a command line. Do not inherit
        // unrelated tunnel credentials or write an unprotected token file.
        foreach(var k in psi.Environment.Keys.Where(k=>k.StartsWith("TUNNEL_",StringComparison.OrdinalIgnoreCase)).ToArray())psi.Environment.Remove(k);
        psi.Environment["TUNNEL_TOKEN"]=Unprotect(home,cipher);
        try{return Process.Start(psi)??throw new InvalidOperationException("连接组件未能启动。");}
        finally{psi.Environment.Remove("TUNNEL_TOKEN");}
    }
    internal static bool Ensure(string home,string origin,CancellationToken ct){
        if(!File.Exists(Config(home)))return false;
        using var l=Lock(home);
        var b=Load(home);
        if(b==null||b.Origin!=origin||FixedLink.Read(home)!=origin)return false;
        using var owner=Find(home,b.Owner);
        if(owner!=null)return true;
        using var child=Start(home,b.Cipher,ct);
        try{ct.ThrowIfCancellationRequested();Write(home,b with{Owner=Stamp(child)});}
        catch{CloseChild(child);throw;}
        return true;
    }
    readonly string home;
    readonly byte[] cipher;
    readonly Process child;
    bool committed,disposed;
    NamedLink(string home,byte[] cipher,Process child){this.home=home;this.cipher=cipher;this.child=child;}
    internal bool Running=>!disposed&&!child.HasExited;
    internal static Task<NamedLink> BeginAsync(string home,string input,CancellationToken ct)=>Task.Run(async ()=>{
        ct.ThrowIfCancellationRequested();
        var data=Protect(home,Extract(input));
        Directory.CreateDirectory(home);
        var p=Start(home,data,ct);
        try{
            await Task.Delay(450,ct).ConfigureAwait(false);
            if(p.HasExited)throw new InvalidOperationException("隧道启动失败，请检查令牌或网络。");
            return new NamedLink(home,data,p);
        }catch{CloseChild(p);p.Dispose();throw;}
    },ct);
    internal static void Select(string home,string origin,NamedLink? trial){
        if(origin!=""&&(!FixedLink.TryNormalize(origin,out string canonical)||canonical!=origin))throw new InvalidDataException();
        Directory.CreateDirectory(home);
        using var l=Lock(home);
        var prev=Load(home);
        if(trial==null&&prev?.Origin==origin){FixedLink.WriteOrigin(home,origin);return;}
        if(trial!=null){
            if(trial.home!=home||trial.committed||!trial.Running||origin=="")throw new InvalidOperationException();
            Write(home,new Binding(origin,Stamp(trial.child),trial.cipher));
        }
        try{FixedLink.WriteOrigin(home,origin);}
        catch{if(trial!=null)Write(home,prev);throw;}
        if(trial!=null)trial.committed=true;
        StopOwned(home,prev);
        if(trial==null&&prev!=null)Write(home,null);
    }
    internal void Commit(string origin)=>Select(home,origin,this);
    public void Dispose(){
        if(disposed)return;disposed=true;
        if(!committed)CloseChild(child);
        child.Dispose();CryptographicOperations.ZeroMemory(cipher);
    }
}
