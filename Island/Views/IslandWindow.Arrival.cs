using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AI_Island.Services;
using TideDock.Views;

namespace AI_Island.Views;

public partial class IslandWindow {
    bool _awaitingArrival,_pairedArrival,_coldArrival;
    long _arrivalCue,_queuedCue;
    int _arrivalFirst,_arrivalFrames;
    DispatcherTimer? _arrivalLimit;
    readonly RectangleGeometry _arrivalMask=new();
    readonly TranslateTransform _textLift=new(),_railLift=new();
    bool InArrival=>_awaitingArrival || _arrivalCue!=0;
    internal bool WaitingForEntrance=>_coldArrival && InArrival;
    static bool AllowArrival=>DockArrival.Allowed(true,SystemParameters.ClientAreaAnimation,SystemParameters.HighContrast);

    // Prime before Show. The full-size island must not flash while the two
    // processes are loading. Its glass, clock and original split layout warm up normally.
    internal void PrepareArrival(bool paired){
        if(!AllowArrival || _glassClosed)return;
        _pairedArrival=paired;
        _coldArrival=_awaitingArrival=true;
        ShowActivated=false;
        Root.Opacity=0;
    }
    void ArrivalLoaded(){
        if(!_awaitingArrival)return;
        if(_queuedCue!=0 || !_pairedArrival){
            ReceiveArrival(_queuedCue!=0?_queuedCue:Stopwatch.GetTimestamp(),true);
            return;
        }
        // No dependency on Explorer readiness or the other process staying alive.
        _arrivalLimit=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(2200)};
        _arrivalLimit.Tick+=ArrivalTimeout;
        _arrivalLimit.Start();
    }
    void ArrivalTimeout(object? sender,EventArgs e){
        StopWait();
        if(_awaitingArrival)ReceiveArrival(Stopwatch.GetTimestamp(),true);
    }
    void StopWait(){
        if(_arrivalLimit==null)return;
        _arrivalLimit.Stop();_arrivalLimit.Tick-=ArrivalTimeout;_arrivalLimit=null;
    }
    internal void ReceiveArrival(long cue,bool startup){
        if(startup && !_awaitingArrival)return; // A late boot cue cannot replay the island.
        if(cue<=0){EndArrival(false);return;}
        if(!IsLoaded){
            if(startup)_queuedCue=cue;
            return;
        }
        if(!startup && InArrival)return;
        if(!AllowArrival || _glassClosed || _fsHidden || !IsVisible || SystemUiTracker.IsFullscreen ||
           MsgPopupWindow.Locked || AdjustingPosition || (!startup && (PopupPageWindow.IsOpen || MsgPopupWindow.Showing))){
            EndArrival(false);return;
        }
        StopWait();
        _awaitingArrival=false;
        _arrivalCue=cue;_arrivalFrames=0;
        _arrivalFirst=(int)Math.Clamp(Stopwatch.GetElapsedTime(cue).TotalMilliseconds,0,60000);
        if(_arrivalFirst>=DockArrival.Duration){EndArrival(true);return;}
        TextRow.RenderTransform=_textLift;
        RailReveal.RenderTransform=_railLift;
        DrawArrival(_arrivalFirst);
        Root.Opacity=1;
        CompositionTarget.Rendering+=ArrivalFrame;
    }
    void ArrivalFrame(object? sender,EventArgs e){
        if(_arrivalCue==0)return;
        double ms=Stopwatch.GetElapsedTime(_arrivalCue).TotalMilliseconds;
        if(!AllowArrival || !IsVisible || _glassClosed || _fsHidden || SystemUiTracker.IsFullscreen){
            EndArrival(false);return;
        }
        _arrivalFrames++;
        if(ms>=DockArrival.Duration){EndArrival(true);return;}
        DrawArrival(Math.Max(0,ms));
    }

    internal static Rect TopShell(double ms,double width){
        var r=DockArrival.Shell(ms,width,44);
        return new Rect(r.X,Math.Max(0,44-r.Bottom),r.Width,r.Height);
    }
    void DrawArrival(double ms){
        // The window's coordinates and Card.Child.Clip (liquid split seams) stay
        // under the control of the usual layout code, including live agent changes.
        if(ms<480){
            var r=TopShell(ms,Card.Width);
            _arrivalMask.Rect=r;
            _arrivalMask.RadiusX=_arrivalMask.RadiusY=r.Height*.5;
            ArrivalFace.Clip=_arrivalMask;
            ArrivalLip.Data=_arrivalMask;ArrivalLip.Visibility=Visibility.Visible;
            GlassRim.Opacity=0;
        }else ClearAperture();
        var text=DockArrival.Icon(ms,.43);
        var rail=DockArrival.Icon(ms,.88);
        TextRow.Opacity=text.Opacity;_textLift.Y=-text.Offset*.62;
        RailReveal.Opacity=rail.Opacity;_railLift.Y=-rail.Offset*.62;
        FlowLane.Opacity=DockArrival.Tray(ms);
    }
    void ClearAperture(){
        if(ArrivalFace.Clip==null)return;
        ArrivalFace.Clip=null;
        ArrivalLip.Data=null;ArrivalLip.Visibility=Visibility.Collapsed;
        GlassRim.Opacity=1;
    }
    void EndArrival(bool report){
        if(!InArrival)return;
        StopWait();
        CompositionTarget.Rendering-=ArrivalFrame;
        long cue=_arrivalCue;
        bool restoreMedia=_coldArrival;
        _arrivalCue=_queuedCue=0;
        _coldArrival=_awaitingArrival=false;
        ClearAperture();
        TextRow.RenderTransform=null;RailReveal.RenderTransform=null;
        Root.Opacity=TextRow.Opacity=RailReveal.Opacity=FlowLane.Opacity=1;
        if(report && cue>0)
            SuiteLink.ArrivalDone(cue,_arrivalFirst,_arrivalFrames,(int)Stopwatch.GetElapsedTime(cue).TotalMilliseconds);
        if(restoreMedia && !_glassClosed && !_fsHidden && IsLoaded && IsVisible){
            SyncRecord();
            LyricConductor.Surfaces();
            LyricConductor.ClaimDuringNotice();
            MsgPopupWindow.Pump();
        }
    }
}
