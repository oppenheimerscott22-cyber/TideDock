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
    static MsgPopupWindow? current;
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
    internal static bool Showing=>current!=null;
    internal static bool Locked=>locked;
    internal static void YieldAutomaticSong(){
        queue.Remove(i=>i.AutomaticSong);
        if(current is {closing:false} visible && visible.item.AutomaticSong && !visible.IsMouseOver)
            visible.Retract();
    }
    internal static bool HasMedia=>current?.item.Kind=="media" || queue.Has("media");
    internal static bool HasKey(string key)=>current?.item.Key==key || queue.HasKey(key);
    internal static void RemoveKey(string key){
        queue.Remove(i=>i.Key==key);
        if(current?.item.Key==key)current.Retract();
    }
    internal static void YieldToUser()=>current?.Retract();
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
            admission=new(DispatcherPriority.Background);
            admission.Tick+=(_,_)=>{admission.Stop();Pump();};
        }
        admission.Stop();admission.Interval=TimeSpan.FromMilliseconds(ms);admission.Start();
    }
    internal static int WaitForLyrics(long elapsed,bool forming,bool probing){
        if(elapsed<180)return (int)(180-elapsed);
        if(forming)return 35;
        return probing && elapsed<650?50:0;
    }
    static bool Quiet=>App.ShuttingDown || locked || SystemUiTracker.IsFullscreen || island is not { IsVisible:true };
    internal static bool CanTakeBanners=>!Quiet && island?.WaitingForEntrance!=true && queue.Count<28;

    internal static void Attach(IslandWindow host){
        island=host;
        host.IsVisibleChanged+=(_,_)=>{NoticeRelay.Surface();if(host.IsVisible)ShowPendingRelease();};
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
            if(locked)StopAll();else ShowPendingRelease();
        });
    }
    internal static void StopAll(){
        admission?.Stop();queuedAt=0;
        queue.Clear();
        if(current is {} win){current=null;win.closing=true;win.Close();}
    }
    internal static void Forget(string kind){
        queue.Remove(i=>i.Kind==kind);
        if(current?.item.Kind==kind)current.Retract();
        else current?.Schedule();
    }
    public static void Show(string label,string text,int seconds=10,bool alert=false,Action? onOpen=null)=>
        Post(new("balance",label,text,alert?"\uE7BA":"\uE8C7",onOpen,Duration:seconds*1000,Alert:alert));
    public static void ShowQueued(string label,string text,int seconds=6){
        int split=text.IndexOf('：');
        bool named=split is >0 and <=36 && split+1<text.Length;
        Post(new("im",named?label+" · "+text[..split]:label,named?text[(split+1)..].TrimStart():text,
            "\uE8BD",()=>ImMonitorService.Restore(label),Duration:seconds*1000));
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
        if(Quiet || !queue.Accept(notice,Environment.TickCount64))return;
        if(current is {closing:false} active && notice.Key!="" && active.item.Key==notice.Key){
            active.Bind(notice);
            if((queue.Count==0 && (notice.Kind!="progress" || notice.Progress==1)) || immediate)active.shownAt=Environment.TickCount64;
            active.Schedule();return;
        }
        if(queue.Count==0)queuedAt=Environment.TickCount64;
        queue.Add(notice,immediate);
        if(queue.Count>=28)NoticeRelay.Surface();
        if(current==null)Pump();
        else if(immediate)current.Retract();
        else current.Schedule();
    }
    internal static void Pump(){
        if(current!=null || PopupPageWindow.IsOpen || island?.WaitingForEntrance==true)return;
        admission?.Stop();
        if(Quiet){queue.Clear();return;}
        long now=Environment.TickCount64;
        if(queue.Count>0){
            int wait=WaitForLyrics(now-queuedAt,LyricConductor.Arriving,LyricConductor.Probing);
            if(wait>0){Later(wait);return;}
        }
        var next=queue.Next(now);
        if(next==null){LyricConductor.Surfaces();return;}
        try{
            var win=new MsgPopupWindow(next);
            current=win;
            win.ArrangeAtIsland();
            win.Show();
            if(win.PrivateNotice)InkTheme.ExcludeSelfFromCapture(win);
            win.Animate();
            if(next.Kind=="toast" && win.IsVisible)SuiteLink.ToastShown();
        }catch(Exception ex){
            NoticeRelay.PresentationFailed();
            App.Log("bubble show "+ex.GetType().Name);
            var failed=current;current=null;
            try{failed?.Close();}catch{}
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
        foreach(var button in new[]{Dismiss,Prev,Play,Next})
            button.ToolTip=GlassTip(System.Windows.Automation.AutomationProperties.GetName(button));
        GlassDrag.SnapText(this);
        IslandScreen.OwnSurface(this);
        SetupPendant();
        Bind(notice);
        timer.Tick+=(_,_)=>{timer.Stop();if(!Card.IsMouseOver && !Card.IsMouseCaptured)Retract();};
        Card.MouseEnter+=(_,_)=>timer.Stop();
        Card.MouseLeave+=(_,_)=>{shownAt=Environment.TickCount64;Schedule();};
        LostMouseCapture+=(_,_)=>Schedule();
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
            if(current!=this)return;
            current=null;
            if(!Dispatcher.HasShutdownStarted)Dispatcher.InvokeAsync(Pump,DispatcherPriority.Background);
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
    bool PrivateNotice=>item.Kind is "im" or "toast" or "balance" or "agent";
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
        foreach(var element in new FrameworkElement[]{TxtBody,Dismiss,Prev,Play,Next})
            if(element.ToolTip is ToolTip {IsOpen:true} tip)tip.IsOpen=false;
    }
    void Bind(Bubble notice){
        item=notice;
        Symbol.Style=(Style)Resources[notice.Alert?(object)"AlertGlyph":typeof(TextBlock)];
        Symbol.Text=notice.Glyph;
        TxtTitle.Text=notice.Title;
        TxtBody.Text=notice.Body;
        if(notice.Body.Length>44){
            if(TxtBody.ToolTip is ToolTip tip)tip.Content=notice.Body;
            else TxtBody.ToolTip=GlassTip(notice.Body);
        }else if(TxtBody.ToolTip is ToolTip old){old.IsOpen=false;TxtBody.ToolTip=null;}
        Card.Cursor=notice.Open!=null?Cursors.Hand:Cursors.Arrow;
        Rail.Visibility=notice.Progress>=0?Visibility.Visible:Visibility.Collapsed;
        ProgressScale.ScaleX=Math.Clamp(notice.Progress,0,1);
        bool music=notice.Song!=null;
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
        System.Windows.Automation.AutomationProperties.SetName(Card,notice.Title);
    }
    void Schedule(){
        if(closing)return;
        TxtTime.Text=queue.Count>0?"还有 "+queue.Count+" 条":item.Clock;
        if(!landed || Card.IsMouseOver || Card.IsMouseCaptured)return;
        long remaining=BubbleQueue.Dwell(item.Duration,queue.Count)-(Environment.TickCount64-shownAt);
        timer.Stop();timer.Interval=TimeSpan.FromMilliseconds(Math.Max(60,remaining));timer.Start();
    }
    async void Control_Click(object sender,RoutedEventArgs e){
        e.Handled=true;
        if(item.Song is not {} song || closing)return;
        bool ok=await IslandMedia.Control(song,sender==Prev?-1:sender==Next?1:0);
        if(!ok && !closing && item.Song==song)Artist.Text="该播放器暂未响应";
    }
    void Dismiss_Click(object sender,RoutedEventArgs e){e.Handled=true;Retract();}
    void Card_Click(object sender,MouseButtonEventArgs e){
        if(closing || item.Song!=null)return;
        try{item.Open?.Invoke();}catch(Exception ex){App.Log("bubble open "+ex.GetType().Name);}
        Retract();
    }
}
