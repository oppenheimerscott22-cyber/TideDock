using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class IslandWindow {
    // Anchor to the music glass, not the centre of the desktop or the whole host HWND.
    internal double LyricPeg(){
        foreach(var cell in _cells)
            if(cell.IsHitTestVisible && cell.Visibility==Visibility.Visible && cell.Content is Caption {Song:not null}){
                double left=Canvas.GetLeft(cell);
                if(double.IsFinite(left) && double.IsFinite(cell.Width))
                    return Math.Clamp(left+cell.Width-57,24,Card.Width-25)-Card.Width/2;
            }
        return Math.Min(_split?286:360,Card.Width)-73-Card.Width/2;
    }
}

internal partial class LyricPendant : Window {
    readonly IslandWindow host;
    readonly LyricMotion motion=new();
    readonly bool animate;
    Point mount,grab,hinge;
    int direction=1;
    bool drawing,done;
    long stamp,lastPull;
    double centre,screenX=double.NaN;
    internal bool Held=>motion.Held;
    internal LyricPendant(IslandWindow parent){
        host=parent;InitializeComponent();
        animate=SystemParameters.ClientAreaAnimation;
        // Reuse the island's actual live pixels, brushes, ink and edge contrast. No
        // second capture loop and no screen-to-screen feedback from the pendant.
        Backdrop.SetBinding(Image.SourceProperty,new Binding("Source"){Source=host.BlurImage});
        Backdrop.SetBinding(EffectProperty,new Binding("Effect"){Source=host.BlurImage});
        Backdrop.Opacity=host.BlurImage.Opacity;
        Sheen.Background=host.GlassSheen.Background;Sheen.Opacity=host.GlassSheen.Opacity;
        Rim.BorderBrush=host.GlassRim.BorderBrush;
        ReadVeil.SetBinding(System.Windows.Shapes.Shape.FillProperty,new Binding("Fill"){Source=host.ReadVeil});
        Lines.SetBinding(EffectProperty,new Binding("Effect"){Source=host.TextRow});
        SetBinding(ForegroundProperty,new Binding("Foreground"){Source=host.TxtTime});
        SetBinding(FontFamilyProperty,new Binding("FontFamily"){Source=host.TxtTime});
        SourceInitialized+=(_,_)=>{
            ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Input);
            Locate();
        };
        Plate.MouseLeftButtonDown+=Grab;
        Plate.MouseMove+=Pull;
        Plate.MouseLeftButtonUp+=(_,e)=>{if(Plate.IsMouseCaptured){e.Handled=true;Plate.ReleaseMouseCapture();}};
        Plate.LostMouseCapture+=(_,_)=>{motion.Release();Wake();};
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
        var (area,dpi)=Win32.PrimaryWorkArea();
        double sc=Math.Max(1,dpi/96d);
        Width=Math.Min(726,(area.Right-area.Left)/sc);
        Height=Math.Min(306,(area.Bottom-area.Top)/sc);
        int cx=(rect.Left+rect.Right)/2+(int)Math.Round(host.LyricPeg()*sc);
        var p=Fit(cx,rect.Top,rect.Bottom,area.Left,area.Right,area.Top,area.Bottom,sc,Width,Height);
        if(double.IsFinite(screenX) && Math.Abs(screenX-cx)>1 && animate){
            motion.Nudge((screenX-cx)/sc);Wake();
        }
        screenX=cx;
        direction=p.Sign;
        mount=new(p.PegX,p.PegY-direction*1.5);
        var padding=Math.Min(222,Width/2);
        centre=Math.Clamp(mount.X,padding,Width-padding);
        Canvas.SetTop(Plate,direction==1?0:-Plate.Height);
        Plate.RenderTransformOrigin=new(.5,direction==1?0:1);
        nint hwnd=new WindowInteropHelper(this).Handle;
        if(hwnd==0){Left=p.Left/sc;Top=p.Top/sc;}
        else Win32.SetWindowPos(hwnd,0,p.Left,p.Top,(int)Math.Round(Width*sc),(int)Math.Round(Height*sc),
            Win32.SWP_NOZORDER|Win32.SWP_NOACTIVATE);
        Paint();
    }
    void Follow(object? o,EventArgs e){if(IsVisible)Locate();}
    void Grab(object sender,MouseButtonEventArgs e){
        if(!Plate.IsHitTestVisible || !Plate.CaptureMouse())return;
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
    internal void Caption(string text,string lower){
        if(MainText.Text==text && NextText.Text==lower)return;
        bool roll=IsVisible && motion.Age>1 && MainText.Text!=text && animate;
        MainText.Text=text;NextText.Text=lower;
        NextText.Visibility=lower==""?Visibility.Collapsed:Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(Plate,text);
        if(!roll)return;
        Roll.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(7,0,TimeSpan.FromMilliseconds(265)){
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
        Lines.BeginAnimation(OpacityProperty,new DoubleAnimation(.28,1,TimeSpan.FromMilliseconds(178)));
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
    internal void Park(){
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
        Paint();if(!motion.Moving)Rest();
    }
    void Paint(){
        double t=motion.Age;
        var (dx,dy)=motion.Tip();
        double shift=LyricMotion.Ease((t-.39)/.45);
        double guard=Math.Min(230,Width/2);
        double x=Math.Clamp(centre+dx,guard,Width-guard);
        hinge=new(mount.X+(x-mount.X)*shift,mount.Y+direction*dy);
        double k=LyricMotion.Ease((t-.765)/.445);
        double rebound=.055*Math.Sin(k*Math.PI*1.22)*Math.Sin(k*Math.PI);
        Grow.ScaleX=.068+.932*k+rebound;
        Grow.ScaleY=.32+.68*LyricMotion.Ease((t-.77)/.305)+.09*Math.Sin(k*Math.PI);
        Lean.Angle=motion.Tilt*180/Math.PI*direction;
        Slide.X=hinge.X;Slide.Y=hinge.Y;
        Plate.Opacity=LyricMotion.Ease((t-.765)/.145);
        Plate.IsHitTestVisible=t>=1.15;
        Wire.Frame(t,mount,hinge,direction);
    }
}
