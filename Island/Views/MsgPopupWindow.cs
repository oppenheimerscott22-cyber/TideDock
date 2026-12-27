using AI_Island.Native;
using AI_Island.Services;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
    bool closing,dragged;
    static bool Quiet=>App.ShuttingDown || locked || SystemUiTracker.IsFullscreen || island is not { IsVisible:true };

    internal static void Attach(IslandWindow host){
        island=host;
        host.IsVisibleChanged+=(_,_)=>{if(host.IsVisible)ShowPendingRelease();};
        SystemEvents.SessionSwitch+=Session;
        host.Closed+=(_,_)=>{
            SystemEvents.SessionSwitch-=Session;
            StopAll();island=null;
        };
    }
    static void Session(object sender,SessionSwitchEventArgs e){
        if(e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))return;
        Application.Current?.Dispatcher.InvokeAsync(()=>{
            locked=e.Reason==SessionSwitchReason.SessionLock;
            LyricConductor.Surfaces();
            if(locked)StopAll();else ShowPendingRelease();
        });
    }
    internal static void StopAll(){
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
        queue.Add(notice,immediate);
        if(current==null)Pump();
        else if(immediate)current.Retract();
        else current.Schedule();
    }
    internal static void Pump(){
        if(current!=null || PopupPageWindow.IsOpen)return;
        if(Quiet){queue.Clear();return;}
        var next=queue.Next(Environment.TickCount64);
        if(next==null){LyricConductor.Surfaces();return;}
        try{
            var win=new MsgPopupWindow(next);
            current=win;
            LyricConductor.Surfaces();
            win.ArrangeAtIsland();
            win.Show();
            if(next.Kind is "im" or "toast" or "balance" or "agent")InkTheme.ExcludeSelfFromCapture(win);
            win.Animate();
        }catch(Exception ex){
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
        if(island?.TryFindResource("CapsuleFace") is FontFamily face)FontFamily=face;
        GlassDrag.Attach(this,()=>dragged=true);
        Bind(notice);
        timer.Tick+=(_,_)=>{timer.Stop();if(!Card.IsMouseOver && !IsMouseCaptured)Retract();};
        Card.MouseEnter+=(_,_)=>timer.Stop();
        Card.MouseLeave+=(_,_)=>{shownAt=Environment.TickCount64;Schedule();};
        LostMouseCapture+=(_,_)=>Schedule();
        SourceInitialized+=(_,_)=>{
            var src=(HwndSource)PresentationSource.FromVisual(this);
            src.AddHook(NoActivate);
            ArrangeAtIsland();
        };
        if(island!=null){island.LocationChanged+=Follow;island.SizeChanged+=Follow;}
        Closed+=(_,_)=>{
            closing=true;timer.Stop();
            if(island!=null){island.LocationChanged-=Follow;island.SizeChanged-=Follow;}
            if(current!=this)return;
            current=null;
            if(!Dispatcher.HasShutdownStarted)Dispatcher.InvokeAsync(Pump,DispatcherPriority.Background);
        };
    }
    static nint NoActivate(nint hwnd,int msg,nint w,nint l,ref bool handled){
        if(msg==0x21){handled=true;return 3;} // MA_NOACTIVATE
        return 0;
    }
    void Follow(object? s,EventArgs e){if(!dragged && !closing)ArrangeAtIsland();}
    internal static (int X,int Y,bool Above) Place(int cx,int top,int bottom,int left,int right,int minY,int maxY,int width,int height){
        bool up=bottom+height>maxY && top-height>=minY;
        return (Math.Clamp(cx-width/2,left,Math.Max(left,right-width)),
            Math.Clamp(up?top-height:bottom,minY,Math.Max(minY,maxY-height)),up);
    }
    void ArrangeAtIsland(){
        if(island==null || !Win32.GetWindowRect(new WindowInteropHelper(island).Handle,out var r))return;
        var (area,dpi)=Win32.PrimaryWorkArea();
        double scale=Math.Max(1,dpi/96.0);
        int w=(int)Math.Round(Width*scale),h=(int)Math.Round(Height*scale);
        int cx=r.Left+(r.Right-r.Left)/2;
        var p=Place(cx,r.Top,r.Bottom,area.Left,area.Right,area.Top,area.Bottom,w,h);
        direction=p.Above?-1:1;
        double origin=Math.Clamp((cx-p.X)/scale,24,Width-24);
        Card.RenderTransformOrigin=new((origin-12)/(Width-24),p.Above?1:0);
        Drop.VerticalAlignment=p.Above?VerticalAlignment.Bottom:VerticalAlignment.Top;
        Drop.RenderTransform=new TranslateTransform(origin-Width*.5,0);
        var handle=new WindowInteropHelper(this).Handle;
        if(handle==0){Left=p.X/scale;Top=p.Y/scale;}
        else Win32.SetWindowPos(handle,0,p.X,p.Y,w,h,Win32.SWP_NOACTIVATE|Win32.SWP_NOZORDER);
    }
    void Bind(Bubble notice){
        item=notice;
        bool dark=Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",1),0);
        SolidColorBrush Brush(string night,string day)=>new((Color)ColorConverter.ConvertFromString(dark?night:day));
        Resources["Face"]=Brush("#F0181B21","#F5FAFBFE");
        Resources["Ink"]=Brush("#FFF5F8FC","#FF0D1420");
        Resources["Sub"]=Brush("#FFC1CDDB","#FF394657");
        Resources["Wash"]=Brush("#21FFFFFF","#100E2640");
        Resources["Accent"]=notice.Alert?Brush("#FFFFA486","#FF9F3300"):Brush("#FF8BDCFD","#FF005D86");
        Symbol.Foreground=(Brush)Resources["Accent"];
        Symbol.Text=notice.Glyph;
        TxtTitle.Text=notice.Title;
        TxtBody.Text=notice.Body;
        TxtBody.ToolTip=notice.Body.Length>44?new TextBlock{Text=notice.Body,TextWrapping=TextWrapping.Wrap,MaxWidth=360,Foreground=SystemColors.InfoTextBrush}:null;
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
            Play.Content=song.Playing?"\uE769":"\uE768";Play.ToolTip=song.Playing?"暂停":"播放";
        }
        System.Windows.Automation.AutomationProperties.SetName(Card,notice.Title);
    }
    void Schedule(){
        if(closing)return;
        TxtTime.Text=queue.Count>0?"还有 "+queue.Count+" 条":item.Clock;
        if(Card.IsMouseOver || IsMouseCaptured)return;
        long remaining=BubbleQueue.Dwell(item.Duration,queue.Count)-(Environment.TickCount64-shownAt);
        timer.Stop();timer.Interval=TimeSpan.FromMilliseconds(Math.Max(60,remaining));timer.Start();
    }
    static void Keys(Animatable target,DependencyProperty prop,params (int ms,double v)[] frames){
        var a=new DoubleAnimationUsingKeyFrames();
        foreach(var f in frames)a.KeyFrames.Add(new SplineDoubleKeyFrame(f.v,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(f.ms)),new KeySpline(.2,.78,.31,1)));
        target.BeginAnimation(prop,a);
    }
    void Animate(){
        shownAt=Environment.TickCount64;
        if(SystemParameters.ClientAreaAnimation){
            Keys(Scale,ScaleTransform.ScaleXProperty,(0,.09),(158,.85),(261,1.021),(390,1));
            Keys(Scale,ScaleTransform.ScaleYProperty,(0,.16),(137,1.08),(255,.97),(390,1));
            Keys(Slide,TranslateTransform.YProperty,(0,-13*direction),(210,3*direction),(360,0));
            Drop.BeginAnimation(OpacityProperty,new DoubleAnimationUsingKeyFrames{KeyFrames={
                new LinearDoubleKeyFrame(.88,TimeSpan.Zero),new LinearDoubleKeyFrame(.84,TimeSpan.FromMilliseconds(78)),
                new LinearDoubleKeyFrame(0,TimeSpan.FromMilliseconds(215))}});
            Details.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(138)){BeginTime=TimeSpan.FromMilliseconds(115)});
            Details.Opacity=0;
            BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(92)));
        }else Opacity=1;
        Schedule();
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
    public void Retract(){
        if(closing)return;
        closing=true;timer.Stop();Card.IsHitTestVisible=false;
        if(!SystemParameters.ClientAreaAnimation){Close();return;}
        var fade=new DoubleAnimation(Opacity,0,TimeSpan.FromMilliseconds(172));
        fade.Completed+=(_,_)=>{if(IsVisible)Close();};
        Keys(Scale,ScaleTransform.ScaleXProperty,(0,Scale.ScaleX),(172,.24));
        Keys(Scale,ScaleTransform.ScaleYProperty,(0,Scale.ScaleY),(172,.12));
        Keys(Slide,TranslateTransform.YProperty,(0,Slide.Y),(172,-12*direction));
        BeginAnimation(OpacityProperty,fade);
    }
}
