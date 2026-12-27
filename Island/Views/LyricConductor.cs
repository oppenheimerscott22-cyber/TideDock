using System.Windows;
using System.Windows.Threading;
using AI_Island.Services;
using Microsoft.Win32;
using TideLyrics;

namespace AI_Island.Views;

// All presentation state is owned by the island dispatcher. The one outstanding
// worker is replaceable by generation; late OCR never crosses a song change.
internal static class LyricConductor {
    static IslandWindow? host;
    static LyricPendant? view;
    static DispatcherTimer? clock;
    static CancellationTokenSource stop=new();
    static MediaCard? song;
    static LyricSheet? sheet;
    static string main="",lower="";
    static PlayerWords.Pair source;
    static bool lost;
    static bool enabled,reading,manual,picking,first=true,ended;
    static long preview,probeAt,expires,pauseAt;
    static long Now=>Environment.TickCount64;
    static bool Asleep=>ended || App.ShuttingDown || MsgPopupWindow.Locked ||
        SystemUiTracker.IsFullscreen || host is not {IsVisible:true,IsLoaded:true};
    static bool Same(MediaCard? a,MediaCard? b)=>a?.Title==b?.Title && a?.Artist==b?.Artist && a?.Source==b?.Source;
    static void Attach(){
        if(host!=null || App.ShuttingDown || ended)return;
        host=IslandWindow.Ensure();
        clock=new DispatcherTimer(DispatcherPriority.Background);
        clock.Tick+=(_,_)=>Pulse();
        host.IsVisibleChanged+=(_,_)=>Surfaces();
        host.Loaded+=(_,_)=>Surfaces();
        host.Closed+=(_,_)=>{
            ended=true;enabled=false;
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
    static void Reset(){
        LyricLease.Release();source=default;lost=false;
        stop.Cancel();stop.Dispose();stop=new();
        probeAt=expires=pauseAt=0;
        manual=false;sheet=null;main=lower="";song=null;
    }
    internal static void Configure(bool active){
        if(ended || enabled==active)return;
        enabled=active;
        if(active)Attach();
        Reset();preview=0;first=true;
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
        if(enabled && preview==0)Arm(50);
    }
    internal static void Reanchor(){
        if(view?.IsVisible==true)view.Dispatcher.InvokeAsync(()=>{if(view?.IsVisible==true)view.Locate();},DispatcherPriority.Loaded);
    }
    internal static void Surfaces(){
        if(ended || host==null)return;
        if(Asleep){
            Park();Reset();Arm(0);preview=0;first=true;return;
        }
        if(MsgPopupWindow.Showing || PopupPageWindow.IsOpen)Park();
        if(enabled || preview>0)Arm(65);
    }
    static void Park(){
        if(view?.IsVisible!=true)return;
        view.Park();
        if(host!=null)host.Resources["LyricGap"]=new Thickness();
    }
    static void Present(string text,string below){
        if(host==null || Asleep || text==""){Park();return;}
        if(MsgPopupWindow.Showing)LyricAnnounce();
        if(PopupPageWindow.IsOpen || MsgPopupWindow.Showing || picking){Park();return;}
        view??=new(host);
        if(!view.IsVisible)host.Resources["LyricGap"]=new Thickness(0,0,25,0);
        view.Caption(text,below);
        view.Present(first);first=false;
    }
    static void LyricAnnounce()=>MsgPopupWindow.YieldAutomaticSong();
    static void Replace(string text,string next,bool file){
        if(source.Handle!=0 && !LyricLease.InUse && !LyricLease.TryAgain(source.Handle)){
            Park();SuiteLink.LyricStatus("keep");return;
        }
        Present(text,next);
        if(view?.IsVisible!=true)return;
        if(source.Handle!=0 && !LyricLease.Take(source.Handle,source.Pid)){
            Park();SuiteLink.LyricStatus("keep");return;
        }
        string sourceState=file?"lrc":source.Player is "cloudmusic" or "QQMusic"?source.Player:"native";
        SuiteLink.LyricStatus(sourceState+":"+LyricLease.Mode);
    }
    internal static void Preview(){
        Attach();if(Asleep)return;
        preview=Now;Park();first=true;
        PopupPageWindow.CloseSelf();MsgPopupWindow.YieldToUser();
        Arm(30);
    }
    static void Info(string text)=>MsgPopupWindow.Post(new("preview","桌面歌词",text,"\uE8D2",Duration:4500),true);
    internal static async void Pick(){
        if(picking || ended)return;
        if(!enabled){Info("请先在顶部智能岛设置里打开桌面歌词。");return;}
        if(IslandMedia.LyricTrack is not {} track){
            Info("请先在支持 Windows 媒体联动的播放器中播放歌曲，再关联 LRC。");return;
        }
        picking=true;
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
    static async void Query(string app,CancellationToken token){
        if(reading || token.IsCancellationRequested)return;
        reading=true;
        try{
            var line=await Task.Run(()=>PlayerWords.Read(app,token),token);
            if(token.IsCancellationRequested || Asleep)return;
            if(!string.IsNullOrEmpty(line.Main)){
                source=line;lost=false;
                main=line.Main;lower=line.Next;expires=Now+2100;
                probeAt=Now+410;Arm(24);
            }else probeAt=Now+(main==""?2600:460);
        }catch(OperationCanceledException){}catch(Exception){probeAt=Now+3300;}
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
        if(!Same(song,track)){
            Reset();song=track;
            if(track!=null)Load(track,stop.Token);
            if(view?.IsVisible==true)Park();
            first=true;
        }
        song=track;
        if(track is {Playing:false}){
            if(pauseAt==0)pauseAt=now;
            if(now-pauseAt<2740){Arm(240);return;}
            Park();LyricLease.Release();first=true;main=lower="";source=default;SuiteLink.LyricStatus("paused");return;
        }
        pauseAt=0;
        string exe=track==null?"":PlayerWords.Player(track.Source);
        int time=sheet==null?-1:IslandMedia.LyricTime();
        bool timed=sheet!=null && time>=0;
        bool canRead=track==null || exe!="";
        if(canRead && now>=probeAt && !reading)Query(exe,stop.Token);
        if(now>=expires && source.Handle!=0){
            lost=true;
            LyricLease.Release(true);main=lower="";source=default;
        }
        if(canRead && main!="" && !(manual && timed)){
            Replace(main,lower,false);
        }else if(timed && track!=null){
            var lyric=sheet!.At(time);
            Replace(lyric.Main==""?track.Title:lyric.Main,lyric.Next,true);
        }else if(view?.Held!=true){
            Park();first=true;
            SuiteLink.LyricStatus(lost?"restored":sheet!=null?"clock":"waiting");
        }
        if(timed)Arm(145);
        else if(canRead)Arm(reading?450:(int)Math.Clamp(probeAt-now,90,2800));
        else if(sheet!=null)Arm(800);
    }
}
