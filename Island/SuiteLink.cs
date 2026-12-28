using System.IO;
using System.Text;
using System.Windows;
using AI_Island.Views;

namespace AI_Island;

internal static class SuiteLink {
    internal static bool Managed=Environment.GetCommandLineArgs().Contains("--suite");
    internal static bool Agents=!Managed || Environment.GetCommandLineArgs().Contains("--agents");
    internal static volatile bool Messages,Cloud,Balances,Weather,Media,Tasks,Flashes,Toasts;
    internal static long ToastSince;
    internal static void Options(string options){
        var flags=options.Split(',');
        Messages=flags.Contains("messages");
        Cloud=Messages && flags.Contains("cloud");
        Balances=flags.Contains("balances");
        Media=flags.Contains("media");
        Tasks=flags.Contains("tasks");
        Flashes=flags.Contains("flashes");
        bool toasts=flags.Contains("toasts");
        if(toasts!=Toasts){
            Interlocked.Exchange(ref ToastSince,DateTimeOffset.UtcNow.UtcTicks);
            Toasts=toasts;
            ToastStatus(toasts?"checking":"off");
        }
        Services.NoticeRelay.Configure(flags.Contains("island-banners"));
        Services.IslandMedia.Configure(Media);
        LyricConductor.Configure(Media && flags.Contains("lyrics"));
        IslandWindow.Ensure().SetRecordEnabled(Media && !flags.Contains("record-off"));
        var shelf=IslandWindow.Ensure();
        shelf.SetDownloadRelay(Tasks);
        try{pipe?.WriteLine("shelf:"+(shelf.DownloadReady?"ready":Tasks?"unavailable":"off"));}catch(IOException){}
        if(!Messages)MsgPopupWindow.Forget("im");
        if(!Balances)MsgPopupWindow.Forget("balance");
        if(!Toasts)MsgPopupWindow.Forget("toast");
        if(!Flashes)MsgPopupWindow.Forget("flash");
        if(!Tasks){MsgPopupWindow.Forget("progress");MsgPopupWindow.Forget("agent");}
        bool weather=flags.Contains("weather");
        if(Weather!=weather){
            Weather=weather;
            if(weather)Services.WeatherService.Start();else Services.WeatherService.Stop();
        }
        if(Messages||Toasts)Services.ImMonitorService.Start();
        if(Balances){Services.BalanceLedgerService.Start();Services.QwenBalanceService.Start();}
        PopupPageWindow.SyncOptions();
    }
    internal static System.Windows.Media.FontFamily CapsuleFace(int index){
        const string fallback="Microsoft YaHei UI, Segoe UI";
        if(index==0){
            try{
                var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","Fonts");
                if(File.Exists(Path.Combine(folder,"MiSans-Regular.ttf")))
                    return new System.Windows.Media.FontFamily(new Uri(folder+Path.DirectorySeparatorChar),"./MiSans-Regular.ttf#MiSans, "+fallback);
            }catch(ArgumentException){}
        }
        return new System.Windows.Media.FontFamily(index switch {
            1=>fallback,2=>"Segoe UI, Microsoft YaHei UI",3=>"DengXian, "+fallback,
            4=>"Consolas, "+fallback,_=>"MiSans, "+fallback
        });
    }
    internal static Action<string>? Local;
    internal static bool Parked;
    sealed class LocalWriter : StringWriter {
        public override void WriteLine(string? line){if(line!=null)Local?.Invoke(line);}
    }
    static TextWriter? pipe;
    static string toastStatus="";
    static string lyricStatus="";
    static string recordStatus="";
    internal static void DragHint(TideDock.Native.FileKind kinds){
        try{pipe?.WriteLine("drag:"+((int)kinds));}catch(IOException){}
    }
    internal static void RecordStatus(string state){
        if(recordStatus==state)return;
        recordStatus=state;
        try{pipe?.WriteLine("record:"+state);}catch(IOException){}
    }
    internal static void LyricStatus(string state){
        if(lyricStatus==state)return;
        lyricStatus=state;
        try{pipe?.WriteLine("lyrics:"+state);}catch(IOException){}
    }
    internal static void BannerStatus(int count){
        try{pipe?.WriteLine("banners:"+count);}catch(IOException){}
    }
    internal static void ToastShown(){
        try{pipe?.WriteLine("toastShown");}catch(IOException){}
    }
    internal static void ToastStatus(string status,long sampled=0){
        var ui=Application.Current?.Dispatcher;
        if(ui==null || ui.HasShutdownStarted)return;
        if(sampled==0)sampled=Environment.TickCount64;
        if(!ui.CheckAccess()){ui.InvokeAsync(()=>ToastStatus(status,sampled));return;}
        if(!Toasts && status=="ready")status="off";
        Services.NoticeRelay.Read(status=="ready",sampled);
        if(toastStatus==status)return;
        toastStatus=status;
        try{pipe?.WriteLine("toasts:"+status);}catch(IOException){}
    }
    internal static void NotificationCenter(){
        try{pipe?.WriteLine("center");}catch(IOException){}
    }
    internal static void OpenUpdates(){
        try{pipe?.WriteLine("openUpdates");}catch(IOException){}
    }
    internal static void ArrivalDone(long cue,int first,int frames,int elapsed){
        try{pipe?.WriteLine($"arrived:{cue}:{first}:{frames}:{elapsed}");}catch(IOException){}
    }
    internal static void Command(IslandWindow island,string command){
        if(command=="host:park"){
            Parked=true;
            Options("");
            Agents=false;island.SetAgentFeed(false);
            island.ApplyFullscreen(true);
            foreach(Window w in Application.Current.Windows.Cast<Window>().ToArray())
                if(w!=island && w.GetType().Assembly==typeof(SuiteLink).Assembly && w.IsVisible)w.Close();
            return;
        }
        if(command=="host:resume"){
            Parked=false;island.ApplyFullscreen(Services.SystemUiTracker.IsFullscreen);return;
        }
        if(Parked)return;

        if(command.StartsWith("arrival:",StringComparison.Ordinal)){
            var tokens=command.Split(':');
            if(tokens.Length==3 && tokens[1] is "boot" or "preview" && long.TryParse(tokens[2],out var cue))
                island.ReceiveArrival(cue,tokens[1]=="boot");
            return;
        }
        if(command.StartsWith("font:") && int.TryParse(command[5..],out var face)){
            island.Resources["CapsuleFace"]=CapsuleFace(face);return;
        }
        if(command.StartsWith("options:")){Options(command[8..]);return;}
        if(command.StartsWith("release:",StringComparison.Ordinal)){
            MsgPopupWindow.ReleaseNotice(command[8..]);return;
        }
        if(command.StartsWith("progress:") || command.StartsWith("flash:")){
            Services.DockBubbleSignals.Receive(command);return;
        }
        switch(command){
        case "previewBubble":MsgPopupWindow.Preview();break;
        case "previewLyrics":LyricConductor.Preview();break;
        case "chooseLyrics":LyricConductor.Pick();break;
        case "mediaBubble":Services.IslandMedia.Reveal();break;
        case "toastAccess":Services.ImMonitorService.RequestAccess();break;
        case "perf": PerfPanelWindow.Open();break;
        case "usage": TokenWindow.Open();break;
        case "course": CourseWindow.Open();break;
        case "popup": PopupPageWindow.OpenBelow(island);break;
        case "feed:on": case "feed:off":
            Agents=command=="feed:on";island.SetAgentFeed(Agents);
            if(!Agents)MsgPopupWindow.Forget("agent");break;
        }

    }
    internal static void Attach(IslandWindow island){
        if(!Managed)return;
        if(Local!=null){pipe=new LocalWriter();pipe.WriteLine("ready");return;}
        pipe=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
        pipe.WriteLine("ready");
        _=Task.Run(async ()=>{
            try{
                using var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
                while(await input.ReadLineAsync() is string command){
                    await island.Dispatcher.InvokeAsync(()=>Command(island,command));
                }
            }catch(Exception ex){App.Log("suite "+ex.GetType().Name);}
            finally{
                if(!island.Dispatcher.HasShutdownStarted)await island.Dispatcher.InvokeAsync(()=>{
                    IslandWindow.AllowClose();Application.Current.Shutdown();
                });
            }
        });
    }
    internal static void Publish(bool codex,bool done,Services.AgentSample[] others){
        if(pipe==null || !Agents)return;
        // The dock protocol only knows the family-level busy indicator. Keep
        // the two rows separate on the island, not in this outgoing summary.
        var flags=others.Select(s=>Services.LocalTokenStats.IsBuddy(s.App)?"WorkBuddy":s.App)
            .Where(s=>s is "WorkBuddy" or "Claude Code" or "Antigravity").Distinct().ToList();
        if(codex)flags.Add("Codex");
        if(done)flags.Add("done");
        try{pipe.WriteLine("activity:"+string.Join(",",flags));}catch(IOException){}
    }
}
