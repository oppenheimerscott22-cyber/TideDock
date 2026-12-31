using AI_Island.Native;
using AI_Island.Services;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AI_Island.Views;

public partial class MsgPopupWindow : Window {
    static readonly BubbleQueue queue=new();
    static IslandWindow? island;
    static MsgPopupWindow? current,lower;
    static bool locked;
    static string pendingRelease="";
    internal static void ReleaseNotice(string notice){
        pendingRelease=notice;
        if(notice==""){RemoveKey("update");return;}
        ShowPendingRelease();
    }
    static void ShowPendingRelease(){
        if(pendingRelease=="" || Quiet)return;
        var parts=pendingRelease.Split('|',2);
        pendingRelease="";
        if(parts.Length!=2 || !Version.TryParse(parts[0],out var version) || version.Build<0)return;
        Post(new("update","潮汐桌面 "+version.ToString(3)+" 可更新",parts[1]+"\n点击查看更新内容和安装选项",
            "\uE895",SuiteLink.OpenUpdates,Key:"update",Duration:11000));
    }
    internal static bool Showing=>current!=null || lower!=null;
    internal static bool Locked=>locked;
    internal static void YieldAutomaticSong(){
        queue.Remove(i=>i.AutomaticSong);
        if(lower is {closing:false} b && b.item.AutomaticSong && !b.IsMouseOver)b.Retract();
        if(current is {closing:false} a && a.item.AutomaticSong && !a.IsMouseOver)a.Retract();
    }
    internal static bool HasMedia=>current?.item.Kind=="media" || lower?.item.Kind=="media" || queue.Has("media");
    internal static bool HasKey(string key)=>current?.item.Key==key || lower?.item.Key==key || queue.HasKey(key);
    internal static void RemoveKey(string key){
        queue.Remove(i=>i.Key==key);
        if(inbox.RemoveAll(e=>e.Value.Key==key)>0)PublishInbox();
        if(lower?.item.Key==key)lower.Retract();
        if(current?.item.Key==key)current.Retract();
        ScheduleStack();
    }
    internal static void YieldToUser(){
        lower?.PreserveUnread();
        current?.PreserveUnread();
        lower?.Retract();
        current?.Retract();
    }
    readonly DispatcherTimer timer=new(DispatcherPriority.Normal);
    Bubble item;
    long shownAt;
    int direction=1;
    bool closing;
    // Let a simultaneous lyric claim the upper mount before a notice is
    // dequeued. Only a real pendant can extend the short coalescing window.
    static DispatcherTimer? admission;
    static long queuedAt;
    static void Later(int ms){
        // Post can first be called by an IM worker. Create the timer here,
        // after dispatch to the same UI thread as the two pendants.
        if(admission==null){
            admission=new(DispatcherPriority.Normal);
            admission.Tick+=(_,_)=>{admission.Stop();Pump();};
        }
        admission.Stop();admission.Interval=TimeSpan.FromMilliseconds(ms);admission.Start();
    }
    internal static int WaitForLyrics(long elapsed,bool forming,bool probing){
        if(elapsed<180)return (int)(180-elapsed);
        if(forming && elapsed<1850)return 35;
        return probing && elapsed<650?50:0;
    }
    static bool Quiet=>App.ShuttingDown || locked || quietSession || SuiteLink.Parked || SystemUiTracker.IsFullscreen || island is not { IsVisible:true };
    internal static bool CanTakeBanners=>!Quiet && island?.WaitingForEntrance!=true && queue.Count<28;
    internal static bool CanShowReset=>CanTakeBanners && !PopupPageWindow.IsOpen && current?.item.Kind!="reset" && lower?.item.Kind!="reset";

