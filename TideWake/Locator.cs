using System.Security.Cryptography;
using System.Text;

internal static class Locator {
    internal static string Endpoint(string home){
        var remember=new FileInfo(Path.Combine(home,"remember.enabled"));
        return remember.Exists&&remember.Length<=32&&!remember.Attributes.HasFlag(FileAttributes.ReparsePoint)?"https://ntfy.sh":"";
    }
    // Return seconds to wait, or zero on success.  The relay only needs the
    // response status; a proxy error page must not be buffered or logged.
    internal static async Task<int> Publish(HttpClient http,string home,string id,string value,CancellationToken stop){
        string endpoint=Endpoint(home);
        if(endpoint=="")return 60;
        try{
            using var request=new HttpRequestMessage(HttpMethod.Post,endpoint+"/"+Convert.ToHexString(Derive(id,"route")));
            request.Content=new StringContent(Seal(id,value));
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,stop);
            if(response.IsSuccessStatusCode)return 0;
            var retry=response.Headers.RetryAfter;
            var wait=retry?.Delta??(retry?.Date-DateTimeOffset.UtcNow);
            int minimum=response.StatusCode==System.Net.HttpStatusCode.TooManyRequests?90:16;
            return (int)Math.Clamp(Math.Ceiling(wait?.TotalSeconds??0),minimum,900);
        }catch(Exception e)when(!stop.IsCancellationRequested&&e is IOException or HttpRequestException or OperationCanceledException){
            return 8;
        }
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
}
