using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Native;
using static TideDock.Space.OrbitPlan;
using Forms=System.Windows.Forms;

namespace TideDock.Space;

internal sealed partial class FolderOrbit {
    // A little extra hit area, including the clipped half and the "+" button.
    // 1/255 alpha keeps this area hittable on a Win32 layered window.
    readonly System.Windows.Shapes.Ellipse gripPad=new(){
        Width=2*(Core+22),Height=2*(Core+22),Cursor=Cursors.SizeAll,
        Fill=new SolidColorBrush(Color.FromArgb(1,255,255,255))
    };
    readonly System.Windows.Shapes.Path gripRim=new(){IsHitTestVisible=false,StrokeThickness=.8};
    readonly RectangleGeometry travelClip=new();
    readonly DispatcherTimer releaseWatch=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(12)};
    (int X,int Y)? releasedAt;
    (int X,int Y) origin,lastPoint,landFrom,landTo;
    (nint Surface,int Half,int L,int T,int R,int B) glassBounds;
    long lastMove,landStart;
    bool queued,landing,landOnRelease,swipe,wasPlus,wasHub;
    int segment;
    Desk startDisplay;
    (int X,int Y) startCenter;
    internal bool Moving=>drag||landing;
    bool HoverAllowed=>!Moving&&!inTransfer&&!inDialog&&!animating&&releasedAt==null;
    bool Gliding=>dock==Side.Free&&(drag&&dragged||landing);
    [DllImport("TideGlass.dll")]static extern int GlassOrbitBounds(nint pane,int l,int t,int r,int b);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")]static extern bool GetPhysicalCursorPos(out System.Drawing.Point point);
    static System.Drawing.Point Pointer()=>GetPhysicalCursorPos(out var point)?point:Forms.Cursor.Position;
    bool LimitGlass(int half){
        int l=0,t=0,r=0,b=0;
        if(Gliding){
            l=Math.Max(0,display.X+half-centerX);t=Math.Max(0,display.Top+half-centerY);
            r=Math.Max(0,centerX+half-display.Right);b=Math.Max(0,centerY+half-display.Bottom);
        }
        var key=(disc.Surface,half,l,t,r,b);
        if(glassBounds==key)return true;
        try{
            if(GlassOrbitBounds(disc.Surface,l,t,r,b)<0)return false;
            glassBounds=key;return true;
        }catch(EntryPointNotFoundException){return (l|t|r|b)==0;}
    }
    void WireGrab(Border plus){
        PreviewMouseLeftButtonDown+=(_,e)=>{
            if(dead||drag||inDialog||inTransfer||e.Handled)return;
            int idx=shapes.FindIndex(s=>s.Wedge.IsMouseOver);
            if(!hub.IsMouseOver&&!gripPad.IsMouseOver&&idx<0)return;
            var p=Pointer();
            bool create=plus.IsMouseOver,manage=hub.IsMouseOver;
            // Capture the stable window, never a slice or a control that will
            // be moved/rebuilt when crossing the dock or a DPI boundary.
            if(!Mouse.Capture(this,CaptureMode.Element))return;
            e.Handled=true;
            BeginGrab(p.X,p.Y,idx,create,manage);
        };
        PreviewMouseMove+=(_,e)=>{
            if(dead)return;
            if(!drag&&releasedAt==null)return;
            var p=Pointer();
            if(!drag){
                if(e.LeftButton==MouseButtonState.Released)ResumeHover(p.X,p.Y);
                return;
            }
            if(!IsMouseCaptured)return; // only the loss watchdog owns a revoked capture
            e.Handled=true;
            if(e.LeftButton==MouseButtonState.Pressed)TrackGrab(p.X,p.Y);
            else releaseWatch.Start(); // let the matching button-up deliver a real click
        };
        PreviewMouseLeftButtonUp+=(_,e)=>{
            if(!drag)return;
            e.Handled=true;
            var p=Pointer();
            FinishGrab(p.X,p.Y,true);
        };
        LostMouseCapture+=(_,e)=>{
            if(drag&&!dead&&e.OriginalSource==this)releaseWatch.Start();
        };
        // Only armed if Windows revoked capture (e.g. a DPI/activation
        // transition). Never steal capture back from a dialog or another app.
        releaseWatch.Tick+=(_,_)=>{
            if(!drag||dead){releaseWatch.Stop();return;}
            var p=Pointer();
            if(GetAsyncKeyState(Forms.SystemInformation.MouseButtonsSwapped?2:1)<0)TrackGrab(p.X,p.Y);
            else FinishGrab(p.X,p.Y,false);
        };
    }
    void BeginGrab(int x,int y,int index,bool create,bool manage){
        EndLanding();
        drag=true;dragged=swipe=false;
        origin=lastPoint=(x,y);startCenter=(centerX,centerY);startDisplay=display;
        pressedX=x-centerX;pressedY=y-centerY;
        segment=index;wasPlus=create;wasHub=manage;
        swipeStart=null;releasedAt=null;folderTicks=fileTicks=0;
        StopMotion();delay.Stop();leave.Stop();next=-1;
        if(active!=null)Fold();else Highlight(-1,true);
        ToolTipService.SetIsEnabled(hub,false);
        sectors.IsHitTestVisible=false;
    }
    void TrackGrab(int x,int y){
        if(!drag||dead)return;
        lastPoint=(x,y);
        int dx=x-origin.X,dy=y-origin.Y;
        if(!dragged){
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))<startDisplay.Px(segment>=0?6:3))return;
            dragged=true;
            // Tangential swipes still page an overflowing ring. A pull from
            // the centre or along the radius can never switch to a swipe.
            swipe=segment>=0&&all.Length>Capacity(dock)&&
                Math.Abs((double)dx*pressedY-(double)dy*pressedX)>1.3*Math.Abs((double)dx*pressedX+(double)dy*pressedY);
            if(!swipe){Cursor=Cursors.SizeAll;ForceCursor=true;}
        }
        if(swipe)return;
        if(Stopwatch.GetElapsedTime(lastMove).TotalMilliseconds>=4)MoveNow();
        else if(!queued){queued=true;CompositionTarget.Rendering+=DragFrame;}
    }
    void DragFrame(object? s,EventArgs e)=>MoveNow();
    void Unqueue(){
        if(queued){queued=false;CompositionTarget.Rendering-=DragFrame;}
    }
    void MoveNow(){
        Unqueue();
        if(!drag||dead||!dragged||swipe)return;
        lastMove=Stopwatch.GetTimestamp();
        var (x,y)=lastPoint;
        var d=host.At(x,y);
        int px=x-pressedX,py=y-pressedY;
        // Let the cursor touch the edge even if the original grab was off-centre.
        if(x-d.X<3)px=d.X;else if(d.Right-x<=3)px=d.Right-1;
        if(y-d.Top<3)py=d.Top;else if(d.Bottom-y<=3)py=d.Bottom-1;
        Place(d,px,py,true);
    }
    void ReleaseGrab(){
        drag=false;Unqueue();releaseWatch.Stop();
        ForceCursor=false;Cursor=null;
        sectors.IsHitTestVisible=true;ToolTipService.SetIsEnabled(hub,true);
        if(IsMouseCaptured)ReleaseMouseCapture();
    }
    void FinishGrab(int x,int y,bool clicked){
        if(!drag)return;
        if(lastPoint!=(x,y))TrackGrab(x,y);
        if(queued)MoveNow();
        int dx=x-origin.X,dy=y-origin.Y;
        if(dragged||!clicked)releasedAt=(x,y);
        ReleaseGrab();
        if(dead)return;
        if(swipe){
            int d=Math.Abs(dx)>Math.Abs(dy)?dx:dy;
            if(Math.Abs(d)>=startDisplay.Px(20))Slide(false,-Math.Sign(d));
        }else if(dragged){
            landOnRelease=true;
            try{Settle();}finally{landOnRelease=false;}
        }else if(clicked){
            if(wasPlus)Menu(true);
            else if(wasHub)host.RingSettings();
            else if(segment>=0&&segment<bank.Length)host.Files(bank[segment].Folder);
        }
    }
    void CancelGrab(){
        EndLanding();
        if(!drag)return;
        releasedAt=lastPoint;ReleaseGrab();
        if(!dead){snap=Side.Free;Place(startDisplay,startCenter.X,startCenter.Y);}
    }
    void ResumeHover(int x,int y){
        if(Moving||releasedAt is not {} p||
            Math.Max(Math.Abs(x-p.X),Math.Abs(y-p.Y))<display.Px(5))return;
        releasedAt=null;
        int i=shapes.FindIndex(s=>s.Wedge.IsMouseOver);
        if(i>=0)Hover(i);
    }
    void BeginLanding(int x,int y){
        EndLanding();
        landStart=Stopwatch.GetTimestamp();landFrom=(centerX,centerY);landTo=(x,y);
        landing=true;CompositionTarget.Rendering+=LandFrame;
    }
    void LandFrame(object? sender,EventArgs e){
        if(dead){EndLanding();return;}
        var look=host.Model.Look;
        double t=Stopwatch.GetElapsedTime(landStart).TotalMilliseconds/Math.Clamp(look.Duration*.8,110,195);
        double rem=Math.Pow(Math.Max(0,1-t),look.Power);
        centerX=landTo.X+(int)Math.Round((landFrom.X-landTo.X)*rem);
        centerY=landTo.Y+(int)Math.Round((landFrom.Y-landTo.Y)*rem);
        if(t>=1||!Motion){centerX=landTo.X;centerY=landTo.Y;EndLanding();if(!gpuActive)Tone();}
        Position();Disc();
    }
    void EndLanding(){
        if(!landing)return;
        landing=false;CompositionTarget.Rendering-=LandFrame;
    }
}
