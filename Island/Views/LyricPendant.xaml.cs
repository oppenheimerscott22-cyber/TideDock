using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class IslandWindow {
    // Card can also contain the app rail. Only the main capsule, whose
    // left edge stays at -Card.Width/2, carries the notification.
    internal double MainClaspOffset=>LyricFilament.ClaspOffset(Math.Min(360,Card.Width+2*_mainOffset));

    // Anchor to the music glass, not the centre of the desktop or the whole host HWND.
    internal (double Center,double Pin) LyricAnchor()=>MediaSlot(false);
    internal (double Center,double Pin) MediaSlot(bool video){
        string alternate=video?"":LyricConductor.AlternatePlayer;
        foreach(var cell in _cells)
            if(!IsDot(cell) && cell.IsHitTestVisible && cell.Visibility==Visibility.Visible && cell.Content is Caption {Media:not null} label && (label.Video!=null)==video &&
                (alternate=="" ? label.App!="其他播放器" : PlayerWords.Player(label.Media.Source)==alternate)){
                double left=Canvas.GetLeft(cell);
                if(double.IsFinite(left) && double.IsFinite(cell.Width)){
                    double middle=left+cell.Width/2;
                    return (middle-Card.Width/2,Math.Clamp(cell.Width/2-57,0,126));
                }
            }
        return (_mainOffset,MainClaspOffset);
    }
}

