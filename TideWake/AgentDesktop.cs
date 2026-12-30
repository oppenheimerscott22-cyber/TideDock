using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;

internal static class AgentDesktop {
    // No URL, executable, account, port or command ever comes from the handset.
    internal static bool Known(string agent)=>agent is "codex" or "dsh" or "agy" or "claude" or "copilot"
        or "buddycn" or "buddyglobal" or "mimo" or "zcode" or "opencode" or "qwen" or "mini" or "pi" or "openclaw";
    static readonly SemaphoreSlim launch=new(1);
    static readonly HttpClient probe=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(2)};
    static long lastDsh;
    static int Port(){
        string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","paths","dsh-port.txt");
        if(!File.Exists(file))return 3080;
        return int.TryParse(File.ReadAllText(file),out int n)&&n is >=1024 and <=65535?n:0;
    }
    internal static bool IsDsh(int code,string head)=>code switch{
        401=>head.StartsWith("dsh web authentication required",StringComparison.OrdinalIgnoreCase),
        200=>head.Contains("<title>DeepSeek Harness",StringComparison.OrdinalIgnoreCase)||
             head.Contains("<title>DSH",StringComparison.OrdinalIgnoreCase),
        _=>false
    };
    internal static async Task<string> Check(int port,CancellationToken ct){
        if(port is <1024 or >65535)return "端口设置无效";
        if(!IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p=>p.Port==port))
            return File.Exists(AgentClients.Script("dsh"))&&File.Exists(AgentClients.Node())?"未运行":"未安装";
        try{
            using var r=await probe.GetAsync($"http://127.0.0.1:{port}/",HttpCompletionOption.ResponseHeadersRead,ct);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(1800);
            using var s=await r.Content.ReadAsStreamAsync(timeout.Token);
            byte[] prefix=new byte[4096];
            int len=await s.ReadAtLeastAsync(prefix,256,false,timeout.Token);
            return IsDsh((int)r.StatusCode,Encoding.UTF8.GetString(prefix,0,len))?"已运行":"端口被占用，未打开";
        }catch(Exception)when(!ct.IsCancellationRequested){return "网页未就绪";}
    }
    static async Task<string> Dsh(bool open,Func<bool> live,CancellationToken ct){
        int port=Port();
        string state=await Check(port,ct);
        if(!open||!live()||ct.IsCancellationRequested)return state;
        if(lastDsh!=0&&Environment.TickCount64-lastDsh<6000)return "刚请求过打开，请查看电脑";
        if(state=="已运行"){
            foreach(var name in new[]{"msedge","chrome","firefox","brave"}){
                foreach(var browser in Process.GetProcessesByName(name)){
                    using(browser)try{
                        string title=browser.MainWindowTitle;
                        if(browser.MainWindowHandle!=0&&(title.StartsWith("DSH ",StringComparison.OrdinalIgnoreCase)
                          ||title.Contains("DeepSeek Harness",StringComparison.OrdinalIgnoreCase)))return "DSH Web 已打开";
                    }catch(InvalidOperationException){}
                }
            }
            using var opened=Process.Start(new ProcessStartInfo($"http://127.0.0.1:{port}/"){UseShellExecute=true});
            lastDsh=Environment.TickCount64;
            return "已请求浏览器打开 DSH Web";
        }
        if(state!="未运行")return state;
        string node=AgentClients.Node(),js=AgentClients.Script("dsh");
        if(!string.Equals(Path.GetFileName(node),"node.exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(js))return "请检查 DSH 安装";
        var cwd=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","Tasks");
        Directory.CreateDirectory(cwd);
        var start=new ProcessStartInfo(node){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=cwd};
        foreach(string arg in new[]{js,"web","--host","127.0.0.1","--port",port.ToString()})start.ArgumentList.Add(arg);
        using var app=Process.Start(start);
        if(app==null)return "未能启动 DSH Web";
        lastDsh=Environment.TickCount64;
        return "已请求启动 DSH Web";
    }
    internal static async Task Handle(HttpContext ctx,string agent,Func<bool> live){
        bool open=ctx.Request.Method=="POST";
        if(!Known(agent)||(!open&&ctx.Request.Method!="GET")||ctx.Request.Query.Count!=2||
            ctx.Request.Query["desktop"]!="1"||ctx.Request.ContentLength>0){ctx.Response.StatusCode=400;return;}
        if(!live()){ctx.Response.StatusCode=403;return;}
        var ct=ctx.RequestAborted;
        if(!await launch.WaitAsync(2400,ct)){ctx.Response.StatusCode=429;return;}
        string state;
        try{
            if(!live()){ctx.Response.StatusCode=403;return;}
            if(agent=="dsh")state=await Dsh(open,live,ct);
            else if(AgentDiscovery.TryDesktop(agent,out var target)||
                Target.All.TryGetValue(agent is "qwen" or "mini"?"ollama":agent,out target)){
                state=target.Status();
                if(state=="未安装"&&AgentDiscovery.Installed(agent,AgentJobs.ClientPath,AgentClients.Script))state="仅命令行";
                if(open&&state=="未运行"&&live()&&!ct.IsCancellationRequested)state=target.Launch();
            }else state=AgentDiscovery.Installed(agent,AgentJobs.ClientPath,AgentClients.Script)?"仅命令行":"未安装";
        }catch(Exception)when(!ct.IsCancellationRequested){state="请在电脑手动打开";}
        finally{launch.Release();}
        if(!live()){ctx.Response.StatusCode=403;return;}
        await ctx.Response.WriteAsJsonAsync(new{agent,state,protocol=7});
    }
}
