using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

// App sessions are not ACP sessions. Only a locally enabled, same-user App
// sidecar can accept a single prompt. No fallback to a copy or another agent.
internal static class AgentAgyApp {
    internal const string Offline="电脑反重力 App 的潮汐连接组件未就绪。请核对窗口标注的运行环境和连接组件。未发送。";
    static string PathOfConnector=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        @".gemini\config\sidecars\tide-link\TideAgyConnector.exe");
    static string PathOfWsl=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"TideWake\Connectors\Antigravity\TideWslRelay.exe");
    static bool Matches(Process other,bool wsl){
        using var me=Process.GetCurrentProcess();
        var file=new FileInfo(wsl?PathOfWsl:PathOfConnector);
        return other.SessionId==me.SessionId&&file.Exists&&!file.Attributes.HasFlag(FileAttributes.ReparsePoint)&&
            AgentArchive.Local(file.DirectoryName!)&&!other.HasExited&&
            string.Equals(other.MainModule?.FileName,file.FullName,StringComparison.OrdinalIgnoreCase);
    }
    internal static bool Running()=>Running(true)||Running(false);
    internal static bool Running(bool wsl){
        if(!OperatingSystem.IsWindows()||!File.Exists(wsl?PathOfWsl:PathOfConnector))return false;
        foreach(var p in Process.GetProcessesByName(wsl?"TideWslRelay":"TideAgyConnector")){
            using(p)try{if(Matches(p,wsl))return true;}catch(Exception e)when(e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException){}
        }
        return false;
    }
    [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
    internal static List<AgentSources.Entry> Index(string home){
        var result=Running(false)?AgentAgyAppRecords.Index(home):new List<AgentSources.Entry>();
        if(Running(true)&&string.Equals(home,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),StringComparison.OrdinalIgnoreCase))
            result.AddRange(AgentAgyWsl.Index());
        return result;
    }
    static async Task<string> Request(string? data,Func<bool> allowed,CancellationToken token,bool wsl=false){
        if(!OperatingSystem.IsWindows()||!Running(wsl)||!allowed())return "off";
        bool sending=data?.StartsWith("v1|",StringComparison.Ordinal)==true||data?.StartsWith("v2|",StringComparison.Ordinal)==true;
        bool written=false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(sending?34000:3500);
        try{
            using var user=WindowsIdentity.GetCurrent();
            using var me=Process.GetCurrentProcess();
            string name=(wsl?"TideAgyWsl.v1.":"TideAgyApp.v1.")+user.User!.Value+"."+me.SessionId;
            using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,
                TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(1250,limit.Token);
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid)||pid>int.MaxValue)return "off";
            using var peer=Process.GetProcessById((int)pid);
            if(!Matches(peer,wsl)||!allowed())return "off";
            limit.Token.ThrowIfCancellationRequested();
            written=sending;
            await pipe.WriteAsync(Encoding.UTF8.GetBytes((data??"probe")+"\n"),limit.Token);
            bool large=wsl&&(data=="index"||data?.StartsWith("read|",StringComparison.Ordinal)==true);
            var buf=new byte[large?16384:64];
            using var body=new MemoryStream();
            while(body.Length<(large?4194304:192)){
                int n=await pipe.ReadAsync(buf.AsMemory(),limit.Token);
                if(n==0)break;
                int end=Array.IndexOf(buf,(byte)'\n',0,n);
                body.Write(buf,0,end<0?n:end);
                if(end>=0)return end==n-1?Encoding.ASCII.GetString(body.GetBuffer(),0,(int)body.Length):"unknown";
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException
                    or System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException){}
        return written?"unknown":"off";
    }
    internal static Task<string> Probe(AgentSources.Entry entry,CancellationToken ct)=>
        Request(null,()=>true,ct,AgentAgyWsl.Is(entry.Id));
    internal static string WslRead(string command,CancellationToken ct){
        if(command!="index"&&command!="stats"&&!command.StartsWith("read|",StringComparison.Ordinal)&&!command.StartsWith("version|",StringComparison.Ordinal))return "off";
        return Request(command,()=>true,ct,true).ConfigureAwait(false).GetAwaiter().GetResult();
    }
    static string Endpoint(AgentSources.Entry e)=>AgentAgyWsl.Is(e.Id)?AgentAgyWsl.Address(e.Id):e.Id[4..];
    internal static async Task<string?> Current(AgentSources.Entry e,CancellationToken ct){
        if(!AgentAgyAppRecords.IsApp(e))return null;
        var wsl=AgentAgyWsl.Is(e.Id);
        var choice=await Request("choice|"+Endpoint(e),()=>true,ct,wsl);
        if(!choice.StartsWith("selected:",StringComparison.Ordinal))return null;
        string raw=wsl?choice[9..]:AgentAgyAppRecords.LastModel(e,ct);
        return AgentJobs.SupportedModel(raw)?raw:"";
    }
    internal static bool MaySend(AgentSources.Entry entry,PhoneJob j,string image,string approvedModel="")=>
        AgentAgyAppRecords.IsApp(entry)&&j.Agent=="agy"&&j.Origin==entry.Key&&j.Thread==entry.Key&&j.Existing&&
        j.Project==""&&j.FileName==""&&image==""&&((j.Model==""&&j.Effort=="")?approvedModel=="":approvedModel!=""&&
        AgentJobs.ValidSelection("agy",j.Model,j.Effort)&&AgentJobs.SupportedModel(approvedModel))&&
        j.Prompt.Length<=14000&&!string.IsNullOrWhiteSpace(j.Prompt)&&!j.Prompt.TrimStart().StartsWith('-')&&AgentJobs.ValidPrompt(j.Prompt);
    internal static bool Matched(IReadOnlyList<(string Prompt,string Answer,bool Done)> before,
        IReadOnlyList<(string Prompt,string Answer,bool Done)> after,string prompt)=>
        before.Count>0&&after.Count==before.Count+1&&after[^1].Done&&after[^1].Answer!=""&&after[^1].Prompt==prompt&&
        before.SequenceEqual(after.Take(before.Count));
    internal static async Task<(string State,string Text)> Continue(AgentSources.Entry entry,PhoneJob j,string image,Func<bool> allowed,
            Action<string> update,CancellationToken token,string approvedModel=""){
        if(!MaySend(entry,j,image,approvedModel))return ("failed","请核对桌面 App 模型、档位和原会话，仅支持纯文字。未发送。");
        if(!allowed())return ("declined","请在电脑确认此手机可跟随原会话。未发送。");
        bool wsl=AgentAgyWsl.Is(entry.Id);
        long Version()=>wsl?AgentAgyWsl.Version(entry,token):File.GetLastWriteTimeUtc(entry.Path).Ticks;
        long stamp=Version();
        var earlier=AgentAgyAppRecords.ReadTurns(entry,token);
        if(stamp<=0||(wsl&&!AgentAgyWsl.Fresh(entry,stamp))||earlier.Count==0||stamp!=Version())return ("failed","原会话正在变化，未发送，请刷新后再试。");
        update("正在连接电脑反重力 App");
        string req=(approvedModel==""?"v1|":"v2|")+Endpoint(entry)+"|"+stamp+"|"+Convert.ToBase64String(Encoding.UTF8.GetBytes(j.Prompt))
            +(approvedModel==""?"":"|"+approvedModel);
        string ack=await Request(req,allowed,token,wsl);
        if(ack is "off" or "unavailable" or "denied")return ("failed",Offline);
        if(ack is "stale" or "unsupported")return ("failed","原会话或内容未通过核对。未发送。");
        const string pending="提交后未能核对电脑原会话的最终回复。请先刷新，不要重复发送。";
        if(ack!="accepted"&&ack!="unknown")return ("unknown",pending);
        update("正在核对反重力 App 原会话回复");
        long deadline=Environment.TickCount64+180000,last=stamp;
        try{
            while(allowed()&&Environment.TickCount64<deadline){
                await Task.Delay(900,token);
                var current=Version();
                if(current<=0||current==last)continue;
                var turns=AgentAgyAppRecords.ReadTurns(entry,token);
                if(!allowed())break;
                if(Matched(earlier,turns,j.Prompt))return ("done",turns[^1].Answer);
                if(turns.Count>earlier.Count&&turns[earlier.Count].Prompt!=j.Prompt)break;
                if(turns.Count!=0)last=current;
            }
        }catch(Exception e)when(e is OperationCanceledException or IOException or UnauthorizedAccessException){}
        return ("unknown",pending);
    }
}
