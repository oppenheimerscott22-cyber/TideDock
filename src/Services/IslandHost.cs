using System.Diagnostics;
using System.Text;
using System.Windows.Threading;

namespace TideDock.Services;

// Only launch the bundled module. Standard streams are private to this child:
// commands in, ready and activity flags out. No chat text or file paths.
internal sealed class IslandHost(Dispatcher ui,Action changed,Action<bool,bool,AgentSample[]> activity):IDisposable {
    Process? child;
    internal Func<(string Sky,string Detail,string Song,string Artist,bool Playing,System.Windows.Media.ImageSource? Art,Func<int,Task<bool>>? Control)>? SpaceNow;
    Action<string>? local;
    bool legacy;
    int epoch;
    void Embedded(bool welcome,bool linked){
        string folder=Path.Combine(AppContext.BaseDirectory,"Island");
        var context=System.Runtime.Loader.AssemblyLoadContext.Default;
        System.Reflection.Assembly? Resolve(System.Runtime.Loader.AssemblyLoadContext loader,System.Reflection.AssemblyName key){
            if(key.Name is not ("ExcelDataReader" or "System.Management" or "System.Diagnostics.PerformanceCounter" or "System.Configuration.ConfigurationManager" or "System.CodeDom" or "System.Management.Infrastructure"))return null;
            string path=Path.Combine(folder,key.Name+".dll");
            return File.Exists(path)?loader.LoadFromAssemblyPath(path):null;
        }
        context.Resolving+=Resolve;
        try{
            var type=context.LoadFromAssemblyPath(Path.Combine(folder,"AI-Island.dll")).GetType("AI_Island.App",true)!;
            if(type.GetMethod("SpaceNow") is {} snapshot)
                SpaceNow=snapshot.CreateDelegate<Func<(string,string,string,string,bool,System.Windows.Media.ImageSource?,Func<int,Task<bool>>?)>>();
            var connect=type.GetMethod("Connect")!.CreateDelegate<Func<Action<string>,bool,bool,bool,Action<string>>>();
            State="正在启动";
            local=connect(message=>{
                int ticket=Volatile.Read(ref epoch);
                if(!ui.HasShutdownStarted)ui.InvokeAsync(()=>{
                    if(local!=null && enabled && ticket==epoch)Receive(null,message);
                });
            },agents,welcome,linked);
            // Only the embedded WPF host receives these callbacks. Never send
            // notice content, file names or handles to the legacy stdio channel.
            if(type.GetMethod("ConnectNotices") is {} bind && Notices!=null && OpenNotices!=null){
                var attach=bind.CreateDelegate<Func<Action<(long Id,string App,string Title,string Body,string Clock,bool Unread,bool Important,bool Masked)[]>,Action,Func<string,bool>,Action<long,string>>>();
                NoticeAction=attach(Notices,OpenNotices,App.ActivateNoticeSource);
            }
            App.Log("island embedded");
        }catch{context.Resolving-=Resolve;throw;}
    }
    bool enabled,agents,stopping,closed;
    int failures;
    long started;
    public bool Ready {get;private set;}
    public Action<(long Id,string App,string Title,string Body,string Clock,bool Unread,bool Important,bool Masked)[]>? Notices {get;set;}
    public Action? OpenNotices {get;set;}
    public Action<long,string>? NoticeAction {get;private set;}
    public Action? ManagePhone {get;set;}
    public Action? OpenUpdates {get;set;}
    public Action? OpenAccounts {get;set;}
    public Action? AccountsChanged {get;set;}
    public string PlanStates {get;private set;}="";
    internal Action<Native.FileKind>? DragHint {get;set;}
    internal string ShelfState {get;private set;}="off";
    string toastState="";
    int banners=-1,shown;
    public string ToastState=>toastState+(banners switch{
        -2=>" · 横幅设置异常，正在回退",
        >=0 when toastState=="已连接 Windows 通知"=>$" · 已接管 {banners} 个应用横幅 · 已弹出 {shown} 条通知",
        _=>""
    });
    public string LyricState {get;private set;}="";
    public string LyricMode {get;private set;}="off";
    public string RecordState {get;private set;}="off";
    public string State {get;private set;}="已关闭";
    public void Configure(bool on,bool feed,bool welcome=false,bool linked=false){
        bool retry=on && !enabled;
        enabled=on;agents=feed;
        if(local!=null){
            if(!on && Ready){
                epoch++;Ready=false;local("host:park");State="已关闭";ShelfState="off";
                DragHint?.Invoke(Native.FileKind.None);
            }else if(on){
                if(retry){epoch++;local("host:resume");Ready=true;State="正在运行";}
                Send(feed?"feed:on":"feed:off");
            }
            changed();return;
        }
        if(!on){
            if(child!=null && !stopping){
                stopping=true;Ready=false;State="正在收起";
                try{child.StandardInput.Close();}catch(IOException){}
            }else if(child==null)State="已关闭";
        }else if(child==null){if(retry)failures=0;Start(welcome,linked);}
        else if(!stopping)Send(feed?"feed:on":"feed:off");
        changed();
    }
    void Start(bool welcome=false,bool linked=false){
        if(closed||!enabled||child!=null)return;
        if(!legacy && !File.Exists(Path.Combine(AppContext.BaseDirectory,"Island","separate.flag"))){
            try{Embedded(welcome,linked);return;}
            catch(Exception e){legacy=true;App.Log("island fallback "+e.GetBaseException());}
        }
        string file=Path.Combine(AppContext.BaseDirectory,"Island","AI-Island.exe");
        if(!File.Exists(file)){State="缺少组件，请重新安装";return;}
        var info=new ProcessStartInfo(file){
            WorkingDirectory=Path.GetDirectoryName(file)!,UseShellExecute=false,
            RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false),
            CreateNoWindow=true
        };
        info.ArgumentList.Add("--suite");
        if(welcome)info.ArgumentList.Add(linked?"--arrival-linked":"--arrival-solo");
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
    void Receive(Process? p,string message){
        if(child!=p || stopping || closed)return;
        if(message=="ready"){
            Ready=true;State="正在运行";changed();return;
        }
        if(message.StartsWith("arrived:",StringComparison.Ordinal) && Ready){
            var parts=message.Split(':');
            if(parts.Length==5 && long.TryParse(parts[1],out long cue) && int.TryParse(parts[2],out int first) &&
                int.TryParse(parts[3],out int frames) && int.TryParse(parts[4],out int elapsed))
                App.Log($"island arrival frames={frames} elapsed={elapsed}ms first={first}ms cue={cue}");
            return;
        }
        if(message=="center" && Ready){Views.DockSystemZone.NativeNotification();return;}
        if(Ready && message is "shelf:ready" or "shelf:off" or "shelf:unavailable"){
            ShelfState=message[6..];return;
        }
        if(Ready && message.StartsWith("drag:",StringComparison.Ordinal) &&
           uint.TryParse(message.AsSpan(5),out var flagsMask) && flagsMask<=511){
            DragHint?.Invoke((Native.FileKind)flagsMask);return;
        }
        if(message=="managePhone" && Ready){ManagePhone?.Invoke();return;}
        if(message=="openUpdates" && Ready){OpenUpdates?.Invoke();return;}
        if(message=="openAccounts" && Ready){OpenAccounts?.Invoke();return;}
        if(Ready && message.StartsWith("planStates:",StringComparison.Ordinal)){
            var states=message["planStates:".Length..];
            if(states.Length==5 && states.All(c=>c is >= '0' and <= '5') && PlanStates!=states){
                PlanStates=states;
                AccountsChanged?.Invoke();
            }
            return;
        }
        if(message.StartsWith("record:",StringComparison.Ordinal) && Ready){
            string state=message[7..] is "rotating" or "broken"?message[7..]:"off";
            if(state!=RecordState){RecordState=state;changed();}
            return;
        }
        if(message.StartsWith("lyrics:",StringComparison.Ordinal) && Ready){
            var tag=message[7..].Split(':');
            var mode=tag[0] switch{
                "cloudmusic"=>"已替代网易云音乐桌面歌词","QQMusic"=>"已替代 QQ 音乐桌面歌词",
                "native"=>"已替代播放器桌面歌词","lrc"=>"正在同步本地歌词",
                "preview"=>"正在预览 · 拖动试试","paused"=>"已暂停","waiting"=>"等待播放器桌面歌词",
                "held"=>"原歌词已接管，等待下一行",
                "restored"=>"取词中断，已交还播放器","keep"=>"已保留播放器原歌词",
                "clock"=>"等待播放器提供进度",_=>""
            };
            LyricMode=tag.Length==2 && tag[1]=="parked"?"replaced-parked":
                tag[0] is "waiting" or "restored" or "keep" or "paused" or "clock" or "preview" or "lrc"?tag[0]:"off";
            if(LyricState!=mode){LyricState=mode;changed();}
            return;
        }
        if(message=="toastShown" && Ready){shown++;return;}
        if(message.StartsWith("banners:",StringComparison.Ordinal) && Ready &&
           int.TryParse(message[8..],out int count) && count>=-2){
            if(count!=banners){banners=count;changed();}
            return;
        }
        if(message.StartsWith("toasts:",StringComparison.Ordinal) && Ready){
            var next=message[7..] switch{
                "ready"=>"已连接 Windows 通知","denied"=>"尚未获准读取通知","error"=>"通知服务暂不可用","off"=>"未开启系统通知",_=>"正在检查权限"
            };
            if(next!=toastState){toastState=next;changed();}
            return;
        }
        if(!agents||!Ready||!message.StartsWith("activity:"))return;
        var flags=message[9..].Split(',');
        var samples=flags.Where(x=>x is "Antigravity" or "WorkBuddy" or "Claude Code")
            .Distinct().Select(x=>new AgentSample(x,"",DateTime.Now,-1)).ToArray();
        activity(flags.Contains("Codex"),flags.Contains("done"),samples);
    }
    public bool Send(string command){
        if(local!=null){
            if(!enabled||closed)return false;
            try{local(command);return true;}catch(Exception e){App.Log("island command "+e.GetType().Name);return false;}
        }
        if(child==null||stopping||closed)return false;
        try{child.StandardInput.WriteLine(command);child.StandardInput.Flush();return true;}
        catch(Exception e){App.Log("island pipe "+e.GetType().Name);return false;}
    }
    void Exited(Process p){
        if(child!=p)return;
        DragHint?.Invoke(Native.FileKind.None);
        ShelfState="off";
        int code=p.ExitCode;
        bool planned=stopping;
        TideLyrics.LyricLease.Recover(p.Id);
        TideMusic.HeartWindow.Recover(p.Id);
        TideNotices.BannerLease.Recover(p.Id);
        p.Dispose();child=null;Ready=stopping=false;toastState=LyricState="";banners=-1;shown=0;RecordState=LyricMode="off";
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
        if(local!=null){
            try{local("host:exit");}catch(Exception e){App.Log("island stop "+e.GetType().Name);}
            local=null;
        }
        if(child==null)return;
        try{child.StandardInput.Close();child.WaitForExit(2200);}catch{}
        TideLyrics.LyricLease.Recover(child.Id);
        TideMusic.HeartWindow.Recover(child.Id);
        TideNotices.BannerLease.Recover(child.Id);
        child.Dispose();child=null;
    }
}