    internal static void Attach(IslandWindow host){
        island=host;
        AttachInbox(host);
        host.IsVisibleChanged+=(_,_)=>{NoticeRelay.Surface();if(host.IsVisible){ShowPendingRelease();OfferAccounts();}};
        SystemEvents.SessionSwitch+=Session;
        host.Closed+=(_,_)=>{
            SystemEvents.SessionSwitch-=Session;
            StopAll();island=null;NoticeRelay.Surface();
        };
    }
    static void Session(object sender,SessionSwitchEventArgs e){
        if(e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))return;
        Application.Current?.Dispatcher.InvokeAsync(()=>{
            locked=e.Reason==SessionSwitchReason.SessionLock;
            NoticeRelay.Surface();
            LyricConductor.Surfaces();
            PublishInbox();
            if(locked)StopAll();else{ShowPendingRelease();OfferAccounts();LeaveQuiet();}
        });
    }
    internal static void StopAll(){
        admission?.Stop();queuedAt=0;
        monitor?.Stop();
        if(quietSession && !locked && !SuiteLink.Parked)
            foreach(var pending in queue.Pending)CountQuiet(pending);
        if(SuiteLink.Parked){
            inbox.Clear();missed=0;missedApps.Clear();quietSession=false;PublishInbox();
        }
        queue.Clear();
        var a=current;var b=lower;current=lower=null;
        if(b!=null){b.closing=true;b.Close();}
        if(a!=null){a.closing=true;a.Close();}
        NoticeRelay.Surface();
    }
    internal static void Forget(string kind){
        RemoveHistory(kind);
        queue.Remove(i=>i.Kind==kind);
        if(lower?.item.Kind==kind)lower.Retract();
        if(current?.item.Kind==kind)current.Retract();
        ScheduleStack();
    }
    public static void Show(string label,string text,int seconds=10,bool alert=false,Action? onOpen=null)=>
        Post(new("balance",label,text,alert?"\uE7BA":"\uE8C7",onOpen,Duration:seconds*1000,Alert:alert));
    public static void ShowQueued(string label,string text,int seconds=6){
        int split=text.IndexOf('：');
        bool named=split is >0 and <=36 && split+1<text.Length;
        Post(new("im",named?label+" · "+text[..split]:label,named?text[(split+1)..].TrimStart():text,
            "\uE8BD",()=>ImMonitorService.Restore(label),Duration:seconds*1000){Origin=label,Sender=named?text[..split]:""});
    }
    internal static void Preview(){
        Post(new("preview","潮汐桌面 · 应用联动","鼠标悬停可暂停轮播，右键可收起。","\uE7F4",Duration:4500),true);
        Post(new("preview","资源管理器 · 演示","正在复制   68%","\uE8B7",Progress:.68,Duration:2300));
        Post(new("preview","音乐 · 演示","用鼠标中键点主岛，随时呼出播放控制。","\uE8D6",Duration:3200));
    }
    internal static void Post(Bubble notice,bool immediate=false){
        var ui=Application.Current?.Dispatcher;
        if(ui==null || ui.HasShutdownStarted)return;
        if(!ui.CheckAccess()){ui.InvokeAsync(()=>Post(notice,immediate));return;}
        if(Quiet){
            if(!locked && !App.ShuttingDown && !SuiteLink.Parked && (quietSession || SystemUiTracker.IsFullscreen)
                && queue.Accept(notice,Environment.TickCount64)){
                quietSession=true;CountQuiet(Remember(notice));
            }
            return;
        }
        if(!queue.Accept(notice,Environment.TickCount64))return;
        notice=Remember(notice);
        var active=current?.item.Key==notice.Key?current:lower?.item.Key==notice.Key?lower:null;
        if(active is {closing:true} && notice.Kind=="progress" && notice.Key!="" &&
            notice.Progress<1 && (int)(active.item.Progress*4)==(int)(notice.Progress*4))return;
        if(active is {closing:false} && notice.Key!=""){
            bool completed=notice.Kind=="progress" && notice.Progress>=1 && active.item.Progress<1;
            active.Bind(notice);
            if(completed || (queue.Count==0 && notice.Kind!="progress") || immediate)
                active.shownAt=Environment.TickCount64;
            active.Schedule();return;
        }
        if(immediate)YieldToUser();
        if(queue.Count==0)queuedAt=Environment.TickCount64;
        queue.Add(notice,immediate);
        if(notice.Alert)AdmitPriority();
        if(queue.Count>=28)NoticeRelay.Surface();
        ScheduleStack();
        Pump();
    }
    internal static void Pump(){
        if(lower!=null || current is {closing:true} || current is {landed:false})return;
        if(Quiet){admission?.Stop();queue.Clear();NoticeRelay.Surface();return;}
        if(current!=null && (queue.Count==0 || !current.SpaceBelow()))return;
        if(PopupPageWindow.IsOpen || island?.WaitingForEntrance==true){
            if(queue.Count>0)Later(300);
            return;
        }
        admission?.Stop();
        long now=Environment.TickCount64;
        if(queue.Count>0){
            int wait=WaitForLyrics(now-queuedAt,island?.PendantArriving==true,LyricConductor.Probing);
            if(wait>0){Later(wait);return;}
        }
        var next=queue.Next(now);
        if(next?.Kind=="accounts" && !TideAccounts.AccountGuide.ShouldOffer(TideAccounts.AccountGuide.Folder,SuiteLink.Balances)){
            guideDone=true;
            next=queue.Next(now);
        }
        NoticeRelay.Surface();
        if(next==null){
            if(current==null)LyricConductor.Surfaces();else ScheduleStack();
            return;
        }
        MsgPopupWindow? win=null;
        try{
            win=new MsgPopupWindow(next);
            if(current==null)current=win;
            else if(next.Alert && !current.item.Alert && !current.pinned && !StackHeld && current.item.Song==null){
                // Keep the existing HWND, hover target, progress and remaining
                // time. Its clasps glide down with the new priority pendant.
                lower=current;current=win;
            }else lower=win;
            win.ArrangeAtIsland();
            win.Show();
            if(win.PrivateNotice)InkTheme.ExcludeSelfFromCapture(win);
            win.Animate();
            ScheduleStack();
        }catch(Exception ex){
            NoticeRelay.PresentationFailed();
            App.Log("bubble show "+ex.GetType().Name);
            if(current==win){current=lower;lower=null;current?.ArrangeAtIsland();}
            if(lower==win)lower=null;
            try{win?.Close();}catch{}
            ScheduleStack();
            island?.Dispatcher.InvokeAsync(Pump,DispatcherPriority.Background);
        }
    }
    MsgPopupWindow(Bubble notice){
        item=notice;InitializeComponent();
        ShowActivated=false;
        Opacity=0;
        if(island is {} host)IslandGlass.Link(host,this,Backdrop,Sheen,ReadVeil,Rim);
        Glass.SizeChanged+=(_,e)=>GlassClip.Rect=new Rect(e.NewSize);
        // Restrict the sample to the straight portion between the rounded ends.
        detailSample=new VisualBrush(Glass){AutoLayoutContent=false,Stretch=Stretch.Fill,
            ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,Viewbox=new Rect(.12,0,.76,1)};
        foreach(var button in new[]{Prev,Play,Next})
            button.ToolTip=GlassTip(System.Windows.Automation.AutomationProperties.GetName(button));
        GlassDrag.SnapText(this);
        TxtTitle.SizeChanged+=(_,_)=>TextTip(TxtTitle,false);
        TxtBody.SizeChanged+=(_,_)=>TextTip(TxtBody,true);
        IslandScreen.OwnSurface(this);
        SetupPendant();
        SetupInbox();
        Bind(notice);
        timer.Tick+=(_,_)=>{timer.Stop();if(!StackHeld)Retract();};
        Card.MouseEnter+=(_,_)=>ScheduleStack();
        Card.MouseLeave+=(_,_)=>{if(!closing)ScheduleStack(true);};
        LostMouseCapture+=(_,_)=>ScheduleStack();
        SourceInitialized+=(_,_)=>{
            var src=(HwndSource)PresentationSource.FromVisual(this);
            src.AddHook(NoActivate);
            ArrangeAtIsland();
        };
        DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(()=>Follow(null,EventArgs.Empty),DispatcherPriority.Loaded);
        if(island!=null){island.LocationChanged+=Follow;island.SizeChanged+=Follow;island.Card.SizeChanged+=Follow;}
        Closed+=(_,_)=>{
            closing=true;timer.Stop();CloseTips();Rest();
            if(island!=null){island.LocationChanged-=Follow;island.SizeChanged-=Follow;island.Card.SizeChanged-=Follow;}
            SlotClosed();
        };
    }
    void Follow(object? s,EventArgs e){if(!closing)ArrangeAtIsland();}
    internal static void Reanchor(bool display=false){
        if(current is {closing:false} win)win.ArrangeAtIsland();
    }
    internal static (int X,int Y,bool Above) Place(int cx,int top,int bottom,int left,int right,int minY,int maxY,int width,int height){
        bool up=bottom+height>maxY && top-height>=minY;
        return (Math.Clamp(cx-width/2,left,Math.Max(left,right-width)),
            Math.Clamp(up?top-height:bottom,minY,Math.Max(minY,maxY-height)),up);
    }
    readonly VisualBrush detailSample;
    bool PrivateNotice=>item.Kind is "im" or "toast" or "balance" or "agent" or "reset";
    ToolTip GlassTip(string text){
        // ToolTip opens in its own HWND and doesn't inherit the window's ink.
        var tip=new ToolTip{Content=text,HasDropShadow=false,
            Background=detailSample,Template=(ControlTemplate)Resources["GlassTip"]};
        GlassDrag.SnapText(tip);
        tip.SetBinding(ForegroundProperty,new Binding(nameof(Foreground)){Source=this});
        tip.SetBinding(FontFamilyProperty,new Binding(nameof(FontFamily)){Source=this});
        tip.SetBinding(BorderBrushProperty,new Binding(nameof(Border.BorderBrush)){Source=Rim});
        tip.Opened+=(_,_)=>{
            if(PrivateNotice && PresentationSource.FromVisual(tip) is HwndSource src)
                Win32.ExcludeFromCapture(src.Handle);
        };
        return tip;
    }
    void CloseTips(){
        foreach(var element in new FrameworkElement[]{TxtTitle,TxtBody,TxtTime,Prev,Play,Next})
            if(element.ToolTip is ToolTip {IsOpen:true} tip)tip.IsOpen=false;
    }
    void TextTip(TextBlock block,bool wrap){
        string text=block.Text;
        double width=block.ActualWidth>0?block.ActualWidth:wrap?276:200;
        bool clipped=text.Length>56 || text.Contains('\n') || text.Contains('\r');
        if(!clipped && text.Length!=0){
            var measure=new FormattedText(text,System.Globalization.CultureInfo.CurrentUICulture,
                block.FlowDirection,new Typeface(block.FontFamily,block.FontStyle,block.FontWeight,block.FontStretch),
                block.FontSize,Brushes.Black,null,TextFormattingMode.Display,VisualTreeHelper.GetDpi(block).PixelsPerDip);
            if(wrap){measure.MaxTextWidth=width;measure.LineHeight=block.LineHeight;}
            clipped=wrap?measure.Height>block.MaxHeight:measure.Width>width;
        }
        if(clipped){
            if(block.ToolTip is ToolTip tip)tip.Content=text;
            else block.ToolTip=GlassTip(text);
        }else if(block.ToolTip is ToolTip old){old.IsOpen=false;block.ToolTip=null;}
    }
    void Bind(Bubble notice){
        item=notice;
        Symbol.Style=(Style)Resources[notice.Alert?(object)"AlertGlyph":typeof(TextBlock)];
        Symbol.Text=notice.Glyph;
        if(!Card.IsMouseOver)cursor=0;
        PresentText();
        Card.Cursor=notice.Open!=null?Cursors.Hand:Cursors.Arrow;
        Rail.Visibility=notice.Progress>=0?Visibility.Visible:Visibility.Collapsed;
        ProgressScale.ScaleX=Math.Clamp(notice.Progress,0,1);
        bool music=notice.Song!=null;
        if(heartCard?.Source!=notice.Song?.Source||heartCard?.Title!=notice.Song?.Title||heartCard?.Artist!=notice.Song?.Artist){
            heartCard=notice.Song;
            ++heartTicket;
            if(heartCard is {} playing){
                RefreshPopupHeart(playing,heartTicket,true,false);
                RefreshPopupHeart(playing,heartTicket,false,false);
            }
        }
        NowPlaying.Visibility=music?Visibility.Visible:Visibility.Collapsed;
        TxtBody.Visibility=music?Visibility.Collapsed:Visibility.Visible;
        Cover.ImageSource=notice.Song?.Cover;
        Symbol.Visibility=Cover.ImageSource==null?Visibility.Visible:Visibility.Hidden;
        if(notice.Song is {} song){
            Track.Text=song.Title;Artist.Text=song.Artist;
            Prev.IsEnabled=song.Previous;Next.IsEnabled=song.Next;Play.IsEnabled=song.Toggle;
            Play.Content=song.Playing?"\uE769":"\uE768";
            ((ToolTip)Play.ToolTip).Content=song.Playing?"暂停":"播放";
        }
    }
    void Schedule(){
        if(closing)return;
        TxtTime.Text=(pinned?"已固定 · ":"")+(queue.Count>0 && (lower??current)==this?"还有 "+queue.Count+" 条":item.Clock);
        timer.Stop();
        if(pinned || !landed || StackHeld || current is {closing:true} or {landed:false} || lower is {landed:false,closing:false})return;
        long now=Environment.TickCount64;
        long remaining=BubbleQueue.ReadingTime(item,queue.Count)-(now-shownAt);
        if(this==current && lower is {landed:true,closing:false} b)
            remaining=Math.Max(remaining,700-(now-b.landedAt));
        timer.Interval=TimeSpan.FromMilliseconds(Math.Max(60,remaining));timer.Start();
    }
    MediaCard? heartCard;
    int heartTicket;
    PlayerHeart.State remoteHeart;
    bool savedHeart;
    void PopupHeart(object sender,RoutedEventArgs e){
        e.Handled=true;
        if(closing||heartCard is not {} song||!IslandMedia.HeartCurrent(song))return;
        RefreshPopupHeart(song,heartTicket,sender==DeviceLike,true);
    }
    async void RefreshPopupHeart(MediaCard song,int ticket,bool local,bool write){
        var button=local?DeviceLike:ProviderLike;
        button.IsEnabled=false;
        button.Content=local?"… 本地":"…";
        button.ClearValue(Control.ForegroundProperty);
        string player=IslandMedia.Label(song.Source);
        button.ToolTip=local?"只管理潮汐本地喜欢":player+" · 播放器红心";
        if(!IslandMedia.HeartCurrent(song)||PlayerHeart.Identify(song) is not {} key){
            button.Content=local?"♡ 本地":"♡";return;
        }
        try{
            bool liked;
            if(local){
                var desired=!savedHeart;
                liked=await Task.Run(()=>{
                    var db=TideMusic.LocalHearts.Library;
                    if(write)db.Save(key,desired);
                    return db.Read().Contains(key);
                });
                if(closing||ticket!=heartTicket)return;
                savedHeart=liked;button.IsEnabled=true;
            }else{
                var state=await PlayerHeart.Resolve(song,write&&remoteHeart.Where is PlayerHeart.Kind.Player or PlayerHeart.Kind.Background?remoteHeart:null);
                if(closing||ticket!=heartTicket)return;
                remoteHeart=state;
                liked=state.Where==PlayerHeart.Kind.Player&&state.Liked;
                button.IsEnabled=state.Where is not (PlayerHeart.Kind.Local or PlayerHeart.Kind.NoTrack);
                if(!button.IsEnabled)button.ToolTip=player+" · 未提供可核实的红心，不会转存本地";
                if(state.Where is PlayerHeart.Kind.Unconfirmed or PlayerHeart.Kind.Failed){
                    button.Content="?";button.ToolTip=player+" · 状态未确认，点击刷新";return;
                }
            }
            button.Content=(liked?"♥":"♡")+(local?" 本地":"");
            if(liked)button.Foreground=local?Brushes.HotPink:Brushes.Crimson;
            System.Windows.Automation.AutomationProperties.SetName(button,(local?"潮汐本地":player)+(liked?"取消喜欢":"喜欢"));
        }catch{if(ticket==heartTicket&&!closing){button.Content="!";button.ToolTip="读取失败，请重新打开";}}
    }
    async void Control_Click(object sender,RoutedEventArgs e){
        e.Handled=true;
        if(item.Song is not {} song || closing)return;
        bool ok=await IslandMedia.Control(song,sender==Prev?-1:sender==Next?1:0);
        if(!ok && !closing && item.Song==song)Artist.Text="该播放器暂未响应";
    }
    void Dismiss_Click(object sender,RoutedEventArgs e){e.Handled=true;Dismiss();}
    void Card_Click(object sender,MouseButtonEventArgs e){
        if(!closing && TxtTime.IsMouseOver){e.Handled=true;ShowInbox();return;}
        if(closing || item.Song!=null)return;
        Dismiss();
        OpenSource(item);
    }
}
