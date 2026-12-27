using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using TideDock.Views;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// Do not paint the bounding box of an entire Shell host. The notification
// center, calendar and media flyout are distinct panels with clear gaps.
internal sealed class ShellRegions : IDisposable {
    static int busy;
    static string[] Names(int flag)=>flag switch{
        2=>["AcrylicBorder","AppBorder","AccentAppBorder","TaskbarSearchBackground","StartMenuRoot","StartMenuFrame","TopLevelSuggestionsRoot"],
        4=>["NotificationCenterGrid","CalendarCenterGrid","ControlCenterRegion","MediaTransportControlsRegion",
            "NotificationCenter","CalendarCenter","QuickSettings","ToastBackgroundBorder","ToastBackgroundBorder2","JumpListRestyledAcrylic"],
        8=>["ContentGrid","ContentRoot","ContentPresenter"],
        _=>[]
    };
    internal static Rect[] Select(int flag,Rect host,double dpi,Rect[] candidates){
        if(dpi<1 || dpi>4 || host.IsEmpty || host.Width<120 || host.Height<60)return [];
        List<Rect> keep=[];
        foreach(var b in candidates){
            if(b.IsEmpty || b.Width<125*dpi || b.Height<52*dpi || !host.Contains(b) || b.Width*b.Height>10000000)continue;
            if(flag==8){
                if(b.Width<host.Width*.45 || b.Height<host.Height*.48 || b.Top<host.Top+24*dpi)continue;
            }else if(b.Width>1100*dpi || b.Height>1450*dpi || (flag==4 && b.Width>650*dpi))continue;
            if(keep.Any(x=>Rect.Intersect(x,b) is { Width:>0,Height:>0 }))continue;
            keep.Add(b);
            if(flag==8 || keep.Count==4)break;
        }
        // An unidentified or full-monitor host is never a substitute for a panel.
        return keep.ToArray();
    }
    public static Task<Rect[]>? Find(nint hwnd,int flag,Rect host,double scale){
        if(Interlocked.CompareExchange(ref busy,1,0)!=0)return null;
        return Task.Run(()=>{
            try{
                var names=Names(flag);
                var filters=names.Select(id=>(System.Windows.Automation.Condition)new PropertyCondition(AutomationElement.AutomationIdProperty,id));
                var cache=new CacheRequest{TreeScope=TreeScope.Element};
                cache.Add(AutomationElement.BoundingRectangleProperty);cache.Add(AutomationElement.AutomationIdProperty);
                cache.Add(AutomationElement.IsOffscreenProperty);
                using var scope=cache.Activate();
                var root=AutomationElement.FromHandle(hwnd);
                var nodes=root.FindAll(TreeScope.Descendants,new OrCondition(filters.ToArray()));
                var bounds=nodes.Cast<AutomationElement>().Select(n=>n.Cached).Where(n=>!n.IsOffscreen)
                    .OrderBy(n=>Array.IndexOf(names,n.AutomationId)).Select(n=>n.BoundingRectangle).ToArray();
                return Select(flag,host,scale,bounds);
            }catch{return Array.Empty<Rect>();}
            finally{Volatile.Write(ref busy,0);}
        });
    }
    readonly List<GlassPane> glass=[];
    readonly ShellBackdrop backdrop=new();
    internal bool Intact=>backdrop.Intact;
    HwndSource? overlay;
    static SolidColorBrush Brush(uint c)=>new(Color.FromArgb((byte)(c>>24),(byte)(c>>16),(byte)(c>>8),(byte)c));
    public bool Place(nint h,Rect[] parts,double scale,ShellAdapter.Surface profile,bool liquid=false){
        Dispose();
        if(h!=GetForegroundWindow() || parts.Length==0)return false;
        try{
            if(liquid && !backdrop.Acquire(h))return false;
            foreach(Rect r in parts){
                int l=(int)Math.Ceiling(r.Left),t=(int)Math.Ceiling(r.Top);
                int width=(int)Math.Floor(r.Right)-l,height=(int)Math.Floor(r.Bottom)-t;
                if(liquid||profile.Flag!=8){
                    var pane=new GlassPane(profile.Blur,profile.Blur,false,liquid?Panels.CapsuleGlass.TintArgb:profile.Tint,true,liquid);
                    glass.Add(pane);
                    if(!pane.Place(h,l,t,width,height,scale,profile.Radius*scale))throw new IOException();
                    continue;
                }
                // StoreFrame11 uses a translucent fill, NOT an 18px blur.
                overlay=new HwndSource(new HwndSourceParameters("TideDock · Settings material",width,height){
                    WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x080000A0,
                    PositionX=l,PositionY=t,UsesPerPixelOpacity=true});
                overlay.CompositionTarget.BackgroundColor=Colors.Transparent;
                var visual=new DrawingVisual();
                using(var g=visual.RenderOpen()){
                    g.PushTransform(new MatrixTransform(overlay.CompositionTarget.TransformFromDevice));
                    var pen=new Pen(Brush(profile.Stroke),scale);
                    var rad=profile.Radius*scale;
                    var contour=new StreamGeometry();
                    using(var path=contour.Open()){
                        path.BeginFigure(new Point(scale/2,height),true,false);
                        path.LineTo(new Point(scale/2,rad),true,false);
                        path.ArcTo(new Point(rad,scale/2),new Size(rad,rad),0,false,SweepDirection.Clockwise,true,false);
                        path.LineTo(new Point(width,scale/2),true,false);
                        path.LineTo(new Point(width,height),false,false);
                    }
                    g.DrawGeometry(Brush(profile.Tint),pen,contour);
                    g.Pop();
                }
                overlay.RootVisual=visual;
                if(!SetWindowPos(overlay.Handle,h,l,t,width,height,SWP_NOACTIVATE|0x40|0x200))throw new IOException();
            }
            if(h!=GetForegroundWindow()){Dispose();return false;}
            return true;
        }catch{Dispose();return false;}
    }
    public void Dispose(){
        foreach(var pane in glass)pane.Dispose();
        glass.Clear();overlay?.Dispose();overlay=null;
        backdrop.Dispose();
    }
}
