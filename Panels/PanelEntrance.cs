namespace TideDock.Panels;

// One distance and timing curve for dock panels and the two native shell surfaces.
public static class PanelEntrance {
    public const int DurationMs=210;
    public static bool Enabled(bool motion)=>motion && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    public static double Remaining(double elapsedMs){
        double t=Math.Clamp(1-elapsedMs/DurationMs,0,1);
        return t*t*t;
    }
    public static int Offset(double scale,double elapsedMs)=>(int)Math.Round(20*scale*Remaining(elapsedMs));

    // The playhead is measured in milliseconds along the *opening* curve.
    // Change direction at the last painted frame, not at an endpoint.
    public sealed class Slide {
        long start;
        double from;
        public bool Closing {get;private set;}
        public double Position {get;private set;}
        public bool Finished=>Closing?Position<=0:Position>=DurationMs;
        public double Opacity=>1-.58*Remaining(Position);
        public int Pixels(double scale)=>Offset(scale,Position);
        public void Play(bool closing,bool resume=false){
            Closing=closing;
            if(!resume)Position=closing?DurationMs:0;
            from=Position;start=Stopwatch.GetTimestamp();
        }
        public void Advance(){
            var dt=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Position=Math.Clamp(from+(Closing?-dt:dt),0,DurationMs);
        }
    }
}

public sealed partial class DesktopPanel {
    public bool MotionEnabled {get;set;}=true;
    int enterX,enterY,enterOffset;
    double enterScale;
    readonly PanelEntrance.Slide slide=new();
    bool entering;
    public bool IsDismissing=>entering && slide.Closing;

    void StartEntrance(int x,int y,double dpi,bool closing=false){
        enterX=x;enterY=y;enterScale=dpi;
        slide.Play(closing,entering);
        if(entering)return;
        entering=true;
        CompositionTarget.Rendering+=EnterFrame;
    }
    public void Dismiss(){
        if(dead || !IsVisible || IsDismissing)return;
        ClosePower(false);
        ++placement;
        if(!PanelEntrance.Enabled(MotionEnabled) || WindowState!=WindowState.Normal ||
           !GetWindowRect(handle,out var actual)){Hide();return;}
        // Dragging may have changed both position and DPI since Present.
        StartEntrance(actual.L,actual.T-enterOffset,VisualTreeHelper.GetDpi(this).DpiScaleX,true);
        if(slide.Finished)Hide();
    }
    void EnterFrame(object? sender,EventArgs args){
        if(!entering)return;
        if(dead || !IsVisible || WindowState!=WindowState.Normal){StopEntrance();return;}
        slide.Advance();
        if(slide.Finished || !MotionEnabled){
            if(slide.Closing)Hide();else StopEntrance(true);
            return;
        }
        stage.Opacity=slide.Opacity;
        SetEntranceOffset(slide.Pixels(enterScale));
    }
    void SetEntranceOffset(int dy){
        if(dy==enterOffset)return;
        enterOffset=dy;
        // Move the real input window and its glass siblings together. No scaling
        // of the text, resampling the backdrop or replaying a bitmap of the panel.
        SetWindowPos(handle,0,enterX,enterY+dy,0,0,0x15);
        LayoutGlass();
    }
    void StopEntrance(bool settle=false){
        if(entering){
            CompositionTarget.Rendering-=EnterFrame;
            entering=false;
            if(settle && !dead && IsVisible)SetEntranceOffset(0);
        }
        enterOffset=0;
        stage.Opacity=1;
    }
}
