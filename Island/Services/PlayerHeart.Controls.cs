using System.Diagnostics;
using System.Text.RegularExpressions;
using Rect=System.Windows.Rect;
using System.Windows.Automation;

namespace AI_Island.Services;

// Use only the accessible transport of the selected desktop app. In particular
// never use cursor injection, global hotkeys or guessed per-version coordinates.
internal static partial class PlayerHeart {
    static string ActionName(string? value){
        if(string.IsNullOrWhiteSpace(value) || value.Length>128)return "";
        string name=Regex.Replace(value.Trim(),@"\s*[(（](?:Ctrl|Alt|Shift|Space|空格|⌘)[^()（）]*[)）]$","",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Trim();
        return name.IndexOfAny(['“','”','「','」','『','』','"'])<0?name:
            Regex.Replace(name,"[“”「」『』\"]","");
    }
    internal static bool? ActionState(string? value){
        string name=ActionName(value);
        if(remove.Contains(name,StringComparer.OrdinalIgnoreCase))return true;
        return add.Contains(name,StringComparer.OrdinalIgnoreCase)?false:null;
    }
    static int Command(string? text)=>ActionName(text).ToLowerInvariant() switch{
        "上一首" or "上一曲" or "上一首歌曲" or "previous" or "previous track" or "skip backward" or "skip to previous"=>1,
        "播放" or "暂停" or "暫停" or "播放/暂停" or "播放/暫停" or "播放或暂停" or "play" or "pause" or "play/pause"=>2,
        "下一首" or "下一曲" or "下一首歌曲" or "next" or "next track" or "skip forward" or "skip to next"=>4,
        _=>0
    };
    static bool SameProcess(uint owner,int provider){
        if(provider==owner)return true;
        if(provider<=0)return false;
        // A Chromium accessibility provider may live in a separate renderer.
        try{
            using var main=Process.GetProcessById(checked((int)owner));
            using var child=Process.GetProcessById(provider);
            return main.MainModule?.FileName is {} file &&
                file.Equals(child.MainModule?.FileName,StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }
    static bool IsRow(ControlType t)=>t==ControlType.ListItem || t==ControlType.DataItem || t==ControlType.MenuItem ||
        t==ControlType.TreeItem || t==ControlType.Menu;
    static bool TransportName(string? s)=>s?.Trim().ToLowerInvariant() is
        "播放栏" or "底部播放栏" or "播放工具栏" or "播放控制" or "播放器" or "播放控制栏" or "正在播放" or
        "now playing" or "now playing bar" or "player controls" or "playback controls" or
        "playbackcontrols" or "nowplayingbar" or "now-playing-bar" or "player-controls" or "transportcontrols";
    // Without geometry (many minimized windows), accept only a single named
    // transport / real toolbar with two different transport commands. A like
    // button in a list item, album card, menu or another toolbar is not valid.
    static AutomationElement? Scope(AutomationElement e,AutomationElement root,out bool row){
        row=false;
        AutomationElement? scope=null;
        for(int i=0;i<10;i++){
            var parent=TreeWalker.ControlViewWalker.GetParent(e);
            if(parent==null || Automation.Compare(parent,root))break;
            var info=parent.Current;
            var type=info.ControlType;
            if(IsRow(type)){row=true;return null;}
            if(scope==null && (type==ControlType.ToolBar || TransportName(info.AutomationId) || TransportName(info.Name)))scope=parent;
            e=parent;
        }
        return scope;
    }
    static bool TrackInBar(AutomationElement parent,uint id,MediaCard card,Func<Rect,bool> region,bool permitOffscreen){
        string title=card.Title.Trim(),artist=card.Artist.Trim();
        if(title.Length==0 || artist.Length==0 || title.Equals(artist,StringComparison.OrdinalIgnoreCase))return false;
        var names=new[]{title,artist,title+" - "+artist,artist+" - "+title};
        var match=new OrCondition(names.Select(n=>(Condition)new PropertyCondition(AutomationElement.NameProperty,n,
            PropertyConditionFlags.IgnoreCase)).ToArray());
        bool song=false,author=false;
        foreach(AutomationElement text in parent.FindAll(TreeScope.Descendants,match)){
            var v=text.Current;
            if((v.ControlType!=ControlType.Text && v.ControlType!=ControlType.Hyperlink) ||
               (!permitOffscreen && v.IsOffscreen) || !region(v.BoundingRectangle) || !SameProcess(id,v.ProcessId))continue;
            Scope(text,parent,out bool row);
            if(row)continue;
            string label=v.Name.Trim();
            song|=label.Equals(title,StringComparison.OrdinalIgnoreCase);
            author|=label.Equals(artist,StringComparison.OrdinalIgnoreCase);
            if((song && author) || CaptionMatches(label,card))return true;
        }
        return false;
    }
    static bool SpecificToggle(string? id)=>id?.Trim().ToLowerInvariant() is
        "nowplayingfavoritebutton" or "playerlikebutton" or "nowplayinglikebutton" or "liketrackbutton" or "favoritecurrenttrack";
    static bool ConflictingLabel(string? value)=>!string.IsNullOrEmpty(value) &&
        Regex.IsMatch(value,@"歌单|歌單|专辑|專輯|歌手|播放列表|playlist|album|artist",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static bool? Paired(string name,string help,out bool conflict){
        var a=ActionState(name);var b=ActionState(help);
        conflict=a.HasValue && b.HasValue && a!=b;
        return a??b;
    }
    // Kept as a small, read-only adapter boundary for provider tests.
    static Transport? Accessible(nint h,uint id,string app,Func<bool> canSend)=>
        ReadControls(h,id,app,canSend,null,false,false,false,default);
    static Transport? ReadControls(nint h,uint id,string app,Func<bool> canSend,MediaCard? card,
        bool requireTrack,bool minimized,bool parked,CancellationToken token){
        token.ThrowIfCancellationRequested();
        AutomationElement root=AutomationElement.FromHandle(h);
        if(!root.Current.IsEnabled || !SameProcess(id,root.Current.ProcessId))return null;
        var bounds=root.Current.BoundingRectangle;
        if(!minimized && (bounds.IsEmpty || bounds.Height<300 || bounds.Width<420))return null;
        bool permitOffscreen=minimized || parked;
        bool InBand(Rect r){
            if(minimized)return true;
            if(r.IsEmpty || r.Width<8 || r.Height<8 || !bounds.Contains(r))return false;
            double band=Math.Min(bounds.Height*.21,220);
            return app=="AppleMusic"?r.Bottom<=bounds.Top+band:r.Top>=bounds.Bottom-band;
        }
        var cache=new CacheRequest();
        foreach(var property in new[]{AutomationElement.NameProperty,AutomationElement.HelpTextProperty,
            AutomationElement.AutomationIdProperty,AutomationElement.ProcessIdProperty,AutomationElement.IsOffscreenProperty,
            AutomationElement.IsEnabledProperty,AutomationElement.BoundingRectangleProperty})cache.Add(property);
        AutomationElementCollection choices;
        using(cache.Activate())choices=root.FindAll(TreeScope.Descendants,actions);
        if(choices.Count>1500)return null;
        List<(AutomationElement Element,int Mask,double Y)> anchors=[];
        AutomationElement? button=null,group=null;
        double heartY=0,tolerance=0;
        bool? expected=null;
        foreach(AutomationElement e in choices){
            token.ThrowIfCancellationRequested();
            var info=e.Cached;
            var r=info.BoundingRectangle;
            if(!info.IsEnabled || (info.IsOffscreen && !permitOffscreen) || !InBand(r))continue;
            int cmd=Command(info.Name);
            if(cmd==0)cmd=Command(info.HelpText);
            if(cmd!=0){
                if(SameProcess(id,info.ProcessId))anchors.Add((e,cmd,minimized?0:r.Top+r.Height/2));
                continue;
            }
            var state=Paired(info.Name,info.HelpText,out bool conflict);
            if(state==null && !(string.IsNullOrWhiteSpace(info.Name) && SpecificToggle(info.AutomationId)))continue;
            if(!SameProcess(id,info.ProcessId) || ConflictingLabel(info.Name) || ConflictingLabel(info.HelpText))continue;
            var scope=Scope(e,root,out bool row);
            if(row || (minimized && scope==null))continue;
            if(button!=null || conflict)return null;
            button=e;group=scope;expected=state;
            if(!minimized){heartY=r.Top+r.Height/2;tolerance=Math.Clamp(r.Height,18,60);}
        }
        if(button==null || anchors.Count==0 || button.GetRuntimeId() is not {Length:>=2 and <=128})return null;
        int mask=0;
        foreach(var anchor in anchors){
            token.ThrowIfCancellationRequested();
            if(!minimized && Math.Abs(anchor.Y-heartY)>tolerance)continue;
            var scope=Scope(anchor.Element,root,out bool row);
            if(row || (minimized && (scope==null || !Automation.Compare(scope,group!))))continue;
            mask|=anchor.Mask;
            if((!minimized && !requireTrack) || (mask&(mask-1))!=0)break;
        }
        if(mask==0 || ((minimized || requireTrack) && (mask&(mask-1))==0))return null;
        bool Track()=>!requireTrack || (card!=null && TrackInBar(minimized?group!:root,id,card,
            r=>minimized || (InBand(r) && Math.Abs(r.Top+r.Height/2-heartY)<=Math.Max(38,tolerance)),permitOffscreen));
        if(!Track() || button.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out _))return null;
        bool Ready(){
            if(token.IsCancellationRequested || !Track())return false;
            var now=button.Current;
            if(!now.IsEnabled || (now.IsOffscreen && !permitOffscreen) || !InBand(now.BoundingRectangle) ||
                !SameProcess(id,now.ProcessId) || ConflictingLabel(now.Name) || ConflictingLabel(now.HelpText))return false;
            bool? action=Paired(now.Name,now.HelpText,out bool clash);
            if(clash || action!=expected || (action==null && (!string.IsNullOrWhiteSpace(now.Name) || !SpecificToggle(now.AutomationId))))return false;
            return canSend();
        }
        if(button.TryGetCurrentPattern(TogglePattern.Pattern,out object toggleProvider)){
            var toggle=(TogglePattern)toggleProvider;
            var state=toggle.Current.ToggleState;
            if(state==ToggleState.Indeterminate || (expected==true && state==ToggleState.Off))return null;
            return new(h,id,state==ToggleState.On,"Toggle",()=>QuietPattern.Send(h,button,state,
                ()=>Ready() && toggle.Current.ToggleState==state && canSend()));
        }
        if(expected is {} selected && button.TryGetCurrentPattern(InvokePattern.Pattern,out _)){
            return new(h,id,selected,"Invoke",()=>QuietPattern.Send(h,button,null,Ready));
        }
        return null;
    }
}