internal partial class LyricPendant : Window {
    readonly IslandWindow host;
    readonly LyricMotion motion=new();
    readonly bool animate;
    Point mount,grab,hinge;
    int direction=1;
    bool drawing,done;
    Action? home;
    long stamp,lastPull;
    double centre,screenX=double.NaN,pin;
    IslandScreen lastScreen;
    internal bool Held=>motion.Held;
    internal bool Forming=>IsVisible && motion.Age<1.60;
    internal bool NoticeAnchor(out Point edge,out Vector halfSpan,out int sign){
        sign=direction;edge=default;halfSpan=default;
        if(done || !IsVisible || !Plate.IsLoaded || Plate.ActualWidth<=0 || motion.Age<.81)return false;
        // Transform both clasps: the two ends move to different heights
        // when the lyric plate swings. Its HWND does not rotate with it.
        double cx=Plate.ActualWidth*.5,y=sign>0?Plate.ActualHeight:0;
        double dx=LyricFilament.ClaspOffset(Plate.ActualWidth);
        Point left=Plate.PointToScreen(new(cx-dx,y)),right=Plate.PointToScreen(new(cx+dx,y));
        halfSpan=(right-left)*.5;
        edge=left+halfSpan;
        return true;
    }
    internal LyricPendant(IslandWindow parent){
        host=parent;InitializeComponent();
        IslandScreen.OwnSurface(this);
        animate=SystemParameters.ClientAreaAnimation;
        IslandGlass.Link(host,this,Backdrop,Sheen,ReadVeil,Rim);
        ContentClip.Clip=GlassClip;
        SetupTools();
        IsVisibleChanged+=(_,_)=>{
            host.SetLyricWrap(IsVisible?host.LyricAnchor().Center:null);
            MsgPopupWindow.LyricMoved();
        };
        SourceInitialized+=(_,_)=>{
            ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Input);
            Locate();
        };
        DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(()=>{if(IsVisible)Locate();RefreshInk();},System.Windows.Threading.DispatcherPriority.Loaded);
        Plate.MouseLeftButtonDown+=Grab;
        Plate.MouseMove+=Pull;
        Plate.MouseLeftButtonUp+=(_,e)=>{if(Plate.IsMouseCaptured){e.Handled=true;Plate.ReleaseMouseCapture();}};
        Plate.LostMouseCapture+=(_,_)=>{if(motion.Held){motion.Release();Wake();}};
        Plate.MouseRightButtonUp+=(_,e)=>{e.Handled=true;if(!motion.Held)LyricConductor.Pick();};
        Closed+=(_,_)=>{
            done=true;Rest();
            host.LocationChanged-=Follow;host.SizeChanged-=Follow;host.Card.SizeChanged-=Follow;
        };
        host.LocationChanged+=Follow;host.SizeChanged+=Follow;host.Card.SizeChanged+=Follow;
    }
    nint Input(nint hwnd,int msg,nint w,nint l,ref bool handled){
        if(msg==0x21){handled=true;return 3;}
        if(msg==0x84 && !Plate.IsMouseCaptured){
            var p=Plate.PointFromScreen(new((short)(long)l,(short)((long)l>>16)));
            if(!Plate.IsHitTestVisible || !new Rect(Plate.RenderSize).Contains(p)){
                handled=true;return -1; // the silver wrap is not a second click target
            }
        }
        return 0;
    }
    internal static (int Left,int Top,double PegX,double PegY,int Sign) Fit(int x,int top,int bottom,
        int left,int right,int minY,int maxY,double scale,double width,double height){
        int w=(int)Math.Round(width*scale),h=(int)Math.Round(height*scale);
        int sign=bottom+241*scale>maxY && top-minY>maxY-bottom?-1:1;
        int px=Math.Clamp(x-w/2,left,Math.Max(left,right-w));
        int py=Math.Clamp(sign==1?top-(int)(6*scale):bottom+(int)(6*scale)-h,minY,Math.Max(minY,maxY-h));
        return (px,py,(x-px)/scale,((sign==1?bottom:top)-py)/scale,sign);
    }
    internal void Locate(){
        if(done || !host.IsLoaded || !Win32.GetWindowRect(new WindowInteropHelper(host).Handle,out var rect))return;
        var area=IslandScreen.Primary();
        double sc=area.Scale;
        Width=Math.Min(726,area.Width);
        Height=Math.Min(350,area.Height);
        var anchor=host.LyricAnchor();
        if(IsVisible)host.SetLyricWrap(anchor.Center);
        int cx=rect.Left+(rect.Right-rect.Left)/2+area.Pixels(anchor.Center);
        var p=Fit(cx,rect.Top,rect.Bottom,area.Left,area.Right,area.Top,area.Bottom,sc,Width,Height);
        if(lastScreen==area && double.IsFinite(screenX) && Math.Abs(screenX-cx)>1 && animate){
            motion.Nudge((screenX-cx)/sc);Wake();
        }
        lastScreen=area;screenX=cx;
        direction=p.Sign;
        // The chain still wraps around the clear gap before the waveform.
        // Its eyelet, not the centre of the 410 DIP card, belongs at that X.
        pin=area.Pixels(anchor.Pin)/sc;
        mount=new(p.PegX+pin,p.PegY-direction*1.5);
        var padding=Math.Min(228,Width/2);
        centre=Math.Clamp(p.PegX,padding,Width-padding)+pin;
        Canvas.SetLeft(Plate,-Plate.Width/2-pin);
        Canvas.SetTop(Plate,direction==1?0:-Plate.Height);
        Plate.RenderTransformOrigin=new(.5+pin/Plate.Width,direction==1?0:1);
        area.Position(this,new Win32.RECT{Left=p.Left,Top=p.Top,Right=p.Left+area.Pixels(Width),Bottom=p.Top+area.Pixels(Height)});
        Paint();
    }
    void Follow(object? o,EventArgs e){if(IsVisible)Locate();}
    void Grab(object sender,MouseButtonEventArgs e){
        if(Tools.IsMouseOver || !Plate.IsHitTestVisible || !Plate.CaptureMouse())return;
        e.Handled=true;motion.Grab();
        var p=e.GetPosition(this);grab=new(p.X-hinge.X,p.Y-hinge.Y);
        lastPull=Stopwatch.GetTimestamp();
        Rest();
    }
    void Pull(object sender,MouseEventArgs e){
        if(!motion.Held || !Plate.IsMouseCaptured)return;
        if(e.LeftButton!=MouseButtonState.Pressed){Plate.ReleaseMouseCapture();return;}
        var p=e.GetPosition(this);long now=Stopwatch.GetTimestamp();
        motion.Pull(p.X-grab.X-centre,(p.Y-grab.Y-mount.Y)*direction,Stopwatch.GetElapsedTime(lastPull,now).TotalSeconds);
        lastPull=now;Paint();e.Handled=true;
    }
    LyricInk? currentInk;
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e){
        base.OnPropertyChanged(e);
        if(e.Property==ForegroundProperty && currentInk!=null)RefreshInk();
    }
    void RefreshInk(bool refreshTranslation=true){
        if(currentInk==null || done)return;
        var color=(Foreground as SolidColorBrush)?.Color??Colors.White;
        var dpi=VisualTreeHelper.GetDpi(this).DpiScaleX;
        Glyphs.Margin=currentInk.Translation==null?default:new Thickness(0,0,0,32);
        Glyphs.Source=currentInk.Render(dpi,color);
        if(refreshTranslation){
            TranslatedInk.Source=currentInk.Translation?.Render(dpi,color);
            TranslatedInk.Visibility=currentInk.Translation==null?Visibility.Collapsed:Visibility.Visible;
        }
    }
    internal void ShowInk(LyricInk ink){
        bool changed=!ReferenceEquals(currentInk?.Translation,ink.Translation);
        if(!changed && currentInk is {} old && (ReferenceEquals(old.Mask,ink.Mask) ||
           (ink.Revision!=0 && ink.Revision==old.Revision && ink.Height==old.Height)))return;
        if(Glyphs.Visibility!=Visibility.Visible){
            Lines.BeginAnimation(OpacityProperty,null);
            Roll.BeginAnimation(TranslateTransform.YProperty,null);
            Words.Visibility=Visibility.Collapsed;
            Glyphs.Visibility=Visibility.Visible;
            System.Windows.Automation.AutomationProperties.SetName(Plate,"播放器同步歌词");
        }
        currentInk=ink;RefreshInk(changed);
    }
    static void FitLine(TextBlock line,string text,int size,int min){
        line.Text=text;line.FontSize=size;
        line.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        if(line.DesiredSize.Width>370){
            line.FontSize=Math.Max(min,Math.Floor(size*370/line.DesiredSize.Width));
        }
    }
    internal void Caption(string text,string lower){
        if(Glyphs.Visibility==Visibility.Visible){
            TranslatedInk.Source=null;TranslatedInk.Visibility=Visibility.Collapsed;
            currentInk=null;Glyphs.Source=null;Glyphs.Visibility=Visibility.Collapsed;
            Words.Visibility=Visibility.Visible;
            System.Windows.Automation.AutomationProperties.SetName(Plate,text);
        }
        if(MainText.Text==text && NextText.Text==lower)return;
        bool roll=IsVisible && motion.Age>1 && MainText.Text!=text && animate;
        NextText.Visibility=lower==""?Visibility.Hidden:Visibility.Visible;
        MainText.Height=28;NextText.Height=22;
        FitLine(MainText,text,19,14);FitLine(NextText,lower,14,12);
        System.Windows.Automation.AutomationProperties.SetName(Plate,text);
        if(!roll)return;
        MainText.BeginAnimation(OpacityProperty,new DoubleAnimation(.85,1,TimeSpan.FromMilliseconds(95)));
    }
    internal void Present(bool replay){
        if(done)return;
        if(!IsVisible || replay){
            motion.Start(animate && replay);
            screenX=double.NaN;
            Locate();
            if(!IsVisible){
                if(host.IsVisible && Owner==null)Owner=host;
                Show();Locate();
            }
            Wake();
        }
    }
    internal void ReturnHome(Action arrived){
        if(done || !IsVisible || !animate || motion.Age<=0){arrived();return;}
        if(Plate.IsMouseCaptured)Plate.ReleaseMouseCapture();
        home=arrived;
        motion.Recall();
        Plate.IsHitTestVisible=false;
        Wake();
    }
    internal void CancelReturn(){
        if(home==null)return;
        home=null;motion.Resume();Paint();Wake();
    }
    internal void Park(){
        home=null;motion.Resume();
        SetTools(null);
        if(Plate.IsMouseCaptured)Plate.ReleaseMouseCapture();
        Rest();
        if(IsVisible)Hide();
    }
    void Wake(){
        if(done || drawing || !IsVisible || motion.Held)return;
        if(!animate){motion.Start(false);Paint();return;}
        stamp=Stopwatch.GetTimestamp();drawing=true;
        CompositionTarget.Rendering+=Frame;
    }
    void Rest(){
        if(!drawing)return;
        CompositionTarget.Rendering-=Frame;drawing=false;
    }
    void Frame(object? sender,EventArgs e){
        if(!IsVisible || done){Rest();return;}
        long now=Stopwatch.GetTimestamp();
        motion.Advance(Stopwatch.GetElapsedTime(stamp,now).TotalSeconds);stamp=now;
        Paint();
        if(!motion.Moving){
            Rest();
            var arrived=home;home=null;arrived?.Invoke();
        }
    }
    void Paint(){
        double guard=Math.Min(228,Width/2);
        double fit=Math.Clamp(Width/456,.1,1);
        double x=Math.Clamp(centre+motion.Tip().X-pin,guard,Width-guard)+pin*fit;
        var pose=motion.Pose(mount,x,direction,fit,VisualTreeHelper.GetDpi(this));
        hinge=pose.Hinge;
        Grow.ScaleX=pose.ScaleX;Grow.ScaleY=pose.ScaleY;
        Lean.Angle=pose.Lean;
        Slide.X=hinge.X;Slide.Y=hinge.Y;
        Plate.Opacity=pose.Opacity;
        Plate.IsHitTestVisible=pose.Interactive;
        Wire.Frame(motion.Age,mount,hinge,direction);
        if(IsVisible)MsgPopupWindow.LyricMoved();
    }
}
