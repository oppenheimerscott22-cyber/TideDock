using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TidePanel;

// One draft per settings editor. No control-plane client, timer, API credential
// or deploy request survives leaving the wizard. Retry only unfinished stages.
internal sealed class WorkerSetup {
    internal string Label {get;}="tide-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(10)).ToLowerInvariant();
    internal string Origin {get;private set;}="";
    internal bool Published {get;private set;}
    internal bool Started {get;private set;}
    string account="",tunnel="",service="";
    bool uploaded;
    internal static bool IsWorker(string? canonical){
        if(canonical is null||!FixedLink.TryNormalize(canonical,out var address)||address!=canonical)return false;
        var labels=address[8..].Split('.');
        return labels.Length==4&&labels[2]=="workers"&&labels[3]=="dev"&&!labels[0].Contains("--");
    }
    static (string,string) Owner(string value){
        var token=NamedLink.Extract(value);
        byte[] raw=Convert.FromBase64String(token.PadRight((token.Length+3)/4*4,'='));
        try{
            using var doc=JsonDocument.Parse(raw);
            string? a=doc.RootElement.GetProperty("a").GetString();
            if(a is not {Length:32}||!a.All(char.IsAsciiHexDigit)||
               !Guid.TryParse(doc.RootElement.GetProperty("t").GetString(),out var t)||t==Guid.Empty)
                throw new InvalidOperationException(NamedLink.Invalid);
            return (a.ToLowerInvariant(),t.ToString("D"));
        }finally{CryptographicOperations.ZeroMemory(raw);}
    }
    static HttpContent Json(object value)=>new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json");
    static string Field(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    internal async Task<string> CreateAsync(string tunnelInput,string apiToken,Action<string> progress,CancellationToken ct,HttpMessageHandler? handler=null){
        ct.ThrowIfCancellationRequested();
        var (a,t)=Owner(tunnelInput);
        if(account!=""&&(a!=account||t!=tunnel)){
            if(Started)throw new InvalidOperationException("已选择另一条隧道，请收起后重新设置。");
            Origin="";
        }
        if(Published)return Origin;
        apiToken=apiToken.Trim();
        bool isTunnel=false;
        if(apiToken.Length>=60)try{NamedLink.Extract(apiToken);isTunnel=true;}catch(InvalidOperationException){}
        if(apiToken.Length is <20 or >256||isTunnel||
            !apiToken.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_'))
            throw new InvalidOperationException("第二项请使用单独的 Cloudflare API 令牌，不是隧道令牌或安装命令。");
        account=a;tunnel=t;
        using var http=new HttpClient(handler??new SocketsHttpHandler{
            AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(6)
        },handler==null){
            BaseAddress=new Uri("https://api.cloudflare.com/client/v4/accounts/"+account+"/"),
            MaxResponseContentBufferSize=256*1024,Timeout=TimeSpan.FromSeconds(20)
        };
        http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",apiToken);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TideLink-Setup/1.0");
        async Task<JsonElement> Send(HttpMethod verb,string path,string step,HttpContent? data=null){
            using var req=new HttpRequestMessage(verb,path){Content=data};
            ct.ThrowIfCancellationRequested();
            progress(step);
            try{
                using var response=await http.SendAsync(req,ct);
                if(!response.IsSuccessStatusCode){
                    var help=(int)response.StatusCode switch{
                        401 or 403=>"请核对 API 令牌、所选账号和两项编辑权限。",
                        404 when path=="workers/subdomain"=>"请先在 Workers 和 Pages 启用账号的 workers.dev 子域。",
                        429=>"Cloudflare 请求繁忙，请稍后重试。",
                        409=>"资源名冲突，请先核对控制台中的同名资源。",
                        _=>"请检查账号、隧道和 Workers VPC 是否可用。"
                    };
                    throw new InvalidOperationException($"{step}失败（{(int)response.StatusCode}）。{help}");
                }
                using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                var root=doc.RootElement;
                if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("success",out var ok)||ok.ValueKind!=JsonValueKind.True||
                    !root.TryGetProperty("result",out var value)||value.ValueKind!=JsonValueKind.Object)
                    throw new InvalidOperationException(step+"未得到确认，请核对控制台。");
                return value.Clone();
            }catch(OperationCanceledException)when(!ct.IsCancellationRequested){
                throw new InvalidOperationException(step+"超时，请先核对控制台中的资源再重试。");
            }catch(Exception ex)when(ex is HttpRequestException or IOException or JsonException){
                throw new InvalidOperationException(step+"未得到有效响应，请检查网络和控制台。");
            }
        }

        if(Origin==""){
            var zone=Field(await Send(HttpMethod.Get,"workers/subdomain","检查 workers.dev"),"subdomain");
            var url=$"https://{Label}.{zone}.workers.dev";
            if(!IsWorker(url))throw new InvalidOperationException("请先在 Workers 和 Pages 启用账号的 workers.dev 子域。");
            Origin=url;
        }
        if(service==""){
            Started=true;
            var result=await Send(HttpMethod.Post,"connectivity/directory/services","创建 VPC 服务",Json(new{
                name=Label,type="http",http_port=48176,host=new{ipv4="127.0.0.1",network=new{tunnel_id=tunnel}}
            }));
            if((!Guid.TryParse(Field(result,"service_id"),out var id)&&!Guid.TryParse(Field(result,"id"),out id))||id==Guid.Empty)
                throw new InvalidOperationException("未取得 VPC 服务 ID，请核对控制台。");
            service=id.ToString("D");
        }
        var script="workers/scripts/"+Label;
        if(!uploaded){
            using var form=new MultipartFormDataContent();
            form.Add(Json(new{main_module="tide.mjs",compatibility_date="2025-12-01",
                bindings=new[]{new{type="vpc_service",name="TIDE",service_id=service}},
                observability=new{enabled=false}}),"metadata");
            form.Add(new StringContent(WorkerScript.Code,Encoding.UTF8,"application/javascript+module"),"tide.mjs","tide.mjs");
            await Send(HttpMethod.Put,script,"绑定并发布 Worker",form);
            uploaded=true;
        }
        var active=await Send(HttpMethod.Post,script+"/subdomain","启用固定地址",Json(new{enabled=true,previews_enabled=false}));
        if(!active.TryGetProperty("enabled",out var state)||state.ValueKind!=JsonValueKind.True)
            throw new InvalidOperationException("Worker 已上传，请检查 workers.dev 是否开启。");
        Published=true;
        return Origin;
    }
}
