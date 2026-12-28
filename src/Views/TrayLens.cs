using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using TideDock.Native;
using static TideDock.Native.Win32;

namespace TideDock.Views;

// Transparent to input; Explorer remains the only owner of icon clicks and tooltips.
internal sealed class TrayLens(nint tray,RECT box,double dpi,Func<(bool Focus,bool Lens,int Zoom)> style):IDisposable {
    [StructLayout(LayoutKind.Sequential,Pack=1)]
    struct Thumb {
        public uint Flags;
        public RECT Destination,Source;
        public byte Opacity;
        public int Visible,ClientOnly;
    }
    [DllImport("dwmapi.dll")]static extern int DwmRegisterThumbnail(nint dst,nint src,out nint t);
    [DllImport("dwmapi.dll")]static extern int DwmUnregisterThumbnail(nint t);
    [DllImport("dwmapi.dll")]static extern int DwmUpdateThumbnailProperties(nint t,ref Thumb p);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")]static extern nint GetAncestor(nint h,uint flags);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    internal Rect[] Cells=[];
    internal TrayGlyphs? Art;
    HwndSource? front;
    readonly DrawingVisual highlight=new();
    nint thumb;
    Rect cell=Rect.Empty,target=Rect.Empty;
    double stamp;
    double amount;
    bool running,dead;
    internal void Poll(Rect hit,POINT p){
        if(dead)return;
        // Use the same cursor sample that installed the hit region. A second
        // sample during animation can land beyond it and flicker on fast moves.
        if(!hit.IsEmpty){
            var cfg=style();
            if((!cfg.Focus && !cfg.Lens) || GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0 ||
               GetAncestor(WindowFromPoint(p),2)!=tray)hit=Rect.Empty;
        }
        target=hit;
        if(running || hit==cell)return;
        running=true;stamp=DockMotionClock.Milliseconds;
        CompositionTarget.Rendering+=Draw;
    }
    // DWM thumbnails require integer RECTs, but our real glyph textures do not.
    internal static Rect SmoothBounds(RECT core,double pitch,double amount,int zoom){
        var lens=TideBar.LensAt(0,amount);
        int side=core.Right-core.Left;
        double extra=side*(lens.Zoom-1)*Math.Clamp(zoom,0,35)/20;
        double top=Math.Clamp(core.Top-extra*.5+lens.Rise*pitch/55,core.Top-extra,core.Top);
        return new Rect(core.Left-extra*.5,top,side+extra,side+extra);
    }
    internal static RECT ZoomBounds(RECT core,double pitch,double amount,int zoom){
        var lens=TideBar.LensAt(0,amount);
        int side=core.Right-core.Left;
        int extra=(int)Math.Round(side*(lens.Zoom-1)*Math.Clamp(zoom,0,35)/20);
        int left=core.Left-extra/2;
        // Lift from the bottom edge. The old icon must never peek out below
        // the magnified one, including between frames at fractional DPI.
        int top=Math.Clamp((int)Math.Round(core.Top-extra*.5+lens.Rise*pitch/55),core.Top-extra,core.Top);
        return new RECT{Left=left,Top=top,Right=left+side+extra,Bottom=top+side+extra};
    }
    void Stop(){CompositionTarget.Rendering-=Draw;running=false;}
    internal void Reset(){
        if(running)Stop();
        cell=target=Rect.Empty;amount=0;
        if(front!=null)ShowWindow(front.Handle,SW_HIDE);
    }
    void Draw(object? sender,EventArgs args){
        try{
            if(dead||!IsWindowVisible(tray)){Dispose();return;}
            var hit=target;
            var cfg=style();
            bool active=!hit.IsEmpty && (cfg.Focus||cfg.Lens);
            if(active && hit!=cell){cell=hit;amount=0;}
            double now=DockMotionClock.Milliseconds;
            double step=SystemParameters.ClientAreaAnimation?DockMotionClock.Step(now-stamp):1;
            stamp=now;
            amount+=((active?1:0)-amount)*step;
            if(!active && amount<.01){
                Reset();
                return;
            }
            if(active && amount>.99){amount=1;Stop();}
            if(front==null){
                front=new HwndSource(new HwndSourceParameters("TideDock · Tray focus",box.Right-box.Left,box.Bottom-box.Top){
                    WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x080000A8,
                    PositionX=box.Left,PositionY=box.Top,UsesPerPixelOpacity=true
                }){RootVisual=highlight,SizeToContent=SizeToContent.Manual};
                front.CompositionTarget.BackgroundColor=Colors.Transparent;
                TideDock.Panels.CapsuleGlass.ClearSystemBackdrop(front.Handle);
                if(DwmRegisterThumbnail(front.Handle,tray,out thumb)!=0)thumb=0;
            }
            double x=cell.Left+cell.Width/2,y=cell.Top+cell.Height/2;
            var pitch=cell.Width/dpi;
            var glyph=Art?.Find(cell);
            using(var dc=highlight.RenderOpen()){
                dc.PushTransform(new MatrixTransform(front.CompositionTarget.TransformFromDevice));
                dc.PushTransform(new ScaleTransform(dpi,dpi));
                if(cfg.Focus)TideBar.DrawFocus(dc,x/dpi,y/dpi,pitch,amount,pitch/55);
                dc.Pop();
                if(cfg.Lens && glyph!=null){
                    dc.DrawImage(glyph,SmoothBounds(TrayGlass.IconCore(cell,dpi),cell.Width,amount,cfg.Zoom));
                }
                dc.Pop();
            }
            if(thumb!=0){
                var core=TrayGlass.IconCore(cell,dpi);
                var props=new Thumb{Flags=15,Source=core,Destination=ZoomBounds(core,cell.Width,amount,cfg.Zoom),
                    Visible=cfg.Lens && glyph==null?1:0,Opacity=255};
                if(DwmUpdateThumbnailProperties(thumb,ref props)!=0){DwmUnregisterThumbnail(thumb);thumb=0;}
            }
            if(!IsWindowVisible(front.Handle))
                SetWindowPos(front.Handle,-1,box.Left,box.Top,box.Right-box.Left,box.Bottom-box.Top,SWP_NOACTIVATE|0x40);
        }catch(Exception ex){App.Log("tray hover "+ex.GetType().Name);Dispose();}
    }
    public void Dispose(){
        if(dead)return;
        dead=true;Stop();
        if(thumb!=0)DwmUnregisterThumbnail(thumb);
        front?.Dispose();front=null;
    }
}
