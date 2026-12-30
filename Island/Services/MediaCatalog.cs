using AI_Island.Views;
using System.Diagnostics;
using System.Windows.Threading;
using Session=Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AI_Island.Services;
internal static partial class IslandMedia {
    internal static Action? CatalogChanged;
    sealed record Entry(MediaCard Card,Session? Session,PlayerActivity.Found? Local);
    static Entry[] transports=[],windows=[];
    static int rosterVersion;
    static readonly Dictionary<uint,long> missingMusic=new();
    static bool scanning;
    static long nextScan;
    internal static string Key(string id){
        if(IsDouyin(id))return "抖音";
        string label=Label(id);
        return label=="媒体播放"?id.Replace(".exe","",StringComparison.OrdinalIgnoreCase):label;
    }
    internal static string PlayerName(string id){
        var name=Key(id);
        return name.Length>32?name[..32]:name;
    }
    internal static MediaCard[] Others(MediaCard? main,MediaCard? video){
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(main!=null)keys.Add(Key(main.Source));
        if(video!=null)keys.Add(Key(video.Source));
        return transports.Concat(windows).Where(e=>keys.Add(Key(e.Card.Source))).Select(e=>e.Card).ToArray();
    }
    static void ResetCatalog(){
        rosterVersion++;nextScan=0;missingMusic.Clear();windows=[];transports=[];CatalogChanged?.Invoke();
    }
    static void Replace(ref Entry[] entries,Entry[] updated){
        bool changed=!entries.Select(x=>x.Card).SequenceEqual(updated.Select(x=>x.Card));
        entries=updated;if(changed)CatalogChanged?.Invoke();
    }
    static async Task<Entry?> ReadEntry(Session s){
        try{
            var id=s.SourceAppUserModelId;
            var p=await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            var info=s.GetPlaybackInfo();if(info==null||info.PlaybackStatus==Playback.Closed)return null;
            var controls=info.Controls;bool play=info.PlaybackStatus==Playback.Playing;
            string title=Clip(p.Title),artist=Clip(p.Artist);
            if(title=="")title=PlayerName(id);
            return new(new(id,title,artist==""?PlayerName(id):artist,play,controls.IsPreviousEnabled,
                controls.IsPlayPauseToggleEnabled||(play?controls.IsPauseEnabled:controls.IsPlayEnabled),
                controls.IsNextEnabled,null),s,null);
        }catch{return null;}
    }
    static async void UpdateCatalog(Session[] sessions,Session? primary){
        int version=++rosterVersion;
        try{
            var all=sessions.Where(s=>s!=primary&&Available(s)).OrderByDescending(Playing)
                .DistinctBy(s=>Key(s.SourceAppUserModelId),StringComparer.OrdinalIgnoreCase).ToArray();
            var results=await Task.WhenAll(all.Select(ReadEntry));
            if(version==rosterVersion&&enabled)Replace(ref transports,results.OfType<Entry>().ToArray());
        }catch{}
    }
    static readonly HashSet<string> dedicated=new(TideMusic.HeartWindow.Players.Concat(new[]{
        "PotPlayerMini64","PotPlayerMini","vlc","mpv","mpc-hc64","mpc-hc","mpc-be64","mpc-be","wmplayer",
        "Microsoft.Media.Player","Video.UI","bilibili","哔哩哔哩","VideoManagerEntry","douyin","iQIYI","QyClient","QQLive","Youku","QQ影音","Music.UI"
    }),StringComparer.OrdinalIgnoreCase);
    static Entry[] Scan(List<nint> strips){
        // Enumerate top-level app windows once, never inspect browser tabs or other window titles.
        var found=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        var names=new Dictionary<uint,string?>();
        AI_Island.Native.Win32.EnumWindows((w,_)=>{
            try{
                if(!AI_Island.Native.Win32.IsWindowVisible(w))return true;
                AI_Island.Native.Win32.GetWindowThreadProcessId(w,out uint pid);
                if(!names.TryGetValue(pid,out var app)){
                    using var proc=Process.GetProcessById((int)pid);
                    names[pid]=app=dedicated.TryGetValue(proc.ProcessName,out var canonical)?canonical:null;
                }
                if(app==null)return true;
                // A player can recreate desktop lyrics as a tool window after
                // its main window has already been enumerated.
                if(PlayerWords.Player(app)!="" && LyricStrip.Match(w,pid)){strips.Add(w);return true;}
                if(found.ContainsKey(app)||(AI_Island.Native.Win32.GetWindowLongPtrW(w,-20)&128)!=0)return true;
                var title=new char[256];
                int n=AI_Island.Native.Win32.GetWindowTextW(w,title,title.Length);
                if(n<=0)return true;
                var name=PlayerName(app);var caption=new string(title,0,n).Trim();
                var parts=PlayerActivity.CaptionSong(name,caption);
                var local=new PlayerActivity.Found(app,pid,w,parts?.Title??caption,parts?.Artist??name,false);
                found[app]=new(new(app,local.Title,local.Artist,false,true,true,true,null),null,local);
            }catch{}
            return true;
        },0);
        return found.Values.OrderBy(e=>e.Card.Source).ToArray();
    }
    static async void ScanWindows(){
        if(!enabled||scanning||App.ShuttingDown||Environment.TickCount64<nextScan)return;
        scanning=true;var token=revision;nextScan=Environment.TickCount64+(MsgPopupWindow.Showing?100:750);
        try{
            var strips=new List<nint>();
            var rows=await Task.Run(()=>Scan(strips));
            if(enabled&&token==revision){
                foreach(var h in strips)LyricConductor.TryParkNow(h);
                // A player may briefly hide its main window or clear its title.
                // Do not treat that as a close followed by a fresh launch.
                long now=Environment.TickCount64;
                foreach(var old in windows){
                    if(old.Local is not {} app || PlayerWords.Player(app.App)=="")continue;
                    if(rows.Any(r=>r.Card.Source==old.Card.Source)){
                        missingMusic.Remove(app.Pid);continue;
                    }
                    if(!missingMusic.TryGetValue(app.Pid,out var since))missingMusic[app.Pid]=since=now;
                    if(now-since<1350 && AI_Island.Native.Win32.GetWindowThreadProcessId(app.Main,out uint pid)!=0 && pid==app.Pid)
                        rows=[..rows,old];
                    else missingMusic.Remove(app.Pid);
                }
                bool opened=rows.Any(r=>!windows.Any(old=>old.Local?.Pid==r.Local?.Pid && old.Card.Source==r.Card.Source));
                bool biliChanged=windows.Any(w=>Key(w.Card.Source)=="哔哩哔哩")!=rows.Any(w=>Key(w.Card.Source)=="哔哩哔哩");
                Replace(ref windows,rows);
                if(biliChanged)Queue();
                if(opened)LyricConductor.PlayerOpened();
            }
        }catch{}finally{scanning=false;}
    }
    internal static void OpenExtra(MediaCard card){
        MsgPopupWindow.Post(new("media",PlayerName(card.Source),card.Title,"\uE8D6",Key:"other-media",Duration:3600,Song:card),true);
    }
    internal static MediaCard? ForStrip(string player,uint pid){
        if(!enabled || string.IsNullOrEmpty(player))return null;
        if(last is {} main && PlayerWords.Player(main.Source)==player &&
           (localPlayer==null || localPlayer?.Pid==pid))return main;
        return transports.FirstOrDefault(e=>PlayerWords.Player(e.Card.Source)==player)?.Card
            ?? windows.FirstOrDefault(e=>e.Local?.Pid==pid && PlayerWords.Player(e.Card.Source)==player)?.Card;
    }
    static async Task<bool> ControlExtra(MediaCard card,int direction){
        var entry=transports.Concat(windows).FirstOrDefault(e=>e.Card==card);
        if(entry==null||busy||!enabled)return false;
        busy=true;
        try{
            if(entry.Local is {} local)return await Task.Run(()=>PlayerActivity.Control(local,direction,false));
            if(entry.Session is not {} session||!Available(session))return false;
            var info=session.GetPlaybackInfo();
            var op=direction switch{
                -1=>session.TrySkipPreviousAsync(),1=>session.TrySkipNextAsync(),
                _ when info.Controls.IsPlayPauseToggleEnabled=>session.TryTogglePlayPauseAsync(),
                _ when info.PlaybackStatus==Playback.Playing=>session.TryPauseAsync(),_=>session.TryPlayAsync()
            };
            return await op.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }catch{return false;}finally{busy=false;Queue();}
    }
    internal static void NoticeScan(){
        if(!MsgPopupWindow.Showing)return;
        ScanWindows();
    }
}
