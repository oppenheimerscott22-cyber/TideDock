using System.Diagnostics;
using System.Text;
using System.Windows.Threading;

namespace TideDock.Services;

// Only launch the bundled module. Standard streams are private to this child:
// commands in, ready and activity flags out. No chat text or file paths.
internal sealed class IslandHost(Dispatcher ui,Action changed,Action<bool,bool,AgentSample[]> activity):IDisposable {
    Process? child;
    bool enabled,agents,stopping,closed;
    int failures;
    long started;
    public bool Ready {get;private set;}
    public string State {get;private set;}="已关闭";
    public void Configure(bool on,bool feed){
        bool retry=on && !enabled;
        enabled=on;agents=feed;
        if(!on){
            if(child!=null && !stopping){
                stopping=true;Ready=false;State="正在收起";
                try{child.StandardInput.Close();}catch(IOException){}
            }else if(child==null)State="已关闭";
        }else if(child==null){if(retry)failures=0;Start();}
        else if(!stopping)Send(feed?"feed:on":"feed:off");
        changed();
    }
    void Start(){
        if(closed||!enabled||child!=null)return;
        string file=Path.Combine(AppContext.BaseDirectory,"Island","AI-Island.exe");
        if(!File.Exists(file)){State="缺少组件，请重新安装";return;}
        var info=new ProcessStartInfo(file){
            WorkingDirectory=Path.GetDirectoryName(file)!,UseShellExecute=false,
            RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false),
            CreateNoWindow=true
        };
        info.ArgumentList.Add("--suite");
        if(agents)info.ArgumentList.Add("--agents");
        var p=new Process{StartInfo=info,EnableRaisingEvents=true};
        p.Exited+=(_,_)=>ui.BeginInvoke(new Action(()=>Exited(p)));
        p.OutputDataReceived+=(_,e)=>{
            if(e.Data is string msg && msg.Length<=120 && !ui.HasShutdownStarted)
                ui.BeginInvoke(new Action(()=>Receive(p,msg)));
        };
        try{
            if(!p.Start())throw new IOException();
            child=p;started=Environment.TickCount64;State="正在启动";
            p.BeginOutputReadLine();
        }catch(Exception e){
            if(child==p){try{p.StandardInput.Close();}catch{}child=null;}
            p.Dispose();State="启动失败，请重新开启";App.Log("island "+e.GetType().Name);
        }
    }
    void Receive(Process p,string message){
        if(child!=p || stopping || closed)return;
        if(message=="ready"){Ready=true;State="正在运行";changed();return;}
        if(!agents||!Ready||!message.StartsWith("activity:"))return;
        var flags=message[9..].Split(',');
        var samples=flags.Where(x=>x is "Antigravity" or "WorkBuddy" or "Claude Code")
            .Distinct().Select(x=>new AgentSample(x,"",DateTime.Now,-1)).ToArray();
        activity(flags.Contains("Codex"),flags.Contains("done"),samples);
    }
    public bool Send(string command){
        if(child==null||stopping||closed)return false;
        try{child.StandardInput.WriteLine(command);child.StandardInput.Flush();return true;}
        catch(Exception e){App.Log("island pipe "+e.GetType().Name);return false;}
    }
    void Exited(Process p){
        if(child!=p)return;
        int code=p.ExitCode;
        bool planned=stopping;
        p.Dispose();child=null;Ready=stopping=false;
        if(closed)return;
        if(Environment.TickCount64-started>60000)failures=0;
        State=!enabled?"已关闭":code==17?"已有独立岛，请先退出旧版":"已退出，请重新开启";
        if(enabled && planned)Start();
        else if(enabled && code!=17 && ++failures<=2){
            State="正在恢复";
            _=Retry(failures*1500);
        }
        changed();
    }
    async Task Retry(int delay){
        await Task.Delay(delay).ConfigureAwait(false);
        if(!ui.HasShutdownStarted)await ui.InvokeAsync(()=>{if(!closed&&enabled&&child==null){Start();changed();}});
    }
    public void Dispose(){
        closed=true;
        if(child==null)return;
        try{child.StandardInput.Close();child.WaitForExit(2200);}catch{}
        child.Dispose();child=null;
    }
}
