using System.Windows;
using System.Windows.Threading;
using AI_Island.Services;
using Microsoft.Win32;
using TideLyrics;

namespace AI_Island.Views;

// All presentation state is owned by the island dispatcher. The one outstanding
// worker is replaceable by generation; late samples never cross a song change.
internal static class LyricConductor {
    static IslandWindow? host;
    static LyricPendant? view;
    static DispatcherTimer? clock;
    static CancellationTokenSource stop=new();
    static MediaCard? song;
    static LyricSheet? sheet;
    static string main="",lower="";
    static PlayerWords.Pair source;
    static bool lost,checkedPlayer;
    static bool enabled,reading,manual,picking,first=true,ended;
    static long preview,probeAt,expires;
    static long Now=>Environment.TickCount64;
    // Deadline is measured from the start of a sample, not the end of OCR.
    internal const int LiveInterval=84;
    static bool Asleep=>ended || App.ShuttingDown || MsgPopupWindow.Locked ||
        SystemUiTracker.IsFullscreen || host is not {IsVisible:true,IsLoaded:true};
    static bool Same(MediaCard? a,MediaCard? b)=>a?.Title==b?.Title && a?.Artist==b?.Artist && a?.Source==b?.Source;
    static Action? afterReturn;
    static bool returned;
    internal static bool Returning=>afterReturn!=null;
    internal static bool Holding=>view?.Held==true;
    // Notice admission checks presentation, not whether a player process exists.
    internal static bool Arriving=>!Asleep && (Returning || view?.Forming==true ||
        (preview>0 && Now-preview<1800 && view?.IsVisible!=true));
    internal static bool Probing=>enabled && !Asleep && view?.IsVisible!=true &&
        (reading || IslandMedia.LyricTrack is {Playing:true} && (first || song==null));
    internal static bool NoticeAnchor(out Point edge,out Vector halfSpan,out int sign){
        edge=default;halfSpan=default;sign=1;
        return view!=null && view.NoticeAnchor(out edge,out halfSpan,out sign);
    }
    internal static void Recall(Action merge){
        if(Returning)return;
        if(preview!=0 || ended){merge();return;}
        // A minimized player can withdraw its Windows media session while
        // keeping its own lyric renderer alive. Fold the transport only.
        if(enabled && !Asleep && IslandMedia.LyricTrack==null && source.Ready &&
            LyricLease.InUse && PlayerWords.MinimizedPlayer(source.Handle,source.Pid,source.Player)){
            CloseControls();Reset(true);returned=false;
            merge();Reanchor();Arm(1);return;
        }
        afterReturn=merge;
        Arm(0);CloseControls();
        if(view?.IsVisible==true && !Asleep)view.ReturnHome(Arrived);
        else Arrived();
    }
    static void Arrived(){
        if(afterReturn is not {} merge)return;
        afterReturn=null;
        Park();first=true;returned=true;
        // A paused player's own desktop strip must not flash back on screen.
        // Release ownership on a real exit, switching off lyrics or shutdown.
        bool pause=IslandMedia.LyricTrack is {Playing:false} current && Same(song,current);
        Reset(pause && LyricLease.InUse);
        if(enabled)SuiteLink.LyricStatus(pause?"paused":"waiting");
        merge();
        // A new, independent strip does not necessarily generate a media
        // event. Watch for it without reopening the transport on pause.
        if(enabled && !Asleep)Arm(180);
    }
    internal static void Resume(){
        returned=false;
        if(!Returning)return;
        afterReturn=null;view?.CancelReturn();
        first=false;probeAt=0;
    }
    // Both hit surfaces share one drawer. A grace interval bridges the open air
    // under the capsule; the silver chain itself remains click-through.
    static FrameworkElement? overMusic;
    static DispatcherTimer? closeTools;
    internal static bool ControlsOpen {get;private set;}
    internal static void EnterMusic(FrameworkElement cell){
        overMusic=cell;
        OpenControls(false);
    }
    internal static void LeaveMusic(FrameworkElement cell){
        if(overMusic!=cell)return;
        overMusic=null;CloseLater(650);
    }
    internal static void OverLyrics(bool over){
        if(over)OpenControls(false);
        else CloseLater(480);
    }
    static void CloseLater(int delay){
        if(!ControlsOpen || closeTools==null)return;
        closeTools.Stop();closeTools.Interval=TimeSpan.FromMilliseconds(delay);closeTools.Start();
    }
    static void CloseControls(){
        closeTools?.Stop();
        overMusic=null;ControlsOpen=false;view?.SetTools(null);
    }
    internal static void OpenControls(bool deliberate){
        if(ended || picking || Returning || preview!=0 || IslandMedia.LyricTrack is not {} track)return;
        Attach();
        if(Asleep || host?.WaitingForEntrance==true)return;
        if(PopupPageWindow.IsOpen)PopupPageWindow.CloseSelf();
        if(MsgPopupWindow.HasMedia)MsgPopupWindow.YieldAutomaticSong();
        if(MsgPopupWindow.HasMedia)MsgPopupWindow.Forget("media");
        closeTools?.Stop();
        ControlsOpen=true;
        if(view?.IsVisible!=true)PresentTrack(track);
        else view.SetTools(track);
        if(deliberate)CloseLater(4200);
    }
    static void PresentTrack(MediaCard track){
        string app=IslandMedia.Label(track.Source);
        Present(track.Title,track.Artist==app || track.Artist=="" ? app : track.Artist+"  ·  "+app);
    }
    static void Attach(){
        if(host!=null || App.ShuttingDown || ended)return;
        host=IslandWindow.Ensure();
        clock=new DispatcherTimer(DispatcherPriority.Background);
        clock.Tick+=(_,_)=>Pulse();
        closeTools=new DispatcherTimer(DispatcherPriority.Input);
        closeTools.Tick+=(_,_)=>{
            if(view?.Held==true)return;
            closeTools.Stop();
            if(overMusic is {IsMouseOver:true,IsHitTestVisible:true} || view?.OverPlate==true)return;
            CloseControls();
            if(returned || !enabled)Park();else Arm(1);
        };
        host.IsVisibleChanged+=(_,_)=>Surfaces();
        host.Loaded+=(_,_)=>Surfaces();
        host.Closed+=(_,_)=>{
            ended=true;enabled=false;afterReturn=null;CloseControls();
            LyricLease.Release();
            clock.Stop();stop.Cancel();view=null;host=null;
        };
    }
    static void Arm(int ms){
        if(clock==null || ended)return;
        clock.Stop();
        if(ms<=0)return;
        clock.Interval=TimeSpan.FromMilliseconds(ms);clock.Start();
    }
    static void Reset(bool keepStrip=false){
        if(!keepStrip){LyricLease.Release();source=default;main=lower="";}
        lost=checkedPlayer=false;
        stop.Cancel();stop.Dispose();stop=new();
        probeAt=0;expires=keepStrip?Now+1800:0;
        manual=false;sheet=null;song=null;
    }
    internal static void Configure(bool active){
        if(ended || enabled==active)return;
        Arrived();returned=false;
        enabled=active;
        if(active)Attach();
        CloseControls();Reset();preview=0;first=true;
        LyricLease.Restart();
        SuiteLink.LyricStatus(enabled?"waiting":"off");
        if(!active){
            Arm(0);view?.Close();view=null;
            if(host!=null)host.Resources["LyricGap"]=new Thickness();
            return;
        }
        Arm(20);
    }
    internal static void TrackChanged(){
        if(Returning)return;
        if(ControlsOpen){
            if(IslandMedia.LyricTrack is {} current){
                view?.SetTools(current);
                if(!enabled || !Same(song,current))PresentTrack(current);
            }else {CloseControls();Park();}
        }
        if(enabled && preview==0)Arm(50);
    }
    internal static void Reanchor(){
        if(view?.IsVisible==true)view.Dispatcher.InvokeAsync(()=>{if(view?.IsVisible==true)view.Locate();},DispatcherPriority.Loaded);
    }
    internal static void Surfaces(){
        if(ended || host==null)return;
        if(Returning && (Asleep || PopupPageWindow.IsOpen))Arrived();
        if(Asleep){
            CloseControls();Park();Reset();Arm(0);preview=0;first=true;return;
        }
        if(PopupPageWindow.IsOpen)Park();
        else if(ControlsOpen && IslandMedia.LyricTrack is {} current && view?.IsVisible!=true)PresentTrack(current);
        if(enabled || preview>0)Arm(65);
    }
    static void Park(){
        if(view?.IsVisible!=true)return;
        view.Park();
        if(host!=null)host.Resources["LyricGap"]=new Thickness();
    }
    static void Present(string text,string below,LyricInk? ink=null){
        if(host==null || Asleep || (text=="" && ink==null)){Park();return;}
        if(MsgPopupWindow.HasMedia)LyricAnnounce();
        if(PopupPageWindow.IsOpen || picking){Park();return;}
        view??=new(host);
        if(!view.IsVisible)host.Resources["LyricGap"]=new Thickness(0,0,25,0);
        if(ink!=null)view.ShowInk(ink);else view.Caption(text,below);
        view.Present(first && !ControlsOpen);
        view.SetTools(ControlsOpen?IslandMedia.LyricTrack:null);
        first=false;
    }
    static void LyricAnnounce()=>MsgPopupWindow.YieldAutomaticSong();
    static void Replace(string text,string next,bool file){
        bool park=source.Handle!=0 && !PlayerWords.IconicStrip(source.Handle,source.Pid);
        if(park && !LyricLease.InUse && !LyricLease.TryAgain(source.Handle)){
            if(ControlsOpen && song!=null)PresentTrack(song);else Park();
            SuiteLink.LyricStatus("keep");return;
        }
        Present(text,next,file?null:source.Ink);
        if(view?.IsVisible!=true)return;
        if(park && !LyricLease.Take(source.Handle,source.Pid)){
            if(ControlsOpen && song!=null)PresentTrack(song);else Park();
            SuiteLink.LyricStatus("keep");return;
        }
        string sourceState=file?"lrc":source.Player is "cloudmusic" or "QQMusic"?source.Player:"native";
        SuiteLink.LyricStatus(sourceState+":"+LyricLease.Mode);
    }
    internal static void Preview(){
        Attach();if(Asleep)return;
        Arrived();
        CloseControls();preview=Now;Park();first=true;
        PopupPageWindow.CloseSelf();
        Arm(30);
    }
    static void Info(string text)=>MsgPopupWindow.Post(new("preview","桌面歌词",text,"\uE8D2",Duration:4500),true);
    internal static async void Pick(){
        if(picking || ended)return;
        if(!enabled){Info("请先在顶部智能岛设置里打开桌面歌词。");return;}
        if(IslandMedia.LyricTrack is not {} track){
            Info("请先在支持 Windows 媒体联动的播放器中播放歌曲，再关联 LRC。");return;
        }
        CloseControls();picking=true;
        try{
            var file=new OpenFileDialog{Title="为当前歌曲关联本地歌词",Filter="LRC 时间轴歌词|*.lrc",
                InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),CheckFileExists=true};
            if(file.ShowDialog(host)!=true)return;
            var path=file.FileName;
            if(!enabled || !Same(track,IslandMedia.LyricTrack))return;
            var loaded=await Task.Run(()=>LyricSheet.Associate(track,path));
            if(ended || !enabled || !Same(track,IslandMedia.LyricTrack))return;
            if(loaded==null){Info("未发现有效的时间标签，请选择 1 MB 内的 LRC 文件。");return;}
            Reset();song=track;manual=true;sheet=loaded;preview=0;first=true;
            if(IslandMedia.LyricTime()<0)Info("已关联。当前播放器尚未提供播放进度，仍可使用播放器的桌面歌词。");
        }catch(Exception ex){App.Log("LRC picker "+ex.GetType().Name);}
        finally{picking=false;Arm(30);}
    }
    static async void Load(MediaCard track,CancellationToken token){
        try{
            var result=await Task.Run(()=>LyricSheet.Find(track),token);
            if(!token.IsCancellationRequested && !manual && result!=null){
                sheet=result;Arm(30);
            }
        }catch(OperationCanceledException){}catch(Exception ex){App.Log("LRC local "+ex.GetType().Name);}
    }
    const int IdleInterval=1350;
    // A missing session is not the same as a confirmed pause. Both permit
    // taking over a minimized player's strip; only the former shows lyrics.
    static bool Standby(MediaCard? track)=>track is not {Playing:true} &&
        (returned || (track!=null && host?.MusicVisible!=true));
    static void WatchMinimized(MediaCard? track){
        if(ControlsOpen || picking || PopupPageWindow.IsOpen)return;
        if(track!=null && view?.IsVisible==true){Recall(()=>{});return;}
        string player=track==null?"":PlayerWords.Player(track.Source);
        if(track!=null && player=="")return;
        if(track!=null && LyricLease.InUse && source.Player==player &&
            LyricStrip.Match(source.Handle,source.Pid)){
            Arm(IdleInterval);return;
        }
        if(reading){Arm(150);return;}
        Query(player,false,stop.Token,true);
    }
    static async void Query(string app,bool timed,CancellationToken token,bool standby=false){
        if(reading || token.IsCancellationRequested)return;
        reading=true;
        try{
            long began=Now;
            bool linked=manual && timed;
            var line=await Task.Run(()=>standby ? PlayerWords.SampleMinimized(app,token) :
                PlayerWords.Sample(app,token,linked),token);
            if(token.IsCancellationRequested || Returning || Asleep)return;
            if(standby){
                var current=IslandMedia.LyricTrack;
                if(!enabled || preview!=0 || ControlsOpen || picking || PopupPageWindow.IsOpen)return;
                if(!Standby(current) || app!=(current==null?"":PlayerWords.Player(current.Source))){
                    Arm(30);return;
                }
                if(!line.Ready || !LyricLease.TryAgain(line.Handle)){Arm(IdleInterval);return;}
                if(current!=null){
                    if(!PlayerWords.IconicStrip(line.Handle,line.Pid) && LyricLease.Take(line.Handle,line.Pid))
                        source=line;
                    SuiteLink.LyricStatus("paused");Arm(IdleInterval);return;
                }
                returned=false;
            }
            checkedPlayer=true;
            if(line.Ready || (timed && app!="" && line.Handle!=0)){
                source=line;lost=false;
                main=line.Main;lower=line.Next;expires=Now+2100;
                int step=linked?850:!LyricLease.TryAgain(line.Handle)?1200:
                    (PopupPageWindow.IsOpen)?250:LiveInterval;
                probeAt=Math.Max(Now+24,began+step);
                if(preview==0)Arm(1);
            }else{
                int retry=source.Handle!=0?120:line.Handle!=0?220:1250;
                probeAt=Now+retry;
                if(preview==0)Arm(timed?35:retry);
            }
        }catch(OperationCanceledException){}catch(Exception){
            if(!token.IsCancellationRequested){probeAt=Now+3300;if(standby && enabled && preview==0)Arm(3300);}
        }
        finally{reading=false;}
    }
    static void Pulse(){
        try{Update();}
        catch(Exception ex){
            App.Log("lyric presentation "+ex.GetType().Name);
            LyricLease.Release();Park();Arm(enabled?3100:0);
        }
    }
    static void Update(){
        Arm(0);
        if(host?.WaitingForEntrance==true)return;
        if(Returning)return;
        if(Asleep){LyricLease.Release();Park();return;}
        long now=Now;
        if(preview>0){
            if(now-preview<12500 || view?.Held==true){
                SuiteLink.LyricStatus("preview");
                switch((now-preview)/3850){
                    case 0:Present("海面收拢了夜色","一滴月光，落在掌心");break;
                    case 1:Present("一滴月光，落在掌心","风把银色的回声系在岸边");break;
                    default:Present("风把银色的回声系在岸边","动效预览  ·  拖动卡片，松手回摆");break;
                }
                Arm(250);return;
            }
            preview=0;Park();first=true;
            if(!enabled)SuiteLink.LyricStatus("off");
            else if(source.Handle!=0){expires=now+2100;probeAt=0;}
        }
        if(!enabled)return;
        var track=IslandMedia.LyricTrack;
        if(Standby(track)){WatchMinimized(track);return;}
        if(!Same(song,track)){
            bool keep=track!=null && track.Playing && source.Ready && LyricLease.InUse &&
                source.Player==PlayerWords.Player(track.Source);
            Reset(keep);song=track;
            if(track!=null)Load(track,stop.Token);
            if(!keep){
                if(ControlsOpen && track!=null)PresentTrack(track);
                else {Park();first=true;}
            }
        }
        song=track;
        if(track is {Playing:false}){
            // A single timer in IslandWindow owns the pause grace period. The
            // lyric view never disappears independently of its music capsule.
            if(ControlsOpen && view?.IsVisible!=true)PresentTrack(track);
            else if(!ControlsOpen && host?.MusicVisible!=true && view?.IsVisible==true)Recall(()=>{});
            return;
        }
        string exe=track==null?"":PlayerWords.Player(track.Source);
        int time=sheet==null?-1:IslandMedia.LyricTime();
        bool timed=sheet!=null && time>=0;
        bool canRead=track==null || exe!="";
        if(canRead && now>=probeAt && !reading)Query(exe,timed,stop.Token);
        if(now>=expires && source.Handle!=0){
            lost=true;
            LyricLease.Release(true);main=lower="";source=default;
        }
        if(canRead && source.Ready && !(manual && timed)){
            Replace(main,lower,false);
        }else if(timed && track!=null && (!canRead || checkedPlayer)){
            var lyric=sheet!.At(time);
            Replace(lyric.Main==""?track.Title:lyric.Main,lyric.Next,true);
        }else if(view?.Held!=true){
            if(ControlsOpen && track!=null)PresentTrack(track);
            else {Park();first=true;}
            SuiteLink.LyricStatus(lost?"restored":sheet!=null?"clock":"waiting");
        }
        if(timed)Arm(55);
        else if(canRead)Arm(reading?420:(int)Math.Clamp(probeAt-Now,10,2400));
        else if(sheet!=null)Arm(800);
    }
}
