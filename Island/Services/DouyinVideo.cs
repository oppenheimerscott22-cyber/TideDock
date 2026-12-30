using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Threading;
using Session=Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AI_Island.Services;
internal static partial class IslandMedia {
    internal static Action<MediaCard?>? VideoChanged;
    internal static MediaCard? Video {get;private set;}
    static Session? videoSession;
    static nint videoHwnd;
    static DispatcherTimer? videoTimer;
    static bool samplingVideo,controllingVideo;
    static long missingSince;
    static void MissVideo(){
        if(Video==null)return;
        long now=Environment.TickCount64;
        if(missingSince==0)missingSince=now;
        if(now-missingSince>=2200)PublishVideo(null,null,0);
    }
    internal static bool IsDouyin(string source){
        var name=source.Replace('\\','/').Split('/')[^1];
        return name.Equals("electron.app.douyin",StringComparison.OrdinalIgnoreCase)||
            name.Equals("douyin",StringComparison.OrdinalIgnoreCase)||name.Equals("douyin.exe",StringComparison.OrdinalIgnoreCase)||
            name.Equals("com.bytedance.douyin",StringComparison.OrdinalIgnoreCase)||name.StartsWith("com.bytedance.douyin_",StringComparison.OrdinalIgnoreCase)||
            name.StartsWith("Bytedance.Douyin_",StringComparison.OrdinalIgnoreCase)||name=="抖音";
    }
    static bool DouyinSession(Session s){try{return IsDouyin(s.SourceAppUserModelId);}catch{return false;}}
    static void WatchVideo(bool on){
        if(!on){videoTimer?.Stop();PublishVideo(null,null,0);return;}
        if(videoTimer==null){
            videoTimer=new(DispatcherPriority.Background);
            videoTimer.Tick+=(_,_)=>ReadVideo();
        }
        videoTimer.Interval=TimeSpan.FromSeconds(1);videoTimer.Start();
    }
    static void PublishVideo(MediaCard? value,Session? session,nint hwnd){
        missingSince=0;

        videoSession=value==null?null:session;videoHwnd=value==null?0:hwnd;
        if(Video==value)return;
        Video=value;
        if(!App.ShuttingDown)VideoChanged?.Invoke(value);
    }
    static async void ReadVideo(){
        if(!enabled||samplingVideo||App.ShuttingDown)return;
        samplingVideo=true;long ticket=revision;
        try{
            var sessions=manager?.GetSessions().Where(DouyinSession).ToArray()??[];
            var s=sessions.FirstOrDefault(Playing)??sessions.FirstOrDefault(x=>x.GetPlaybackInfo()?.PlaybackStatus==Playback.Paused);
            if(s!=null){
                var p=await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                var info=s.GetPlaybackInfo();var c=info.Controls;bool play=Playing(s);
                string title=Clip(p.Title),artist=Clip(p.Artist);
                if(title=="")title="正在播放的视频";if(artist=="")artist="视频";
                var cover=Video?.Source==s.SourceAppUserModelId && Video.Title==title && Video.Artist==artist?Video.Cover:null;

                if(enabled&&ticket==revision)PublishVideo(new(s.SourceAppUserModelId,title,artist,play,c.IsPreviousEnabled,
                    c.IsPlayPauseToggleEnabled||(play?c.IsPauseEnabled:c.IsPlayEnabled),c.IsNextEnabled,cover),s,0);
                if(cover==null&&Video is {} frame&&videoSession==s)VideoArt(frame,s,p.Thumbnail,ticket);
            }else{
                var result=await Task.Run(()=>DouyinUI.Probe());
                if(enabled&&ticket==revision){
                    if(result.Card==null && result.Window!=0)MissVideo();
                    else PublishVideo(result.Card,null,result.Window);
                }
            }
        }catch{if(enabled&&ticket==revision)MissVideo();}
        finally{
            samplingVideo=false;
            if(videoTimer!=null)videoTimer.Interval=TimeSpan.FromMilliseconds(Video==null?1000:750);
        }
    }
    static async void VideoArt(MediaCard frame,Session session,Windows.Storage.Streams.IRandomAccessStreamReference? thumb,long ticket){
        var art=await Image(thumb);
        if(art!=null&&enabled&&ticket==revision&&videoSession==session&&ReferenceEquals(Video,frame))
            PublishVideo(frame with {Cover=art},session,0);
    }
    internal static async Task<string> VideoAction(MediaCard card,int dir){
        if(controllingVideo||Video!=card||!enabled)return "视频已变化，请重试";
        controllingVideo=true;
        try{
            var session=videoSession;var hwnd=videoHwnd;
            if(session!=null && dir!=2){
                if(!DouyinSession(session)||session.SourceAppUserModelId!=card.Source)return "播放来源已改变";
                var op=dir switch{-1=>session.TrySkipPreviousAsync(),1=>session.TrySkipNextAsync(),
                    _ when session.GetPlaybackInfo().Controls.IsPlayPauseToggleEnabled=>session.TryTogglePlayPauseAsync(),
                    _ when Playing(session)=>session.TryPauseAsync(),_=>session.TryPlayAsync()};
                return await op.AsTask().WaitAsync(TimeSpan.FromSeconds(2))?"已发送":"播放器未接受指令";
            }
            return await Task.Run(()=>DouyinUI.Invoke(hwnd,card,dir));
        }catch{return "当前视频未开放此操作";}
        finally{controllingVideo=false;ReadVideo();}
    }
}

