using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static TideDock.Native.Win32;
using Drawing=System.Drawing;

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
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT p);
    [DllImport("gdi32.dll")]static extern nint ExtCreateRegion(nint transform,int size,int[] data);
    [DllImport("gdi32.dll")]static extern int CombineRgn(nint dest,nint a,nint b,int mode);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(nint o);
    static TrayGlass? current;
    internal static bool Enabled=true;
    static int generation;
    readonly nint tray;
    readonly RECT box;
    readonly GlassPane glass=new();
    readonly DispatcherTimer watch=new(){Interval=TimeSpan.FromMilliseconds(55)};
    HwndSource? ink;
    Rect[] targets=[];
    nint glyphs;
    int hot=-1;
    static nint ShellPopup(){
        var h=FindWindowW("TopLevelWindowForOverflowXamlIsland",null);
        var bar=FindWindowW("Shell_TrayWnd",null);
        return h!=0 && bar!=0 && GetWindowThreadProcessId(bar,out uint p)!=0 &&
            GetWindowThreadProcessId(h,out uint q)!=0 && p==q ? h:0;
    }
    TrayGlass(nint h,RECT r){tray=h;box=r;}
    bool Valid()=>ShellPopup()==tray && IsWindowVisible(tray) && GetWindowRect(tray,out var b) && box.Equals(b);
    public static void Close(){generation++;current?.Dispose();current=null;}
    public static async Task Attach(double scale,Func<bool> alive){
        Close();
        int ticket=generation;
        try{
            nint h=ShellPopup();
            if(!Enabled || h==0 || !IsWindowVisible(h) || SystemParameters.HighContrast)return;
            await Task.Delay(70);
            if(ticket!=generation || !alive() || !GetWindowRect(h,out var r))return;
            var host=new TrayGlass(h,r);
            if(!host.Valid())return;
            var cells=await Task.Run(()=>Cells(h,r));
            if(cells.Length==0 && host.Valid()){
                await Task.Delay(90);
                if(ticket!=generation || !alive() || !host.Valid())return;
                cells=await Task.Run(()=>Cells(h,r));
            }
            if(ticket!=generation || !alive() || !host.Valid())return;
            current=host;
            if(!host.Show(scale,cells)){Close();return;}
            host.watch.Tick+=(_,_)=>{if(!alive() || !host.Valid())Close();else host.FocusCell();};
            host.watch.Start();
            App.Log($"tray glass: {cells.Length} icons, {r.Right-r.Left}x{r.Bottom-r.Top}, continuous={host.glyphs!=0}");
        }catch(Exception e){if(ticket==generation)Close();App.Log("tray glass: "+e.GetType().Name);}
    }
    static Rect[] Cells(nint h,RECT r){
        var nodes=AutomationElement.FromHandle(h).FindAll(TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition);
        var boxes=new List<Rect>();
        foreach(AutomationElement node in nodes){
            var c=node.Current;
            var b=c.BoundingRectangle;
            if(c.ClassName!="SystemTray.NormalButton" && c.ControlType!=ControlType.Button)continue;
            if(b.IsEmpty || b.Width<22 || b.Width>160 || Math.Abs(b.Width-b.Height)>5 ||
               b.Left<r.Left || b.Top<r.Top || b.Right>r.Right || b.Bottom>r.Bottom)return [];
            b.Offset(-r.Left,-r.Top);
            if(boxes.Any(a=>Math.Abs(a.X-b.X)<2 && Math.Abs(a.Y-b.Y)<2))continue;
            boxes.Add(b);
        }
        return boxes.ToArray();
    }
    bool Show(double scale,Rect[] cells){
        int pad=(int)Math.Round(scale*4),x=box.Left-pad,y=box.Top-pad;
        int w=box.Right-box.Left+2*pad,h=box.Bottom-box.Top+2*pad;
        double radius=Math.Clamp(h/2d,27*scale,48*scale);
        if(cells.Length==0 || cells.Length>100 || !BuildMask(cells))return false;
        targets=cells;
        ink=new HwndSource(new HwndSourceParameters("TideDock · Tray glass",w,h){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000088,
            UsesPerPixelOpacity=true,PositionX=x,PositionY=y});
        ink.CompositionTarget.BackgroundColor=Colors.Transparent;
        var art=new DrawingVisual();
        using(var dc=art.RenderOpen()){
            dc.PushTransform(new MatrixTransform(ink.CompositionTarget.TransformFromDevice));
            dc.DrawRoundedRectangle(CardSkin.Tray,new Pen(CardSkin.TrayEdge,scale),
                new Rect(scale/2,scale/2,w-scale,h-scale),radius,radius);
            dc.Pop();
        }
        ink.RootVisual=art;
        if(!SetWindowPos(ink.Handle,tray,x,y,w,h,SWP_NOACTIVATE|0x40) ||
           !glass.Place(ink.Handle,x,y,w,h,scale,radius) || !Valid())return false;
        if(!SetPropW(tray,Marker,Environment.ProcessId))return false;
        return ApplyMask(-1);
    }
    // Sample only the bounded shell flyout, in RAM, once at open. Keep native
    // pixels rather than stale copies of notification icons. Fail open on
    // missing contrast, occlusion, a pre-existing region or a changed window.
    bool BuildMask(Rect[] cells){
        int w=box.Right-box.Left,h=box.Bottom-box.Top;
        if(w<20 || h<20 || w>1600 || h>1600 || !Valid() || GetPropW(tray,Marker)!=0)return false;
        var test=CreateRectRgn(0,0,0,0);
        if(test==0)return false;
        try{if(GetWindowRgn(tray,test)!=0)return false;}finally{DeleteObject(test);}
        using var bmp=new Drawing.Bitmap(w,h);
        using(var g=Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(box.Left,box.Top,0,0,bmp.Size,Drawing.CopyPixelOperation.SourceCopy);
        var spans=new List<(int y,int x,int end)>();
        int visible=0;
        foreach(var b in cells){
            int cx=(int)Math.Round(b.X+b.Width*.5),cy=(int)Math.Round(b.Y+b.Height*.5);
            int d=(int)Math.Ceiling(b.Width*.25),count=0;
            var bg=bmp.GetPixel(cx,cy-d-2);
            for(int y=cy-d;y<=cy+d;y++){
                int start=-1;
                for(int x=cx-d;x<=cx+d+1;x++){
                    var p=bmp.GetPixel(x,y);
                    int delta=Math.Max(Math.Abs(p.R-bg.R),Math.Max(Math.Abs(p.G-bg.G),Math.Abs(p.B-bg.B)));
                    if(x<=cx+d && delta>9){if(start<0)start=x;count++;continue;}
                    if(start>=0){spans.Add((y,start,x));start=-1;}
                }
            }
            if(count>8)visible++;
            else for(int y=cy-d;y<=cy+d;y++)spans.Add((y,cx-d,cx+d+1));
        }
        if(visible*5<cells.Length*4)return false;
        spans.Sort();
        var runs=new List<int>{32,1,spans.Count,spans.Count*16,0,0,w,h};
        foreach(var (y,x,end) in spans)runs.AddRange([x,y,end,y+1]);
        glyphs=ExtCreateRegion(0,runs.Count*4,runs.ToArray());
        return glyphs!=0;
    }
    void FocusCell(){
        if(!GetCursorPos(out var p))return;
        int next=Array.FindIndex(targets,b=>b.Contains(p.X-box.Left,p.Y-box.Top));
        if(next!=hot && ApplyMask(next))hot=next;
    }
    bool ApplyMask(int next){
        if(!Valid() || GetPropW(tray,Marker)!=Environment.ProcessId)return false;
        var region=CreateRectRgn(0,0,0,0);
        if(region==0)return false;
        try{
            if(CombineRgn(region,glyphs,0,5)==0)return false;
            if(next>=0){
                var b=targets[next];
                var tile=CreateRectRgn((int)b.Left+2,(int)b.Top+2,(int)b.Right-2,(int)b.Bottom-2);
                if(tile==0)return false;
                try{if(CombineRgn(region,region,tile,2)==0)return false;}finally{DeleteObject(tile);}
            }
            if(SetWindowRgn(tray,region,true)==0)return false;
            region=0;return true;
        }finally{if(region!=0)DeleteObject(region);}
    }
    public void Dispose(){
        watch.Stop();
        if(glyphs!=0){DeleteObject(glyphs);glyphs=0;}
        if(ShellPopup()==tray && GetPropW(tray,Marker)==Environment.ProcessId && SetWindowRgn(tray,0,true)!=0)
            RemovePropW(tray,Marker);
        glass.Dispose();ink?.Dispose();ink=null;
    }
}
