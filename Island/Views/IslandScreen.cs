using System.Windows;
using System.Windows.Interop;
using AI_Island.Native;

namespace AI_Island.Views;

// Centre X and top Y are fractions of the primary panel, not of the changing
// work area or of the current number of capsules. Only Fit clamps for display.
internal readonly record struct IslandAnchor(double CenterX,double TopY){
    internal static IslandAnchor Default=>new(.5,19d/1440);
    internal bool Valid=>CenterX is >=0 and <=1 && TopY is >=0 and <=1;
}

// Window bounds are physical pixels on the current primary. Only the WPF
// visuals, user preferences and the explicit DIP conversion below use DIPs.
internal readonly record struct IslandScreen(int Left,int Top,int Right,int Bottom,int PanelWidth,int PanelHeight,uint Dpi){
    internal static void OwnSurface(Window window){
        // Keep Windows from filling the transparent part of a rounded HWND
        // with a second, rectangular system backdrop. Only our own HWNDs.
        window.SourceInitialized+=(_,_)=>{
            int none=1;
            Win32.DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,38,ref none,sizeof(int));
        };
    }
    internal static IslandScreen Primary(){
        var (r,dpi)=Win32.PrimaryWorkArea();
        return new(r.Left,r.Top,r.Right,r.Bottom,Win32.GetSystemMetrics(0),Win32.GetSystemMetrics(1),dpi);
    }
    internal double Scale=>Math.Max(1,Dpi/96d);
    internal int Pixels(double dips)=>(int)Math.Round(dips*Scale,MidpointRounding.AwayFromZero);
    internal double Width=>(Right-Left)/Scale;
    internal double Height=>(Bottom-Top)/Scale;
    internal string Profile=>$"{PanelWidth}x{PanelHeight}-{Dpi}";
    internal bool Portrait=>PanelHeight>PanelWidth;
    internal bool AcceptLegacy(double center)=>!Portrait && center>=Left/Scale && center<=Right/Scale;
    internal Rect DipArea=>new(Left/Scale,Top/Scale,Width,Height);
    internal Win32.RECT Fit(int center,int y,double width,double height,int gutter=0){
        int w=Math.Clamp(Pixels(width),1,Math.Max(1,Right-Left));
        int h=Math.Clamp(Pixels(height),1,Math.Max(1,Bottom-Top));
        int gx=Math.Max(0,Math.Min(gutter,(Right-Left-w)/2));
        int gy=Math.Max(0,Math.Min(gutter,(Bottom-Top-h)/2));
        int x=Math.Clamp(center-w/2,Left+gx,Math.Max(Left+gx,Right-gx-w));
        y=Math.Clamp(y,Top+gy,Math.Max(Top+gy,Bottom-gy-h));
        return new Win32.RECT{Left=x,Top=y,Right=x+w,Bottom=y+h};
    }
    internal IslandAnchor Fraction(double centerPx,double topPx)=>new(
        Math.Clamp(centerPx/Math.Max(1,PanelWidth),0,1),Math.Clamp(topPx/Math.Max(1,PanelHeight),0,1));
    internal Win32.RECT Host(IslandAnchor anchor,double width,double height){
        if(!anchor.Valid)anchor=IslandAnchor.Default;
        // The origin of the primary panel is always (0,0); work area insets
        // (a reserved taskbar, for instance) must not scale the preference.
        int cx=(int)Math.Round(PanelWidth*anchor.CenterX,MidpointRounding.AwayFromZero);
        int y=(int)Math.Round(PanelHeight*anchor.TopY,MidpointRounding.AwayFromZero);
        return Fit(cx,y,width,height);
    }
    internal Win32.RECT Below(int cx,int top,int bottom,double w,double h){
        int roomDown=Bottom-bottom,roomUp=top-Top;
        int gap=Pixels(10);
        bool above=roomDown<Pixels(h)+gap+Pixels(6) && roomUp>roomDown;
        return Fit(cx,above?top-gap-Pixels(h):bottom+gap,w,h,Pixels(6));
    }
    internal void Position(Window window,Win32.RECT target){
        nint handle=new WindowInteropHelper(window).Handle;
        if(handle==0){
            window.Left=target.Left/Scale;window.Top=target.Top/Scale;
            return;
        }
        // Windows can apply a suggested RECT during WM_DPICHANGED. Recheck
        // after the first placement; do not fight WPF through Left/Top as well.
        for(int pass=0;pass<2;pass++){
            if(Win32.GetWindowRect(handle,out var now) && now.Equals(target))return;
            if(!Win32.SetWindowPos(handle,0,target.Left,target.Top,target.Right-target.Left,target.Bottom-target.Top,
                Win32.SWP_NOACTIVATE|Win32.SWP_NOZORDER))break;
        }
    }
}
