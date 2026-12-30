using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AI_Island.Native;

namespace AI_Island.Views;

public partial class MsgPopupWindow
{
    readonly LyricMotion motion=new();
    readonly bool animate=SystemParameters.ClientAreaAnimation;
    Point mount,hinge,press,offset;
    long stamp,lastPull,noticeStarted;
    bool drawing,landed,started,fromLyric;
    Win32.RECT? viewport;
    double maxDrop;

    static System.Windows.Threading.DispatcherTimer? monitor;
    static bool wasPressed;
    static long monitorAt;
    static void MonitorStack(){
        if(monitor==null){
            monitor=new(){Interval=TimeSpan.FromMilliseconds(20)};
            monitor.Tick+=(_,_)=>{
                if(current==null && lower==null){monitor.Stop();return;}
                bool before=wasPressed;
                wasPressed=PopupPageWindow.PointerDown();
                if(current is not {closing:false,IsVisible:true} active || Quiet)return;
                if(!before && wasPressed && !active.IsMouseCaptureWithin && active.IsHitTestVisible &&
                   PopupPageWindow.OutsideBranch(new WindowInteropHelper(active).Handle))active.OutsideStack();
                if(current is not {closing:false} || Environment.TickCount64<monitorAt)return;
                monitorAt=Environment.TickCount64+125;
                current.Acknowledge();lower?.Acknowledge();
                AdmitPriority();
                LyricConductor.ClaimDuringNotice();AI_Island.Services.IslandMedia.NoticeScan();
            };
        }
        if(!monitor.IsEnabled){wasPressed=PopupPageWindow.PointerDown();monitorAt=0;monitor.Start();}
    }
    void SetupPendant(){
        Wire.Gold = true;
        Loaded+=(_,_)=>{if(current==this || lower==this)MonitorStack();};
        // Buttons retain their own capture. Only a deliberate pull on the card
        // starts a swing; a tap still opens the original notification.
        Card.MouseLeftButtonDown+=(_,e)=>{
            if(TxtTime.IsMouseOver)return;
            if(closing || !Card.IsHitTestVisible || !Card.CaptureMouse())return;
            press=e.GetPosition(this);offset=new(press.X-hinge.X,press.Y-hinge.Y);
            pressedAt=Environment.TickCount64;
            timer.Stop();e.Handled=true;
        };
        Card.MouseMove+=Pull;
        Card.PreviewMouseLeftButtonUp+=(_,e)=>{
            if(!Card.IsMouseCaptured)return;
            var drag=e.GetPosition(this)-press;
            bool flick=motion.Held && Swipe(drag,Environment.TickCount64-pressedAt);
            if(motion.Held || !new Rect(Card.RenderSize).Contains(e.GetPosition(Card)))e.Handled=true;
            Card.ReleaseMouseCapture();
            if(flick)Fling(drag.X);
        };
        Card.LostMouseCapture+=(_,_)=>{
            if(motion.Held){motion.Release();Wake();}
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)Rest();};
    }
    void Pull(object sender,MouseEventArgs e){
        if(!Card.IsMouseCaptured || closing)return;
        if(e.LeftButton!=MouseButtonState.Pressed){Card.ReleaseMouseCapture();return;}
        Point p=e.GetPosition(this);
        if(!motion.Held){
            if((p-press).Length<5)return;
            motion.Grab();Rest();CloseTips();lastPull=Stopwatch.GetTimestamp();
            PopupGlass.Detached(this);
        }
        long now=Stopwatch.GetTimestamp();
        motion.Pull(p.X-offset.X-mount.X,(p.Y-offset.Y-mount.Y)*direction,
            Stopwatch.GetElapsedTime(lastPull,now).TotalSeconds);
        lastPull=now;PaintPendant();e.Handled=true;
    }
    nint NoActivate(nint hwnd,int msg,nint w,nint l,ref bool handled){
        if(msg==0x21){handled=true;return 3;}
        if(msg==0x84 && !Card.IsMouseCaptured){
            var point=Card.PointFromScreen(new((short)(long)l,(short)((long)l>>16)));
            if(!Card.IsHitTestVisible || !new Rect(Card.RenderSize).Contains(point)){
                handled=true;return -1; // gold links never intercept music controls
            }
        }
        return 0;
    }

    internal static void LyricMoved(){
        if(current is {closing:false,IsVisible:true} win)win.ArrangeAtIsland();
    }
    void ArrangeAtIsland(){
        if(this==lower && current is {} parent){HangFrom(parent);return;}
        if(island==null || !Win32.GetWindowRect(new WindowInteropHelper(island).Handle,out var r))return;
        var area=IslandScreen.Primary();
        int x=island.MainCenter(r,area);
        bool attached=island.PendantAnchor(out var edge,out var halfSpan,out int sign);
        int y;
        if(attached){
            x=(int)Math.Round(edge.X);y=(int)Math.Round(edge.Y);
        }else{
            var p=Place(x,r.Top,r.Bottom,area.Left,area.Right,area.Top,area.Bottom,area.Pixels(396),area.Pixels(212));
            sign=p.Above?-1:1;
            y=sign>0?r.Bottom:r.Top;
            halfSpan=new(area.Pixels(island.MainClaspOffset),0);
        }
        PositionPendant(area,x,y,sign,attached,halfSpan/area.Scale);
    }
    void PositionPendant(IslandScreen area,int x,int y,int sign,bool attached,Vector halfSpan){
        Width=Math.Min(area.Width,684);
        Height=Math.Min(area.Height,382);
        int inset=area.Pixels(94);
        // Keep the anchor in a stable viewport throughout a lyric swing. No
        // need to move a native window every frame for a few pixels of motion.
        var box=area.Fit(x,sign>0?y-inset:y+inset-area.Pixels(Height),Width,Height);
        if(viewport is {} old && old.Right-old.Left==box.Right-box.Left &&
            old.Bottom-old.Top==box.Bottom-box.Top && direction==sign && attached==fromLyric &&
            x>=old.Left+area.Pixels(222) && x<=old.Right-area.Pixels(222) &&
            (sign>0?y-old.Top:old.Bottom-y) is var gap && gap>=area.Pixels(64) && gap<=area.Pixels(140))
            box=old;
        if(viewport is not {} last || !last.Equals(box)){
            viewport=box;
            area.Position(this,box);
        }
        fromLyric=attached;direction=sign;
        Wire.HalfSpan=halfSpan;
        mount=new((x-box.Left)/area.Scale,(y-box.Top)/area.Scale-sign*1.5);
        Card.Margin=default;
        Card.HorizontalAlignment=HorizontalAlignment.Left;
        Card.VerticalAlignment=VerticalAlignment.Top;
        Card.Width=Math.Max(1,Math.Min(372,Width-24));Card.Height=96;
        Card.RenderTransformOrigin=new(.5,sign>0?0:1);
        maxDrop=Math.Max(6,(sign>0?Height-mount.Y:mount.Y)-Card.Height-13);
        PaintPendant();
    }

    void Animate(){
        noticeStarted=Environment.TickCount64;
        started=true;motion.Start(animate);Opacity=1;
        PaintPendant();Wake();
    }
    void Wake(){
        if(drawing || !IsVisible || motion.Held)return;
        if(!animate){motion.Start(false);PaintPendant();return;}
        stamp=Stopwatch.GetTimestamp();drawing=true;
        CompositionTarget.Rendering+=Frame;
    }
    void Rest(){
        if(!drawing)return;
        CompositionTarget.Rendering-=Frame;drawing=false;
    }
    void Frame(object? sender,EventArgs args){
        if(!IsVisible){Rest();return;}
        long now=Stopwatch.GetTimestamp();
        // A late silver pendant can still win while the initial gold droplet
        // is gathering. Never interrupt a readable/interactive message.
        if(this==current && !closing && !landed && motion.Age<.8 && Environment.TickCount64-noticeStarted<1700 && island?.PendantArriving==true){
            if(motion.Age>0){motion.Start(true);PaintPendant();}
            stamp=now;return;
        }
        if(this==current && !closing && !fromLyric && island!=null && island.PendantAnchor(out _,out _,out _))ArrangeAtIsland();
        motion.Advance(Stopwatch.GetElapsedTime(stamp,now).TotalSeconds);
        stamp=now;PaintPendant();
        if(!motion.Moving){
            Rest();
            if(closing)Close();
        }
    }
    void PaintPendant(){
        if(!started || viewport==null)return;
        double guard=Math.Min(Width*.5,Card.Width*.5+23);
        double x=Math.Clamp(mount.X+motion.Tip().X,guard,Width-guard);
        var dpi=VisualTreeHelper.GetDpi(this);
        var pose=motion.Pose(mount,x,direction,1,dpi);
        hinge=pose.Hinge;
        // Even with both pendants being pulled, keep the junction below
        // the lower of the two clasps (above the higher one if inverted).
        double drop=Math.Clamp((hinge.Y-mount.Y)*direction,Math.Min(maxDrop,Math.Abs(Wire.HalfSpan.Y)+8),maxDrop);
        hinge.Y=mount.Y+drop*direction;
        Scale.ScaleX=pose.ScaleX;Scale.ScaleY=pose.ScaleY;Lean.Angle=pose.Lean;
        double left=hinge.X-Card.Width*.5,top=hinge.Y-(direction<0?Card.Height:0);
        if(!motion.Moving){
            left=Math.Round(left*dpi.DpiScaleX)/dpi.DpiScaleX;
            top=Math.Round(top*dpi.DpiScaleY)/dpi.DpiScaleY;
        }
        Slide.X=left;Slide.Y=top;
        Card.Opacity=pose.Opacity;Card.IsHitTestVisible=!closing && pose.Interactive;
        Wire.Frame(motion.Age,mount,hinge,direction);
        if(this==current && lower is {closing:false} child)child.HangFrom(this);
        if(!closing && !landed && pose.Interactive){
            landed=true;landedAt=shownAt=Environment.TickCount64;
            if(item.Kind=="accounts")GuideLanded();
            ScheduleStack();
            if(item.Kind is "toast" or "im" && IsVisible)SuiteLink.ToastShown();
            if(this==current && queue.Count>0)Dispatcher.InvokeAsync(Pump,System.Windows.Threading.DispatcherPriority.Background);
        }
    }
    public void Retract(){
        if(closing)return;
        closing=true;timer.Stop();CloseTips();Card.IsHitTestVisible=false;
        if(this==current)lower?.timer.Stop();
        if(Card.IsMouseCaptured)Card.ReleaseMouseCapture();
        if(!animate || !IsVisible || motion.Age<=0){Close();return;}
        motion.Recall();
        Wake();
    }
    internal static void PlayerOpened(){
        if(current is not {closing:false} w)return;
        var child=lower;
        child?.InterruptForPlayer();
        w.InterruptForPlayer();
    }
    void InterruptForPlayer(){
        if(closing || (item.Kind=="media" && !item.AutomaticSong))return;
        // Ignore repeated probes during the same handover, not a genuine
        // later player launch while this card is already being read.
        if(item.Resumed && (!landed || Environment.TickCount64-landedAt<2000))return;
        PreserveUnread();
        Crumble();
    }
    void Crumble(){
        closing=true;timer.Stop();Rest();CloseTips();
        if(Card.IsMouseCaptured)Card.ReleaseMouseCapture();
        Rest();Card.IsHitTestVisible=false;
        if(!animate || !IsVisible || Card.Opacity<.15 || Content is not System.Windows.Controls.Grid grid){Close();return;}
        try{
            var origin=Card.TranslatePoint(new Point(),grid);
            var layer=new System.Windows.Controls.Canvas{IsHitTestVisible=false,ClipToBounds=true};
            grid.Children.Add(layer);
            var rng=new Random();
            var clock=Stopwatch.StartNew();
            var shards=new List<(System.Windows.Shapes.Polygon tile,RotateTransform turn,TranslateTransform shift,double dx,double dy,double spin,double lag)>();
            double w=Card.Width,h=Card.Height;
            var seeds=Enumerable.Range(0,64).Select(_=>new Point(rng.NextDouble()*w,rng.NextDouble()*h)).ToArray();
            foreach(var p in seeds){
                var rock=new List<Point>();
                double radius=Math.Min(29,h/2);
                for(int j=0;j<32;j++){
                    double u=j*Math.PI/16;
                    rock.Add(new((j<8||j>=24?w-radius:radius)+radius*Math.Cos(u),
                        (j<16?h-radius:radius)+radius*Math.Sin(u)));
                }
                foreach(var q in seeds){
                    if(p==q)continue;
                    var n=q-p;var mid=p+n*.5;
                    var next=new List<Point>();var a=rock[^1];
                    foreach(var b in rock){
                        double da=(a-mid)*n,db=(b-mid)*n;
                        if((da<=0)!=(db<=0))next.Add(a+(b-a)*(da/(da-db)));
                        if(db<=0)next.Add(b);
                        a=b;
                    }
                    rock=next;
                    if(rock.Count<3)break;
                }
                if(rock.Count<3)continue;
                var center=origin+(Vector)p;
                var turn=new RotateTransform(0,center.X,center.Y);
                var shift=new TranslateTransform();
                double dx=(p.X/w-.5)*100+rng.Next(-22,23),dy=rng.Next(78,178),spin=rng.Next(-155,156),lag=rng.NextDouble()*.095;
                int baseGray=rng.Next(38,95);
                for(int j=0;j<rock.Count;j++){
                    var a=origin+(Vector)rock[j];var b=origin+(Vector)rock[(j+1)%rock.Count];
                    var edge=b-a;
                    byte g=(byte)Math.Clamp(baseGray+(edge.X-edge.Y)*44/Math.Max(1,edge.Length),20,175);
                    var tile=new System.Windows.Shapes.Polygon{
                        Points=new(){center,a,b},
                        Fill=new LinearGradientBrush(Color.FromRgb((byte)(g+30),(byte)(g+31),(byte)(g+35)),Color.FromRgb(g,g,(byte)(g+5)),125),
                        RenderTransform=new TransformGroup{Children={turn,shift}}};
                    layer.Children.Add(tile);
                    shards.Add((tile,turn,shift,dx,dy,spin,lag));
                }
            }
            clock.Restart();
            Card.Visibility=Wire.Visibility=Visibility.Hidden;
            void Fall(object? sender,EventArgs e){
                double t=clock.Elapsed.TotalSeconds;
                if(t>.58 || !IsVisible){
                    CompositionTarget.Rendering-=Fall;
                    if(IsVisible)Close();
                    return;
                }
                foreach(var r in shards){
                    double k=Math.Clamp((t-r.lag)/.48,0,1);
                    r.shift.X=k*r.dx;r.shift.Y=k*k*r.dy-22*k;
                    r.turn.Angle=k*r.spin;r.tile.Opacity=1-k*k;
                }
            }
            Closed+=(_,_)=>CompositionTarget.Rendering-=Fall;
            CompositionTarget.Rendering+=Fall;
        }catch{Close();}
    }
}
