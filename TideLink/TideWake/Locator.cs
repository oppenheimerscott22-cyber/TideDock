using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal static class Locator {
    internal static string Endpoint(string home){
        return File.Exists(Path.Combine(home,"remember.enabled"))?"https://ntfy.sh":"";
    }
    internal static byte[] Derive(string digest,string label)=>HMACSHA256.HashData(Convert.FromHexString(digest),Encoding.ASCII.GetBytes("tide-v1:"+label));
    internal static string Seal(string digest,string url){
        byte[] nonce=RandomNumberGenerator.GetBytes(12),raw=Encoding.ASCII.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+"\n"+url);
        byte[] packet=new byte[raw.Length+28];
        nonce.CopyTo(packet,0);
        using var aes=new AesGcm(Derive(digest,"key"),16);
        aes.Encrypt(nonce,raw,packet.AsSpan(12,raw.Length),packet.AsSpan(12+raw.Length));
        return Convert.ToBase64String(packet);
    }
    internal static async Task Run(string home,CancellationToken stop){
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(10)};
        string last="";long due=0;
        while(!stop.IsCancellationRequested){
            try{
                string endpoint=Endpoint(home);
                if(endpoint!=""&&(Environment.GetEnvironmentVariable("TIDELINK_PANEL")=="1"||File.Exists(Path.Combine(home,"restore.enabled"))&&!File.Exists(Path.Combine(home,"origin.txt")))){
                    var fields=File.ReadAllText(Path.Combine(home,"phone.session")).Trim().Split(':');
                    if(fields.Length==2&&fields[0]==long.MaxValue.ToString()&&Regex.IsMatch(fields[1],"^[A-F0-9]{64}$")){
                        string hash=fields[1];
                        using var log=File.Open(Path.Combine(home,"phone-tunnel.log"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                        using var reader=new StreamReader(log);
                        var url=Regex.Match(reader.ReadToEnd(),@"https://[a-z0-9-]+\.trycloudflare\.com\b").Value;
                        string target=endpoint+"/"+Convert.ToHexString(Derive(hash,"route"));
                        if(url!=""&&(last!=target+url||Environment.TickCount64>=due)){
                            string challenge=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                            var proof=await http.GetStringAsync(url+"/locator/"+challenge,stop);
                            if(proof==Convert.ToHexString(Derive(hash,"proof:"+challenge))){
                                using var req=new HttpRequestMessage(HttpMethod.Post,target);
                                req.Content=new StringContent(Seal(hash,url));
                                using var res=await http.SendAsync(req,stop);
                                if(res.IsSuccessStatusCode){last=target+url;due=Environment.TickCount64+600000;}
                            }
                        }
                    }
                }
            }catch(Exception ex) when(ex is not OutOfMemoryException){}
            await Task.Delay(20000,stop);
        }
    }
}