internal static class DouyinUI {
    static nint PlayerWindow(){
        var apps=Process.GetProcessesByName("douyin");
        try{foreach(var p in apps)try{if(p.MainWindowHandle!=0)return p.MainWindowHandle;}catch{}return 0;}
        finally{foreach(var p in apps)p.Dispose();}
    }
    internal static (MediaCard? Card,nint Window) Probe(){
        var w=PlayerWindow();if(w==0)return (null,0);
        return (Inspect(w).Card,w);
    }
    static (MediaCard? Card,Dictionary<int,AutomationElement> Buttons) Inspect(nint w){
        var buttons=new Dictionary<int,AutomationElement>();
        var root=AutomationElement.FromHandle(w);
        var cache=new CacheRequest();
        foreach(var prop in new[]{AutomationElement.NameProperty,AutomationElement.ClassNameProperty,AutomationElement.AutomationIdProperty,AutomationElement.IsOffscreenProperty})cache.Add(prop);
        using var scope=cache.Activate();
        var nodes=root.FindAll(TreeScope.Descendants,Condition.TrueCondition);
        string title="",author="";bool? playing=null;bool live=false,player=false;
        var duplicates=new HashSet<int>();
        foreach(AutomationElement e in nodes){
            try{
            var n=e.Cached;string cls=n.ClassName??"",id=n.AutomationId??"",name=(n.Name??"").Trim();
            if(!n.IsOffscreen){
                if(cls.Contains("LivePlayer_LivingPlayer"))live=true;
                if(cls.Contains("douyin-player")||cls.Contains("xgplayer")||id.StartsWith("video-player"))player=true;
                if(id is "video-desc" or "video-title" || cls.Split(' ').Contains("video-desc"))title=name;
                if(id is "video-author" or "author-name" || cls.Split(' ').Contains("author-name"))author=name;
            }
            bool icon=cls is "douyin-player-icon-pause" or "douyin-player-icon-play";
            if(n.IsOffscreen&&!icon)continue;
            int k=cls switch{
                "douyin-player-icon-pause"=>0,"douyin-player-icon-play"=>0,
                _=>name switch{"暂停" or "播放" or "继续播放"=>0,"上一个视频" or "上一条视频" or "上一个作品"=>-1,
                  "下一个视频" or "下一条视频" or "下一个作品"=>1,"点赞" or "取消点赞"=>2,_=>9}};
            if(k==9)continue;
            if(k==0)playing=cls=="douyin-player-icon-pause"||name=="暂停";
            if(!buttons.TryAdd(k,e))duplicates.Add(k);
            }catch(System.Runtime.InteropServices.COMException){continue;}
            catch(ElementNotAvailableException){continue;}
        }
        foreach(var k in duplicates)buttons.Remove(k);
        if(!player||playing==null||!buttons.ContainsKey(0))return (null,buttons);
        foreach(var k in buttons.Keys.ToArray())
            try{if(!buttons[k].TryGetCurrentPattern(InvokePattern.Pattern,out _))buttons.Remove(k);}
            catch(System.Runtime.InteropServices.COMException){buttons.Remove(k);}
            catch(ElementNotAvailableException){buttons.Remove(k);}
        if(live)buttons.Remove(2);
        if(title=="")title=live?"抖音直播":"抖音视频";
        if(author=="")author=live?"直播":"视频";
        return (new MediaCard("douyin",title,author,playing.Value,buttons.ContainsKey(-1),buttons.ContainsKey(0),buttons.ContainsKey(1),null),buttons);
    }
    internal static string Invoke(nint expected,MediaCard card,int dir){
        var w=PlayerWindow();if(w==0||expected!=0&&w!=expected)return "抖音窗口已变化";
        var view=Inspect(w);
        if(view.Card==null||view.Card.Title!=card.Title||view.Card.Artist!=card.Artist||dir==0 && view.Card.Playing!=card.Playing)return "当前视频无法核对";
        if(!view.Buttons.TryGetValue(dir,out var e)||!e.TryGetCurrentPattern(InvokePattern.Pattern,out var p))return "当前视频未开放此操作";
        if(dir==2){
            if(e.Current.Name=="取消点赞")return "已点赞";
            if(e.Current.Name!="点赞"||card.Title is "抖音视频" or "抖音直播")return "无法核对视频，未点赞";
        }
        ((InvokePattern)p).Invoke();
        return dir==2?"已发送点赞请求":"已发送";
    }
}
