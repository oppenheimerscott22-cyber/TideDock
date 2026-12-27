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
    [DllImport("gdi32.dll")]static extern int CombineRgn(nint dst,nint a,nint b,int mode);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT pt);
    static TrayGlass? current;
    static (nint Window,int Width,int Height,double Scale,Rect[]? Cells) lastGrid;
    internal static bool Enabled=true;
    static int generation;
    readonly nint tray;
    readonly RECT box;
    readonly GlassPane glass;
    readonly DispatcherTimer watch=new(){Interval=TimeSpan.FromMilliseconds(16)};
    HwndSource? ink;
    readonly double scale;
    bool ownsRegion;
    TrayLens? lens;
    long nextCheck;
    bool reading;
    Rect hover=Rect.Empty;
    int misses;
    readonly long opened=Environment.TickCount64;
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
        int ticket=generation;
        try{
            nint h=ShellPopup();
            if(!Enabled || h==0 || !IsWindowVisible(h) || SystemParameters.HighContrast ||
                Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),0))return;
            // Leave the original flyout alone until the icon grid has settled.
            for(int attempt=0;attempt<4;attempt++){
                if(attempt>0)await Task.Delay(16);
                if(ticket!=generation || !alive() || !IsWindowVisible(h) || !GetWindowRect(h,out var r))return;
                if(r.Right-r.Left<36 || r.Bottom-r.Top<36)continue;
                var host=current=new TrayGlass(h,r);
                if(!host.Valid() || !host.RegionFree()){
                    host.Dispose();current=null;continue;
                }
                host.lens=new TrayLens(h,r,host.scale,style);
                // Reuse only confirmed geometry of this exact popup. Re-read it
                // after the shell slide, including changes within the last row.
                if(lastGrid.Window==h && lastGrid.Width==r.Right-r.Left && lastGrid.Height==r.Bottom-r.Top &&
                   lastGrid.Scale==host.scale && lastGrid.Cells is {Length:>0} cached){
                    host.lens.Cells=cached;
                    if(!host.Show()||!host.SyncMask(true)){lastGrid=default;Close();return;}
                    App.Log($"tray cached mask={cached.Length} elapsed={Environment.TickCount64-host.opened}ms");
                    host.nextCheck=Environment.TickCount64+275;
                }
                host.watch.Tick+=(_,_)=>{
                    if(current!=host){host.watch.Stop();return;}
                    if(!alive() || !Enabled || SystemParameters.HighContrast || !host.Valid() ||
                        GetDpiForWindow(h)!=Math.Round(host.scale*96) || GetAsyncKeyState(27)<0){Close();return;}
                    if(host.ownsRegion){
                        if(!host.SyncMask(false)){Close();return;}
                        host.lens.Poll();
                    }
                    if(!host.reading && Environment.TickCount64>=host.nextCheck)host.ReadButtons();
                };
                host.watch.Start();
                if(!host.ownsRegion)host.ReadButtons();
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
        return true;
    }
    // Keep the native icon cores, not the opaque panel between them.
    internal static nint IconRegion(Rect[] cells,Rect hot,double dpi){
        var all=CreateRectRgn(0,0,0,0);
        if(all==0)return 0;
        try{
            foreach(var b in cells){
                bool focus=b==hot;
                int side=(int)Math.Round(focus?b.Width:16*dpi);
                int x=(int)Math.Round(b.Left+(b.Width-side)/2),y=(int)Math.Round(b.Top+(b.Height-side)/2);
                int curve=(int)Math.Round((focus?12:3)*dpi);
                var part=CreateRoundRectRgn(x,y,x+side+1,y+side+1,curve,curve);
                if(part==0)return 0;
                try{if(CombineRgn(all,all,part,2)==0)return 0;}
                finally{DeleteObject(part);}
            }
            var result=all;all=0;return result;
        }finally{if(all!=0)DeleteObject(all);}
    }
    bool SyncMask(bool force){
        if(lens==null || lens.Cells.Length==0)return false;
        if(ownsRegion && GetPropW(tray,Marker)!=Environment.ProcessId)return false;
        Rect hot=Rect.Empty;
        if(GetCursorPos(out var pt))
            foreach(var b in lens.Cells)
                if(b.Contains(pt.X-box.Left,pt.Y-box.Top)){hot=b;break;}
        if(!force && hot==hover)return true;
        var mask=IconRegion(lens.Cells,hot,scale);
        if(mask==0)return false;
        try{
            if(!Valid())return false;
            if(!ownsRegion && (!RegionFree() || !SetPropW(tray,Marker,Environment.ProcessId)))return false;
            if(SetWindowRgn(tray,mask,true)==0){
                if(!ownsRegion)RemovePropW(tray,Marker);
                return false;
            }
            mask=0;ownsRegion=true;hover=hot;
            return true;
        }finally{if(mask!=0)DeleteObject(mask);}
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
    // Only geometry, no screen capture and no app names.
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
                misses=0;
                lastGrid=(tray,box.Right-box.Left,box.Bottom-box.Top,scale,items);
                if(!items.SequenceEqual(lens.Cells)){
                    bool first=!ownsRegion;
                    lens.Cells=items;
                    if((first&&!Show())||!SyncMask(true)){App.Log("tray native fallback: mask unavailable");Close();return;}
                    App.Log($"tray icon mask={items.Length} {box.Right-box.Left}x{box.Bottom-box.Top} elapsed={Environment.TickCount64-opened}ms");
                }
                nextCheck=Environment.TickCount64+1600;
                lens.Poll();
            }else Retry(items.Length);
        }catch{if(current==this)Retry(-1);}
        finally{reading=false;}
    }
    void Retry(int count){
        if(ownsRegion||ink!=null||++misses>=10){lastGrid=default;App.Log($"tray native fallback: grid={count}");Close();return;}
        nextCheck=Environment.TickCount64+45;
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
