using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Globalization;
using System.IO;

namespace TideAccounts;

// Shared by Settings and the island. Only fixed provider ids and small status
// codes cross the existing desktop pipe. Neither account names nor secrets do.
internal static class AccountGuide {
    internal sealed record Client(string Id,string Name,string? AppId,string Help);
    internal static readonly Client[] Clients=[
        new("codex","Codex","OpenAI.Codex_2p2nqsd0c76g0!App","在 Codex 登录。不同工作区分别记录，切换后可点「重新识别」。"),
        new("buddy","WorkBuddy 国内版","WorkBuddy.WorkBuddy","在国内版登录，点头像查看余量，再点「积分余额」同步基础积分与重置时间。"),
        new("buddy-ai","WorkBuddy 国际版","WorkBuddy.WorkBuddyAI","在国际版登录，点头像查看余量，再点「积分余额」同步基础积分与重置时间。"),
        new("agy","Antigravity",null,"在反重力 CLI（agy）登录，再点「识别当前」。按模型和周期分别显示。"),
        new("claude","Claude Code",null,"在 Claude Code 登录订阅账号。接入状态栏采集并使用一次后，点「识别当前」。不读取 API 余额。")
    ];
    internal const string GuideKey="accounts-welcome-v1";
    internal static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island");
    internal static bool ShouldOffer(string dir,bool enabled){
        if(enabled)return false;
        return !new[]{GuideKey,"balance-options.json","plan-profiles.json"}.Any(name=>File.Exists(Path.Combine(dir,name)));
    }
    internal static void Seen(string dir){
        try{
            Directory.CreateDirectory(dir);
            using var marker=new FileStream(Path.Combine(dir,GuideKey),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
    internal static string StateText(char state)=>state switch{
        '1'=>"识别中…",'2'=>"已识别 · 等待额度",'3'=>"已连接",'4'=>"有历史记录 · 待识别",
        '5'=>"已连接 · 上次记录",_=>"未连接"
    };
}

internal sealed class Entry {
    public string Id {get;set;} = "";
    public string Secret {get;set;} = "";
    public bool Enabled {get;set;}
    public string Book {get;set;} = "";
    public bool Ready => Enabled && Secret.Length>0;
}

internal static class Vault {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Credential {
        public uint Flags,Type;
        public string Target;
        public IntPtr Comment;
        public long Written;
        public uint Length;
        public IntPtr Blob;
        public uint Persist,Count;
        public IntPtr Attributes,Alias;
        public string User;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredReadW(string name,uint type,uint flags,out IntPtr ptr);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredWriteW(ref Credential value,uint flags);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr ptr);
    static string Provider(bool ali)=>ali?"Aliyun":"DeepSeek";
    static string Name(string key)=>"TideDesktop/Accounts/"+key;
    internal static Entry? Safe(bool ali)=>Safe(Provider(ali));
    internal static readonly Dictionary<string,(string title,string link,string unit)> Catalog=new(){
        ["DeepSeek"]=("DeepSeek","https://platform.deepseek.com/top_up","¥"),
        ["Aliyun"]=("阿里云 · 千问","https://usercenter2.aliyun.com/finance/charge","¥"),
        ["Kimi"]=("Kimi · Moonshot","https://platform.moonshot.cn/console/pay","¥"),
        ["OpenRouter"]=("OpenRouter","https://openrouter.ai/settings/credits","$"),
        ["Tavily"]=("Tavily · 套餐","https://app.tavily.com/","积分"),
        ["Firecrawl"]=("Firecrawl","https://www.firecrawl.dev/app","积分"),
        ["OpenAI"]=("OpenAI API","https://platform.openai.com/settings/organization/billing/overview","$"),
        ["Claude"]=("Claude API","https://platform.claude.com/settings/billing","$"),
        ["Gemini"]=("Gemini API","https://aistudio.google.com/billing","$")
    };
    internal static bool Manual(string key)=>key is "OpenAI" or "Claude" or "Gemini";
    internal static string Display(string key,double n)=>Catalog[key].unit=="积分"?$"{n:N0} 积分":Catalog[key].unit+n.ToString("0.####");
    internal static double? Parse(string key,JsonElement root){
        static double N(JsonElement x,string k)=>double.Parse(x.GetProperty(k).ToString(),NumberStyles.Any,CultureInfo.InvariantCulture);
        var data=root.TryGetProperty("data",out var d)?d:root;
        return key switch {
            "Kimi"=>N(data,"available_balance"),
            "OpenRouter"=>N(data,"total_credits")-N(data,"total_usage"),
            "Tavily"=>Math.Max(0,N(root.GetProperty("account"),"plan_limit")-N(root.GetProperty("account"),"plan_usage")),
            "Firecrawl"=>N(data,"remainingCredits"),
            _=>null
        };
    }
    internal static string Signal(bool ali)=>@"Local\TideDesktop.Account."+(ali?"Aliyun":"DeepSeek");
    internal static Entry? Read(string ali) {
        if(!CredReadW(Name(ali),1,0,out var ptr)) {
            if(Marshal.GetLastWin32Error()==1168)return null;
            throw new InvalidOperationException("凭据库不可用");
        }
        try {
            var c=Marshal.PtrToStructure<Credential>(ptr);
            if(c.Length is 0 or >2560)throw new InvalidOperationException();
            var data=new byte[c.Length];
            try{
                Marshal.Copy(c.Blob,data,0,data.Length);
                var e=JsonSerializer.Deserialize<Entry>(data)??throw new InvalidOperationException();
                if(!Guid.TryParseExact(e.Book,"N",out _)||e.Secret==null||e.Id==null)throw new InvalidOperationException();
                return e;
            }finally{CryptographicOperations.ZeroMemory(data);}
        }finally{CredFree(ptr);}
    }
    internal static Entry? Safe(string ali){
        try{return Read(ali);}catch{return new Entry();}
    }
    internal static void Write(string ali,Entry e){
        if(e.Book=="")e.Book=Guid.NewGuid().ToString("N");
        var data=JsonSerializer.SerializeToUtf8Bytes(e);
        var handle=GCHandle.Alloc(data,GCHandleType.Pinned);
        try {
            var c=new Credential{Type=1,Target=Name(ali),User="TideDesktop",Persist=2,
                Length=(uint)data.Length,Blob=handle.AddrOfPinnedObject()};
            if(data.Length>2560||!CredWriteW(ref c,0))throw new InvalidOperationException();
        }finally{handle.Free();CryptographicOperations.ZeroMemory(data);}
        try{using var signal=EventWaitHandle.OpenExisting(ali is "DeepSeek" or "Aliyun"?Signal(ali=="Aliyun"):@"Local\TideDesktop.Account."+ali);signal.Set();}catch{}
    }
    internal static double? Verify(bool ali,Entry e)=>Verify(Provider(ali),e);
    internal static double? Verify(string key,Entry e){
        if(Manual(key))return double.TryParse(e.Secret,NumberStyles.Number,CultureInfo.InvariantCulture,out var n0)&&double.IsFinite(n0)&&n0>=0?n0:null;
        bool ali=key=="Aliyun";
        if(!e.Ready||e.Secret.Any(char.IsWhiteSpace)||(ali&&string.IsNullOrWhiteSpace(e.Id)))return null;
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(12)};
        using var req=new HttpRequestMessage(HttpMethod.Get,key switch{
            "Aliyun"=>AliUrl(e),"DeepSeek"=>"https://api.deepseek.com/user/balance",
            "Kimi"=>"https://api.moonshot.cn/v1/users/me/balance",
            "OpenRouter"=>"https://openrouter.ai/api/v1/credits",
            "Tavily"=>"https://api.tavily.com/usage",
            "Firecrawl"=>"https://api.firecrawl.dev/v2/team/credit-usage",
            _=>throw new InvalidOperationException()});
        if(!ali)req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",e.Secret);
        using var res=http.Send(req);
        if(!res.IsSuccessStatusCode)return null;
        using var doc=JsonDocument.Parse(res.Content.ReadAsStream());
        var root=doc.RootElement;
        if(key is not ("Aliyun" or "DeepSeek"))return Parse(key,root);
        if(ali){
            var data=root.GetProperty("Data");
            if(data.TryGetProperty("AvailableAmount",out var amount)&&double.TryParse(amount.ToString(),NumberStyles.Any,CultureInfo.InvariantCulture,out var n))return n;
        }else foreach(var row in root.GetProperty("balance_infos").EnumerateArray()){
            if(row.GetProperty("currency").GetString()=="CNY"&&double.TryParse(row.GetProperty("total_balance").ToString(),NumberStyles.Any,CultureInfo.InvariantCulture,out var n))return n;
        }
        return null;
    }
    static string AliUrl(Entry e){
        static string Esc(string v)=>Uri.EscapeDataString(v);
        var args=new SortedDictionary<string,string>(StringComparer.Ordinal){
            ["AccessKeyId"]=e.Id,["Action"]="QueryAccountBalance",["Format"]="JSON",
            ["SignatureMethod"]="HMAC-SHA1",["SignatureNonce"]=Guid.NewGuid().ToString("N"),
            ["SignatureVersion"]="1.0",["Timestamp"]=DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture),
            ["Version"]="2017-12-14"};
        var query=string.Join("&",args.Select(x=>Esc(x.Key)+"="+Esc(x.Value)));
        using var h=new HMACSHA1(Encoding.UTF8.GetBytes(e.Secret+"&"));
        return "https://business.aliyuncs.com/?"+query+"&Signature="+Esc(Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes("GET&%2F&"+Esc(query)))));
    }
}
internal sealed class BalanceOptions {
    public bool ShowPlans {get;set;}=true;
    public int Slots {get;set;}=2;
    public int Height {get;set;}=760;
    public int Width {get;set;}=428;
    public int Cooldown {get;set;}=180;
    public Dictionary<string,Rule> Rules {get;set;}=new();
    public sealed class Rule {
        public bool Visible {get;set;}=true;
        public bool Warn {get;set;}=true;
        public double Limit {get;set;}
        public double Budget {get;set;}
        public double Spike {get;set;}
        public int Order {get;set;}
    }
    public Rule For(string key){
        if(!Rules.TryGetValue(key,out var r)||r==null)Rules[key]=r=new Rule{Order=Vault.Catalog.Keys.ToList().IndexOf(key)+1,Limit=Vault.Catalog[key].unit switch{"¥"=>10,"$"=>5,_=>100}};
        return r;
    }
    static string FileName=>System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","balance-options.json");
    public static BalanceOptions Load(){
        try{var o=JsonSerializer.Deserialize<BalanceOptions>(System.IO.File.ReadAllText(FileName));if(o?.Rules!=null)return o;}catch{}
        return new();
    }
    public void Save(){
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FileName)!);
        System.IO.File.WriteAllText(FileName+".tmp",JsonSerializer.Serialize(this));
        System.IO.File.Move(FileName+".tmp",FileName,true);
    }
}
