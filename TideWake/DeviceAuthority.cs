using System.Security.Cryptography;
using System.Text;
using TidePanel;

// A one-time invitation authorizes one device. A route change has no access
// to this writer; it can only prove that it reaches an existing binding.
internal sealed class DeviceAuthority(string home,string key) {
    readonly object gate=new();
    internal static string Fingerprint(string auth)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(auth)));
    internal bool Authorized(string auth,bool admin=true){
        if(auth.Length!=71||!auth.StartsWith("Bearer ",StringComparison.Ordinal))return false;
        if(admin&&CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth),Encoding.UTF8.GetBytes("Bearer "+key)))return true;
        lock(gate)try{
            string expected=LinkRecovery.FixedDevice(home,out _);
            return expected.Length==64&&CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected),Encoding.ASCII.GetBytes(Fingerprint(auth)));
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){return false;}
    }
    internal string Proof(string nonce){
        if(nonce.Length!=32||nonce.AsSpan().IndexOfAnyExcept("0123456789ABCDEF")>=0)return "";
        lock(gate)try{
            string id=LinkRecovery.FixedDevice(home,out _);
            return id==""?"":Convert.ToHexString(Locator.Derive(id,"proof:"+nonce));
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){return "";}
    }
    internal IResult Pair(HttpContext context){
        var auth=context.Request.Headers.Authorization.ToString();
        if(auth.Length!=69||!auth.StartsWith("Pair ",StringComparison.Ordinal)||auth.AsSpan(5).IndexOfAnyExcept("0123456789ABCDEF")>=0)
            return Results.Unauthorized();
        lock(gate)try{
            using var guard=DeviceVault.Acquire(home);
            string path=PathOptions.Safe(home,"phone.pair");
            string[] fields;
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){
                if(file.Length is <1 or >160)return Results.Unauthorized();
                using var reader=new StreamReader(file);
                fields=reader.ReadToEnd().Split(':');
            }
            bool keep=fields is [_,_,"keep"],boot=fields is [_,_,"boot"];
            if((fields.Length!=2&&!keep&&!boot)||!long.TryParse(fields[0],out long expires)||expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(fields[1]),Encoding.ASCII.GetBytes(Fingerprint(auth[5..]))))
                return Results.Unauthorized();
            string? bootId=null;
            if(boot&&OperatingSystem.IsWindows())
                bootId=Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters","BootId",null)?.ToString();
            if(boot&&string.IsNullOrEmpty(bootId))return Results.StatusCode(503);
            File.Delete(path);
            string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            long end=keep||boot?long.MaxValue:DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds();
            DeviceVault.ReplaceLocked(home,end+":"+Fingerprint("Bearer "+token)+(boot?":"+bootId:""),key);
            AgentWindow.ForgetAll(Path.Combine(home,"Link"));
            context.Response.Headers["X-Tide-Pair"]=boot?"boot":keep?"keep":"temporary";
            return Results.Text(token);
        }catch(FileNotFoundException){return Results.Unauthorized();}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException){return Results.StatusCode(503);}
    }
}
