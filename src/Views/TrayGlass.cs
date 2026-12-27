using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using static TideDock.Native.Win32;
using Microsoft.Win32;

namespace TideDock.Views;

// Explorer owns the icon pixels, tooltips, drag targets and menus. The dock owns
// just the glass behind them. Never replace an existing non-default region.
internal sealed class TrayGlass:IDisposable {
    const string Marker="TideDock.TrayTiles";
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint FindWindowW(string cls,string? title);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint GetPropW(nint h,string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool SetPropW(nint h,string name,nint value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint RemovePropW(nint h,string name);
    [DllImport("user32.dll")]static extern int GetWindowRgn(nint h,nint rgn);
    [DllImport("user32.dll")]static extern int SetWindowRgn(nint h,nint rgn,bool draw);
    [DllImport("gdi32.dll")]static extern nint CreateRectRgn(int l,int t,int r,int b);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(nint o);
    static TrayGlass? current;
    internal static bool Enabled=true;
    static int generation;
    readonly nint tray;
    readonly RECT box;
    readonly GlassPane glass;
    readonly DispatcherTimer watch=new(){Interval=TimeSpan.FromMilliseconds(55)};
    HwndSource? ink;
    readonly double scale;
    bool ownsRegion;
    TrayLens? lens;
    long nextCheck;
    bool reading;
    static nint ShellPopup(){
        var h=FindWindowW("TopLevelWindowForOverflowXamlIsland",null);
        var bar=FindWindowW("Shell_TrayWnd",null);
        return h!=0 && bar!=0 && GetWindowThreadProcessId(bar,out uint p)!=0 &&
            GetWindowThreadProcessId(h,out uint q)!=0 && p==q ? h:0;
    }
    TrayGlass(nint h,RECT r){
        tray=h;box=r;scale=Math.Clamp(GetDpiForWindow(h)/96d,1,4);
        var blur=IslandFinish.Blur*(float)scale;
        glass=new GlassPane(blur,blur,true,0,true);
    }
    bool Valid()=>ShellPopup()==tray && IsWindowVisible(tray) && GetWindowRect(tray,out var b) && box.Equals(b);
    public static void Close(){generation++;current?.Dispose();current=null;}
    public static async Task Attach(Func<bool> alive,Func<(bool Focus,bool Lens,int Zoom)> style){
        Close();
        long started=Environment.TickCount64;
        int ticket=generation;
        try{
            nint h=ShellPopup();
            if(!Enabled || h==0 || !IsWindowVisible(h) || SystemParameters.HighContrast ||
                Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),0))return;
            // The shell translates the icon grid vertically while opening.
            // Paint the complete glass first, without waiting for UI Automation.
            for(int attempt=0;attempt<4;attempt++){
                if(attempt>0)await Task.Delay(16);
                if(ticket!=generation || !alive() || !IsWindowVisible(h) || !GetWindowRect(h,out var r))return;
                if(r.Right-r.Left<36 || r.Bottom-r.Top<36)continue;
                var host=current=new TrayGlass(h,r);
                if(!host.Valid() || !host.Show()){
                    host.Dispose();current=null;continue;
                }
                long first=Environment.TickCount64-started;
                host.lens=new TrayLens(h,r,host.scale,style);
                host.nextCheck=Environment.TickCount64+210;
                host.watch.Tick+=(_,_)=>{
                    if(current!=host){host.watch.Stop();return;}
                    if(!alive() || !Enabled || SystemParameters.HighContrast || !host.Valid() ||
                        GetDpiForWindow(h)!=Math.Round(host.scale*96) || GetAsyncKeyState(27)<0){Close();return;}
                    host.lens.Poll();
                    if(!host.reading && Environment.TickCount64>=host.nextCheck)host.ReadButtons();
                };
                host.watch.Start();
                App.Log($"tray continuous glass={first}ms, {r.Right-r.Left}x{r.Bottom-r.Top}");
                return;
            }
        }catch(Exception e){if(ticket==generation)Close();App.Log("tray glass: "+e.GetType().Name);}
    }
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    bool Show(){
        int pad=(int)Math.Round(scale*4),x=box.Left-pad,y=box.Top-pad;
        int w=box.Right-box.Left+2*pad,h=box.Bottom-box.Top+2*pad;
        double radius=IslandFinish.Corner*scale;
        if(!RegionFree())return false;
        ink=new HwndSource(new HwndSourceParameters("TideDock · Tray glass",w,h){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x080000A8,
            UsesPerPixelOpacity=true,PositionX=x,PositionY=y});
        ink.CompositionTarget.BackgroundColor=Colors.Transparent;
        var art=new DrawingVisual();
        using(var dc=art.RenderOpen()){
            dc.PushTransform(new MatrixTransform(ink.CompositionTarget.TransformFromDevice));
            bool dark=Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",0),0);
            dc.DrawRoundedRectangle(IslandFinish.Fill(dark,false),new Pen(IslandFinish.Rim,scale),
                new Rect(scale/2,scale/2,w-scale,h-scale),radius,radius);
            dc.Pop();
        }
        ink.RootVisual=art;
        if(!SetWindowPos(ink.Handle,tray,x,y,w,h,SWP_NOACTIVATE|0x40) ||
           !glass.Place(ink.Handle,x,y,w,h,scale,radius) || !Valid())return false;
        // One continuous region, never split or cut out individual buttons.
        int edge=(int)Math.Round(4*scale),curve=(int)Math.Round(30*scale);
        if(box.Right-box.Left<edge*2+1||box.Bottom-box.Top<edge*2+1)return false;
        var initial=CreateRoundRectRgn(edge,edge,box.Right-box.Left-edge+1,box.Bottom-box.Top-edge+1,curve,curve);
        if(initial==0)return false;
        try{
            if(!Valid() || !RegionFree() || !SetPropW(tray,Marker,Environment.ProcessId))return false;
            if(SetWindowRgn(tray,initial,true)==0){RemovePropW(tray,Marker);return false;}
            initial=0;ownsRegion=true;return true;
        }finally{if(initial!=0)DeleteObject(initial);}
    }
    internal static bool Aligned(Rect[] cells,int w,int h,double dpi){
        if(cells.Length is 0 or >100 || w<20 || h<20 || w>2200 || h>2200 || dpi<1 || dpi>4)return false;
        double side=cells[0].Width;
        if(side<28*dpi || side>60*dpi)return false;
        double minY=cells.Min(b=>b.Top),maxY=cells.Max(b=>b.Bottom);
        if(Math.Abs(minY-(h-maxY))>Math.Max(3,2*dpi))return false;
        for(int i=0;i<cells.Length;i++){
            var b=cells[i];
            if(b.IsEmpty || !double.IsFinite(b.Left+b.Top+b.Width+b.Height) || Math.Abs(b.Width-side)>3 ||
               Math.Abs(b.Height-side)>3 || b.Left<0 || b.Top<0 || b.Right>w || b.Bottom>h)return false;
            for(int j=0;j<i;j++){
                var overlap=Rect.Intersect(b,cells[j]);
                if(!overlap.IsEmpty && overlap.Width>2 && overlap.Height>2)return false;
            }
        }
        return true;
    }
    // Read hit bounds only for hover, never to clip or delay the background.
    async void ReadButtons(){
        reading=true;
        try{
            var items=await Task.Run(()=>{
                var cache=new CacheRequest{TreeScope=TreeScope.Element};
                cache.Add(AutomationElement.BoundingRectangleProperty);
                using var scope=cache.Activate();
                var filter=new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.NormalButton");
                var nodes=AutomationElement.FromHandle(tray).FindAll(TreeScope.Descendants,filter);
                var cells=new List<Rect>();
                foreach(AutomationElement node in nodes){
                    var b=node.Cached.BoundingRectangle;
                    if(b.IsEmpty)return Array.Empty<Rect>();
                    b.Offset(-box.Left,-box.Top);cells.Add(b);
                }
                return cells.ToArray();
            });
            if(current!=this || lens==null || !Valid())return;
            if(Aligned(items,box.Right-box.Left,box.Bottom-box.Top,scale)){
                lens.Cells=items;
                nextCheck=Environment.TickCount64+1600;
                lens.Poll();
            }else{lens.Cells=[];nextCheck=Environment.TickCount64+85;}
        }catch{nextCheck=Environment.TickCount64+650;}
        finally{reading=false;}
    }
    bool RegionFree(){
        if(GetPropW(tray,Marker)!=0)return false;
        var test=CreateRectRgn(0,0,0,0);
        if(test==0)return false;
        try{return GetWindowRgn(tray,test)==0;}finally{DeleteObject(test);}
    }
    public void Dispose(){
        watch.Stop();lens?.Dispose();lens=null;
        if(ownsRegion && GetPropW(tray,Marker)==Environment.ProcessId && SetWindowRgn(tray,0,true)!=0)
            RemovePropW(tray,Marker);
        ownsRegion=false;
        glass.Dispose();ink?.Dispose();ink=null;
    }
}
