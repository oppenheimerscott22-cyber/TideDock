using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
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
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")]static extern nint GetAncestor(nint h,uint flags);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    internal Rect[] Cells=[];
    HwndSource? front;
    readonly DrawingVisual highlight=new();
    nint thumb;
    Rect cell=Rect.Empty;
    long stamp;
    double amount;
    bool running,dead;
    Rect Hover(){
        if(!GetCursorPos(out var p)||p.X<box.Left||p.X>=box.Right||p.Y<box.Top||p.Y>=box.Bottom ||
           GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0||GetAncestor(WindowFromPoint(p),2)!=tray)return Rect.Empty;
        foreach(var r in Cells)if(r.Contains(p.X-box.Left,p.Y-box.Top))return r;
        return Rect.Empty;
    }
    internal void Poll(){
        if(dead||running)return;
        var hit=Hover();
        if(hit==cell)return;
        running=true;stamp=Environment.TickCount64-12;
        CompositionTarget.Rendering+=Draw;
    }
    void Stop(){CompositionTarget.Rendering-=Draw;running=false;}
    void Draw(object? sender,EventArgs args){
        try{
            if(dead||!IsWindowVisible(tray)){Dispose();return;}
            var hit=Hover();
            var cfg=style();
            bool active=!hit.IsEmpty && (cfg.Focus||cfg.Lens);
            if(active && hit!=cell){cell=hit;amount=0;}
            long now=Environment.TickCount64;
            double step=SystemParameters.ClientAreaAnimation?1-Math.Exp(-Math.Clamp(now-stamp,1,50)*.024):1;
            stamp=now;
            amount+=((active?1:0)-amount)*step;
            if(!active && amount<.01){
                Stop();cell=Rect.Empty;amount=0;
                if(front!=null)ShowWindow(front.Handle,SW_HIDE);
                return;
            }
            if(active && amount>.99){amount=1;Stop();}
            if(front==null){
                front=new HwndSource(new HwndSourceParameters("TideDock · Tray focus",box.Right-box.Left,box.Bottom-box.Top){
                    WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x080000A8,
                    PositionX=box.Left,PositionY=box.Top,UsesPerPixelOpacity=true
                }){RootVisual=highlight,SizeToContent=SizeToContent.Manual};
                front.CompositionTarget.BackgroundColor=Colors.Transparent;
                if(DwmRegisterThumbnail(front.Handle,tray,out thumb)!=0)thumb=0;
            }
            double x=cell.Left+cell.Width/2,y=cell.Top+cell.Height/2;
            var pitch=cell.Width/dpi;
            using(var dc=highlight.RenderOpen()){
                dc.PushTransform(new MatrixTransform(front.CompositionTarget.TransformFromDevice));
                dc.PushTransform(new ScaleTransform(dpi,dpi));
                if(cfg.Focus)TideBar.DrawFocus(dc,x/dpi,y/dpi,pitch,amount,pitch/55);
                dc.Pop();dc.Pop();
            }
            if(thumb!=0){
                var lens=TideBar.LensAt(0,amount);
                // Limit the source to the icon plus a small safety margin so its
                // background never cuts through the top of the focus stroke.
                double half=cell.Width*.238;
                double size=half*(1+(lens.Zoom-1)*cfg.Zoom/20);
                double lift=Math.Max(lens.Rise*cell.Width/55,size-cell.Width*.37);
                static RECT Area(double x,double y,double r)=>new(){
                    Left=(int)Math.Round(x-r),Top=(int)Math.Round(y-r),
                    Right=(int)Math.Round(x+r),Bottom=(int)Math.Round(y+r)};
                var props=new Thumb{Flags=15,Source=Area(x,y,half),Destination=Area(x,y+lift,size),
                    Visible=cfg.Lens?1:0,Opacity=255};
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
