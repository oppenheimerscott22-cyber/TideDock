using System.Diagnostics;
using System.Windows.Automation;
using AI_Island.Native;
using TideMusic;

namespace AI_Island.Services;

internal static partial class IslandMedia {
    static Entry? HeartSession(MediaCard card){
        if(!enabled)return null;
        var matches=transports.Concat(windows).Where(e=>e.Card.Source==card.Source&&
            e.Card.Title==card.Title&&e.Card.Artist==card.Artist).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    internal static bool HeartCurrent(MediaCard card)=>CurrentTrack(card)||HeartSession(card)!=null;
    internal static PlayerActivity.Found? BoundPlayer(MediaCard card)=>CurrentTrack(card)?localPlayer:HeartSession(card)?.Local;
    internal static bool CurrentTrack(MediaCard card)=>Volatile.Read(ref last) is {} playing &&
        playing.Source==card.Source && playing.Title==card.Title && playing.Artist==card.Artist;
}

// A Windows media session has no universal heart. A player name is a reason to
// probe, not proof that a particular installation can receive the command.
internal static partial class PlayerHeart {
    internal enum Kind { Player, Local, NoTrack, Failed, Unconfirmed, Background }
    internal readonly record struct State(Kind Where,bool Liked,nint Window=0,uint Pid=0);
    internal sealed record Transport(nint Window,uint Pid,bool Selected,string Channel,Func<bool> Send){
        internal State Snapshot=>new(Kind.Player,Selected,Window,Pid);
    }
    static readonly SemaphoreSlim probing=new(1,1);
    // Only the most recently verified state, in memory and keyed by both
    // song and live window. It is never itself permission to toggle.
    static (LocalHearts.Song Song,State Value)? recent;
    static readonly string[] add=["喜欢","我喜欢","添加到我喜欢的音乐","添加到喜欢的歌曲","添加到喜爱的歌曲",
        "添加到我喜欢的歌曲","加入我喜欢","加入我喜欢的音乐","收藏到我喜欢","收藏到我喜欢的音乐",
        "添加到喜欢","添加到我的喜欢","标为喜欢","设为喜欢","喜欢此歌曲","喜欢这首歌曲",
        "喜歡","我喜歡","加入喜愛項目","加入喜歡的歌曲","加入最愛","加到喜歡的歌曲",
        "喜爱","添加到喜爱项目","添加到喜爱","收藏此歌曲","Favorite Song","Add to Favourites",
        "Add to My Favorites","Add to My Favourites","Add to my favorite tracks",
        "Add to my favourite tracks","Favourite","Love Song","Add to my Liked Songs",
        "喜欢这首歌","添加到我喜欢","收藏歌曲","喜欢歌曲","收藏这首歌","Like","Like song","Like this song",
        "Add to Liked Songs","Save to Your Library","Save to Liked Songs","Add to Favorites","Favorite","Love"];
    static readonly string[] remove=["已喜欢","取消喜欢","取消我喜欢","取消收藏歌曲","从我喜欢的音乐中移除","从喜欢的歌曲中移除",
        "取消喜爱","取消標記為喜愛項目","已喜歡","取消喜歡","從喜愛項目移除","從喜歡的歌曲移除","從最愛移除",
        "从喜爱项目中移除","从我喜欢移除","移出我喜欢","移除我喜欢","取消喜欢此歌曲","取消喜欢这首歌曲",
        "从我喜欢的歌曲中移除","从我的喜欢中移除","已添加到我喜欢","已添加到我喜欢的音乐",
        "Liked","Undo Favorite","Undo Favourite","Unfavorite Song","Unfavourite","Unlove Song","Remove from Favourites",
        "Remove from My Favorites","Remove from My Favourites","Remove from my favorite tracks",
        "Remove from my favourite tracks","Remove from my Liked Songs",
        "从喜爱的歌曲中移除","从我喜欢中移除","不再喜欢","取消喜欢这首歌","取消喜欢歌曲","取消收藏这首歌",
        "Unlike","Unlike song","Unlike this song","Remove from Liked Songs","Remove from Your Library",
        "Remove from Favorites","Unfavorite","Unlove"];
    static readonly Condition actions=new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox));
    internal static LocalHearts.Song? Identify(MediaCard card){
        string title=card.Title.Trim(),app=IslandMedia.Label(card.Source);
        if(title=="" || title==app || title==app.Replace(" ","") || title=="媒体播放" || card.Artist=="本机音乐")return null;
        return new(app,title,card.Artist.Trim());
    }
    static string ProcessFor(string id)=>IslandMedia.Label(id) switch{
        "Spotify"=>"Spotify","Apple Music"=>"AppleMusic","汽水音乐"=>"SodaMusic",
        "MusicBee"=>"MusicBee","AIMP"=>"AIMP","foobar2000"=>"foobar2000",
        "咪咕音乐"=>"MiguMusic","TIDAL"=>"TIDAL","Deezer"=>"Deezer",
        _=>PlayerWords.Player(id)
    };
    internal static bool CaptionMatches(string caption,MediaCard card){
        string app=IslandMedia.Label(card.Source),title=card.Title.Trim(),artist=card.Artist.Trim();
        string text=caption.Trim();
        bool Same(string value)=>string.Equals(text,value,StringComparison.OrdinalIgnoreCase);
        bool Exact()=>artist=="" || artist==app ? Same(title) :
            Same(title+" - "+artist) || Same(artist+" - "+title);
        if(Exact())return true;
        foreach(var suffix in new[]{app,app.Replace(" ","")}){
            if(text.EndsWith(" - "+suffix,StringComparison.OrdinalIgnoreCase)){
                text=text[..^(suffix.Length+3)].TrimEnd();
                return Exact();
            }
        }
        return false;
    }
    enum Proof { None, Caption, Transport }
    readonly record struct Client(nint Window,uint Pid,string App,Proof Identity);
    // A generic application title is NOT a track match. It only permits the
    // provider to look for both title and artist inside the transport itself.
    static Proof WindowIdentity(nint h,uint pid,MediaCard card){
        if(h==0 || !Win32.IsWindowVisible(h) || Win32.GetWindowThreadProcessId(h,out uint owner)==0 ||
            owner!=pid || (Win32.GetWindowLongPtrW(h,-20)&128)!=0 || LyricStrip.Match(h,pid))return Proof.None;
        var buffer=new char[512];
        int length=Win32.GetWindowTextW(h,buffer,buffer.Length);
        if(length<=0 || length>=buffer.Length-1)return Proof.None;
        string caption=new string(buffer,0,length).Trim();
        if(CaptionMatches(caption,card))return Proof.Caption;
        string label=IslandMedia.Label(card.Source);
        if(label=="网易云音乐" || string.IsNullOrWhiteSpace(card.Artist) || card.Artist==label)return Proof.None;
        return caption.Equals(label,StringComparison.OrdinalIgnoreCase) ||
            caption.Equals(label.Replace(" ",""),StringComparison.OrdinalIgnoreCase)?Proof.Transport:Proof.None;
    }
    static Client? FindClient(MediaCard card,PlayerActivity.Found? bound){
        string app=ProcessFor(card.Source);
        if(app=="")return null;
        Client? client=null;
        if(bound is {} direct){
            if(!direct.App.Equals(app,StringComparison.OrdinalIgnoreCase))return null;
            client=new(direct.Main,direct.Pid,app,WindowIdentity(direct.Main,direct.Pid,card));
        }else{
            var ids=new HashSet<uint>();
            foreach(var p in Process.GetProcessesByName(app))using(p)ids.Add((uint)p.Id);
            if(ids.Count==0)return null;
            Win32.EnumWindows((hwnd,_)=>{
                Win32.GetWindowThreadProcessId(hwnd,out uint pid);
                if(!ids.Contains(pid))return true;
                var identity=WindowIdentity(hwnd,pid,card);
                if(identity==Proof.None)return true;
                if(client!=null){client=null;return false;}
                client=new(hwnd,pid,app,identity);return true;
            },0);
        }
        if(client is not {} c || c.Identity==Proof.None || !HeartWindow.Known(c.Window,c.Pid,app))return null;
        return c;
    }
    static Transport? Locate(Client c,MediaCard card,CancellationToken token,PlayerBackground? background,bool minimizedRead=false){
        var (h,id,app,identity)=c;
        bool Valid()=>!token.IsCancellationRequested && (background==null || background.Protected) &&
            Win32.IsIconic(h)==(minimizedRead || background?.InPlace==true) && WindowIdentity(h,id,card)==identity;
        if(!Valid())return null;
        bool CanSend()=>!minimizedRead && Valid() && IslandMedia.HeartCurrent(card) && !App.ShuttingDown && !token.IsCancellationRequested;
        if(app=="cloudmusic"){
            if(Win32.IsIconic(h))return null;
            if(NetEaseBar.Read(h,id) is {} bar)
                return new(h,id,bar.Liked,"NetEase3",()=>NetEaseBar.Read(h,id)==bar &&
                    CanSend() && NetEaseBar.Activate(h,id,bar));
            if(background!=null)return null;
        }
        return ReadControls(h,id,app,CanSend,card,identity==Proof.Transport,minimizedRead || background?.InPlace==true,
            background!=null,token);
    }
    static State Local(LocalHearts library,LocalHearts.Song song,bool? set){
        try{
            if(set is {} liked)library.Save(song,liked);
            return new(Kind.Local,library.Read().Contains(song));
        }catch{return new(Kind.Failed,false);}
    }

    // Always resolve again on click. Once a player mutation is attempted there
    // is no retry or shadow local write, even on timeout or a mid-click skip.
    internal static async Task<State> Route(State? request,Func<Transport?> find,
        Func<Transport?,bool> current,Func<bool?,State> local,CancellationToken token){
        State uncertain=new(Kind.Unconfirmed,false);
        if(request is {Where:not (Kind.Local or Kind.Player or Kind.Background)})return uncertain;
        if(request.HasValue && (!current(null) || token.IsCancellationRequested))return uncertain;
        // A filled *local* heart grants permission to remove that local copy
        // only, even if a previously minimized player has become available.
        if(request is {Where:Kind.Local,Liked:true})return local(false);
        var target=find();
        token.ThrowIfCancellationRequested();
        if(request is not {} before)return target?.Snapshot??local(null);
        if(!current(target) || token.IsCancellationRequested)return uncertain;
        if(target==null)return before.Where is Kind.Local or Kind.Background?local(true):uncertain;
        if(before.Where!=Kind.Local && (before.Window!=target.Window || before.Pid!=target.Pid))return uncertain;
        bool desired=!before.Liked;
        if(target.Selected==desired)return target.Snapshot;
        if(token.IsCancellationRequested || !target.Send())return uncertain;
        int confirmations=0;
        foreach(int delay in new[]{125,180,250,350,460}){
            await Task.Delay(delay,token).ConfigureAwait(false);
            if(!current(target))break;
            var after=find();
            if(after!=null && (after.Window!=target.Window || after.Pid!=target.Pid || after.Channel!=target.Channel))break;
            if(after?.Selected!=desired){confirmations=0;continue;}
            if(++confirmations==2 && current(after))return after.Snapshot;
        }
        return uncertain;
    }

    internal static Task<State> Resolve(MediaCard card,State? set=null)=>ResolveWithLibrary(card,set,LocalHearts.Library);
    static async Task<State> ResolveWithLibrary(MediaCard card,State? set,LocalHearts library){
        if(Identify(card) is not {} key)return new(Kind.NoTrack,false);
        // Player actions cannot grant permission to edit the local collection.
        State Store(bool? value)=>new(Kind.Local,false);
        var bound=IslandMedia.BoundPlayer(card);
        using var budget=new CancellationTokenSource(set.HasValue?4000:1550);
        var token=budget.Token;
        bool Current(Transport? _)=>!App.ShuttingDown && IslandMedia.HeartCurrent(card);
        State Unknown()=>new(Kind.Unconfirmed,false);
        async Task<State> Dispatch(){
            if(set is {Where:Kind.Local,Liked:true})
                return await Route(set,()=>null,Current,Store,token).ConfigureAwait(false);
            if(FindClient(card,bound) is not {} client){
                if(set is {Where:Kind.Player or Kind.Background})return Unknown();
                return await Route(set,()=>null,Current,Store,token).ConfigureAwait(false);
            }
            var (h,id,app,proof)=client;
            if(set is {Where:Kind.Player or Kind.Background} asked && (asked.Window!=h || asked.Pid!=id))
                return Unknown();
            bool Same()=>!token.IsCancellationRequested && Current(null) && WindowIdentity(h,id,card)==proof;
            bool minimized=Win32.IsIconic(h),inPlace=false;
            if(minimized){
                if(!PlayerBackground.Possible(h,id,app,app!="cloudmusic")){
                    if(!Win32.IsIconic(h) || WindowIdentity(h,id,card)!=proof)return Unknown();
                    return await Route(set,()=>null,t=>Same(),Store,token).ConfigureAwait(false);
                }
                // No show, move, style mutation or command on hover. Some UIA
                // providers keep a complete named toolbar alive while iconic.
                var direct=app=="cloudmusic"?null:Locate(client,card,token,null,true);
                if(!Same() || !Win32.IsIconic(h))return Unknown();
                // A custom layered window may be queried in place, never
                // repainted or re-layered. No safe direct control -> local.
                if(direct==null && !HeartWindow.Available(h))
                    return await Route(set,()=>null,_=>Same() && Win32.IsIconic(h),Store,token).ConfigureAwait(false);
                if(set==null){
                    if(direct!=null)return direct.Snapshot;
                    if(recent is {} known && known.Song==key && known.Value.Window==h && known.Value.Pid==id)
                        return known.Value;
                    return new(Kind.Background,false,h,id);
                }
                inPlace=direct!=null;
            }
            if(set.HasValue && !Same())return Unknown();
            using var guard=minimized?PlayerBackground.Open(h,id,app,inPlace):null;
            if(minimized && guard==null){
                // This window refused protection (e.g. it manages its own
                // compositor). Never unminimize it unprotected. Nothing was
                // sent, so a first add may safely fall back to our library.
                if(!Same() || !HeartWindow.Available(h,inPlace))return Unknown();
                return await Route(set,()=>null,_=>Same() && Win32.IsIconic(h),Store,token).ConfigureAwait(false);
            }
            using var release=guard==null?default:token.Register(guard.Dispose);
            bool Still(Transport? t)=>Same() && (guard?.Protected??!Win32.IsIconic(h));
            Transport? Find()=>Locate(client,card,token,guard);
            if(guard!=null && !inPlace){
                // Probe only. A provider may need a new layout. Never retry a
                // command, even if the first confirmation is slow or missing.
                foreach(int wait in new[]{95,130,200,250}){
                    await Task.Delay(wait,token).ConfigureAwait(false);
                    if(!Still(null))return Unknown();
                    if(Find()!=null)break;
                }
            }
            return await Route(set,Find,Still,Store,token).ConfigureAwait(false);
        }
        async Task<State> Work(){
            if(ProcessFor(card.Source)=="")
                return await Route(set,()=>null,Current,Store,token).ConfigureAwait(false);
            await probing.WaitAsync(token).ConfigureAwait(false);
            try{
                var result=await Dispatch().ConfigureAwait(false);
                recent=result.Where==Kind.Player?(key,result):null;
                return result;
            }catch{
                recent=null;
                throw;
            }finally{probing.Release();}
        }
        try{return await Task.Run(Work,token).WaitAsync(token).ConfigureAwait(false);}
        catch{return new(Kind.Unconfirmed,false);}
    }
}
