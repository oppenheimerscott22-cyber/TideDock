using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using AI_Island.Views;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Manager=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session=Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AI_Island.Services;

// Observe SMTC metadata, never an audio stream. Commands stay bound to the
// exact session represented by the card, even if Windows changes its default.
internal static partial class IslandMedia {
    internal static Action<MediaCard?>? ChangedSong;
    static Manager? manager;
    static Session? target;
    internal static MediaCard? LyricTrack=>enabled?last:null;
    internal static int LyricTime(){
        try{
            if(target==null || last==null)return -1;
            var time=target.GetTimelineProperties();
            double position=(time.Position-time.StartTime).TotalMilliseconds;
            double length=(time.EndTime-time.StartTime).TotalMilliseconds;
            if(length<=0 && position<=0)return -1;
            double age=(DateTimeOffset.UtcNow-time.LastUpdatedTime).TotalMilliseconds;
            if(last.Playing && age>0 && age<(length>0?length:30000))
                position+=age*(target.GetPlaybackInfo().PlaybackRate??1);
            return (int)Math.Clamp(position,0,length>0?Math.Min(length,int.MaxValue):int.MaxValue);
        }catch{return -1;}
    }
    static MediaCard? last;
    static readonly List<Session> listening=[];
    static bool enabled,manual,busy,refreshing,again;
    static long revision;
    static int queued;
    internal static string Label(string id){
        string key=id.ToLowerInvariant();
        return key switch{
            _ when key.Contains("cloudmusic")||key.Contains("neteasemusic")=>"网易云音乐",
            _ when key.Contains("qqmusic")=>"QQ 音乐",
            _ when key.Contains("spotify")=>"Spotify",
            _ when key.Contains("applemusic")=>"Apple Music",
            _ when key.Contains("kugou")=>"酷狗音乐",
            _ when key.Contains("kuwo")||key.Contains("kwmusic")=>"酷我音乐",
            _ when key.Contains("sodamusic")=>"汽水音乐",
            _ when key.Contains("migumusic")=>"咪咕音乐",
            _ when key.Contains("tidal")=>"TIDAL",
            _ when key.Contains("deezer")=>"Deezer",
            _ when key.Contains("foobar2000")=>"foobar2000",
            _ when key.Contains("musicbee")=>"MusicBee",
            _ when key.Contains("aimp")=>"AIMP",
            _ when key.Contains("zunemusic")=>"媒体播放器",
            _ when key.Contains("potplayer")=>"PotPlayer",
            _ when key.Contains("bilibili")||key=="哔哩哔哩"=>"哔哩哔哩",
            _ when key.Contains("msedge")||key.Contains("microsoftedge")=>"Microsoft Edge",
            _ when key.Contains("chrome")=>"Chrome",
            _ when key.Contains("firefox")=>"Firefox",
            _ when key.Contains("microsoft.media.player")||key=="music.ui"=>"媒体播放器",
            _ when key.Contains("video.ui")||key.Contains("zunevideo")=>"电影和电视",
            _ when key.Contains("qqlive")||key=="videomanagerentry"=>"腾讯视频",
            _ when key.Contains("iqiyi")||key.Contains("qyclient")=>"爱奇艺",
            _ when key.Contains("youku")=>"优酷",
            _ when key.Contains("vlc")=>"VLC",
            _=>"媒体播放"
        };
    }
    internal static void Configure(bool on){
        if(on==enabled)return;
        enabled=on;++revision;
        WatchPlayers(on);WatchVideo(on);
        if(on){ScanWindows();Queue();return;}
        ResetCatalog();
        manual=false;again=false;last=null;target=null;
        Unwatch();
        if(manager!=null){
            try{manager.SessionsChanged-=Changed;manager.CurrentSessionChanged-=Selected;}catch{}
            manager=null;
        }
        if(!App.ShuttingDown){ChangedSong?.Invoke(null);MsgPopupWindow.Forget("media");}
    }
    static void Unwatch(){
        foreach(var s in listening){
            try{s.PlaybackInfoChanged-=PlaybackChanged;s.MediaPropertiesChanged-=MetadataChanged;}catch{}
        }
        listening.Clear();
    }
    static void Changed(Manager s,SessionsChangedEventArgs e)=>Queue();
    static void Selected(Manager s,CurrentSessionChangedEventArgs e)=>Queue();
    static void PlaybackChanged(Session s,PlaybackInfoChangedEventArgs e)=>Queue();
    static void MetadataChanged(Session s,MediaPropertiesChangedEventArgs e)=>Queue();
    internal static void LyricRosterChanged(){if(enabled && manager!=null)Queue();}
    static void Queue(){
        var ui=Application.Current?.Dispatcher;
        if(ui==null||ui.HasShutdownStarted||Interlocked.Exchange(ref queued,1)!=0)return;
        ui.InvokeAsync(()=>{
            Interlocked.Exchange(ref queued,0);
            if(enabled)Refresh();
        });
    }
    internal static void Reveal(){
        if(!enabled){
            MsgPopupWindow.Post(new("preview","媒体控制","请先在顶部智能岛设置中开启音乐与视频联动。","\uE8D6"),true);
            return;
        }
        if(last!=null){LyricConductor.OpenControls(true);return;}
        manual=true;Queue();
    }
    static void Empty(string text)=>MsgPopupWindow.Post(new("media","媒体控制",text,"\uE8D6",Key:"media",Duration:3600),true);
    static string Clip(string s)=>string.IsNullOrWhiteSpace(s)?"":s.Trim()[..Math.Min(120,s.Trim().Length)];
    static async Task<BitmapSource?> Image(IRandomAccessStreamReference? thumb){
        if(thumb==null)return null;
        try{
            using var stream=await thumb.OpenReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            if(stream.Size is 0 or > 4194304)return null;
            uint n=(uint)stream.Size;
            using var reader=new DataReader(stream);
            if(await reader.LoadAsync(n).AsTask().WaitAsync(TimeSpan.FromSeconds(2))!=n)return null;
            byte[] bytes=new byte[n];reader.ReadBytes(bytes);
            return await Task.Run(()=>{
                using var ms=new MemoryStream(bytes,false);
                var art=new BitmapImage();
                art.BeginInit();art.CacheOption=BitmapCacheOption.OnLoad;art.DecodePixelWidth=128;
                art.StreamSource=ms;art.EndInit();art.Freeze();return art;
            });
        }catch{return null;}
    }
    static bool Playing(Session s){
        try{return s.GetPlaybackInfo()?.PlaybackStatus==Playback.Playing;}catch{return false;}
    }
    static bool MusicPlaying(Session s)=>Playing(s) && PlayerWords.Player(s.SourceAppUserModelId??"")!="";
    internal static bool PreferLocal(bool held,bool localPlaying,string? active,bool activePlaying)=>
        localPlaying && (!activePlaying || (held && PlayerWords.Player(active??"")==""));
    static bool Available(Session s){
        try{
            if(s.GetPlaybackInfo() is not {} info || info.PlaybackStatus==Playback.Closed)return false;
            // Bilibili keeps a paused transport alive in the tray after its local player closes.
            return info.PlaybackStatus==Playback.Playing || Key(s.SourceAppUserModelId)!="哔哩哔哩" ||
                windows.Any(w=>Key(w.Card.Source)=="哔哩哔哩");
        }catch{return false;}
    }
    static async void Refresh(){
        if(refreshing){again=true;return;}
        refreshing=true;
        long ticket=revision;
        bool requested=false;
        try{
            await Task.Delay(18);
            if(!enabled || ticket!=revision)return;
            again=false;requested=manual;manual=false;
            if(manager==null){
                var m=await Manager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
                if(!enabled||ticket!=revision)return;
                manager=m;manager.CurrentSessionChanged+=Selected;manager.SessionsChanged+=Changed;
            }
            var sessions=manager.GetSessions().ToArray();
            foreach(var old in listening.ToArray()){
                if(sessions.Contains(old))continue;
                try{old.PlaybackInfoChanged-=PlaybackChanged;old.MediaPropertiesChanged-=MetadataChanged;}catch{}
                listening.Remove(old);
            }
            foreach(var session in sessions){
                if(listening.Contains(session))continue;
                listening.Add(session);
                try{session.MediaPropertiesChanged+=MetadataChanged;session.PlaybackInfoChanged+=PlaybackChanged;}catch{}
            }
            var current=manager.GetCurrentSession();
            if(sessions.Any(DouyinSession)||videoSession!=null)ReadVideo();
            sessions=sessions.Where(s=>!DouyinSession(s)&&Available(s)).ToArray();
            if(current!=null && (DouyinSession(current)||!Available(current)))current=null;
            var active=current!=null && Playing(current)?current:sessions.FirstOrDefault(Playing)??current??sessions.FirstOrDefault(Available);
            // Windows makes the last video the current session. Keep real
            // music on the lyric transport; the video keeps its own controls.
            if(LyricConductor.HasStrips && (active==null || !MusicPlaying(active)))
                active=sessions.FirstOrDefault(MusicPlaying)??active;
            bool keepLocal=PreferLocal(LyricConductor.HasStrips,localPlayer is {Playing:true},
                active?.SourceAppUserModelId,active!=null && Playing(active));
            // Never remove the incoming primary from the rail before its metadata arrives.
            if(active==null || keepLocal)UpdateCatalog(sessions,null);
            if(active==null){
                target=null;
                if(localPlayer==null && last!=null){last=null;ChangedSong?.Invoke(null);MsgPopupWindow.Forget("media");}
                SampleOutput(requested);
                return;
            }
            if(keepLocal){if(requested && last!=null)LyricConductor.OpenControls(true);return;}
            var props=await active.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            if(ticket!=revision || !enabled)return;
            var info=active.GetPlaybackInfo();
            var controls=info.Controls;
            string id=active.SourceAppUserModelId??"";
            bool playing=info.PlaybackStatus==Playback.Playing;
            string title=Clip(props.Title),artist=Clip(props.Artist);
            if(title=="")title="媒体播放";
            if(artist=="")artist=Clip(props.AlbumTitle);
            if(artist=="")artist=Label(id);
            bool same=last!=null && last.Source==id && last.Title==title && last.Artist==artist;
            bool announce=requested || (playing && (!same || last?.Playing!=true)) || (!playing && last?.Playing==true && last.Source==id);
            var art=same?last?.Cover:null;

            if(ticket!=revision || !enabled)return;
            if(again){manual|=requested;return;}
            var song=new MediaCard(id,title,artist,playing,controls.IsPreviousEnabled,
                controls.IsPlayPauseToggleEnabled || (playing?controls.IsPauseEnabled:controls.IsPlayEnabled),
                controls.IsNextEnabled,art);
            bool changed=song!=last;
            localPlayer=null;last=song;target=active;
            if(changed)ChangedSong?.Invoke(song);
            UpdateCatalog(sessions,active);
            if(requested)LyricConductor.OpenControls(true);
            if(art==null && (announce||playing))LoadCover(song,active,props.Thumbnail,ticket);
        }catch(Exception ex){
            if(ticket==revision && requested)Empty("当前播放器未提供媒体信息。");
            App.Log("media status "+ex.GetType().Name);
        }finally{
            refreshing=false;if(enabled && (again||manual))Queue();
        }
    }
    static async void LoadCover(MediaCard song,Session session,IRandomAccessStreamReference? thumb,long ticket){
        var art=await Image(thumb);
        if(art==null||!enabled||ticket!=revision||target!=session||!ReferenceEquals(last,song))return;
        last=song with {Cover=art};ChangedSong?.Invoke(last);
    }
    internal static async Task<bool> Control(MediaCard card,int direction){
        if(!enabled || busy)return false;
        if(!CurrentTrack(card))return await ControlExtra(card,direction);
        if(localPlayer is {} app){
            busy=true;
            try{
                var sessions=manager?.GetSessions();
                // Other sessions rule out global media keys, not a command
                // addressed to the selected player's verified window.
                bool exclusive=sessions is {Count:0} && Video==null && !MsgPopupWindow.Locked;
                bool sent=await Task.Run(()=>PlayerActivity.Control(app,direction,exclusive));
                if(sent && direction==0)ReflectToggle(app,card);
                return sent;
            }catch{return false;}
            finally{busy=false;SampleOutput(false);}
        }
        if(target is not {} session)return false;
        busy=true;
        try{
            var info=session.GetPlaybackInfo();
            var op=direction switch {
                -1=>session.TrySkipPreviousAsync(),1=>session.TrySkipNextAsync(),
                _ when info.Controls.IsPlayPauseToggleEnabled=>session.TryTogglePlayPauseAsync(),
                _ when info.PlaybackStatus==Playback.Playing=>session.TryPauseAsync(),
                _=>session.TryPlayAsync()
            };
            return await op.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }catch{return false;}
        finally{busy=false;Queue();}
    }
}
