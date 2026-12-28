using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Native;
using TideDock.Panels;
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
    [DllImport("gdi32.dll")]static extern bool PtInRegion(nint region,int x,int y);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT pt);
    static TrayGlass? current;
    static (nint Window,int Width,int Height,double Scale,Rect[]? Cells,TrayGlyphs? Art) lastGrid;
    internal static bool Enabled=true,Liquid=true;
    static int generation;
    readonly nint tray;
    readonly RECT box;
    readonly GlassPane glass;
    readonly PanelEntrance.Slide slide=new();
    bool moving,committed,rendering;
    long lastFrame;
    bool animate,primed,verify;
    readonly DrawingVisual sprites=new();
    TrayGlyphs? glyphs;
    readonly DispatcherTimer watch=new(){Interval=TimeSpan.FromMilliseconds(16)};
    HwndSource? ink;
    readonly double scale;
    bool ownsRegion;
    TrayLens? lens;
    long nextCheck;
    bool reading,calibrating;
    nint cores;
    (int X,int Y) contact=(-1,-1);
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
        glass=new GlassPane(blur,blur,true,0,true,Liquid);
    }
    static bool MaterialEnabled()=>Enabled && !SystemParameters.HighContrast &&
        !Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),0);
    bool Valid()=>ShellPopup()==tray && IsWindowVisible(tray) && GetWindowRect(tray,out var b) && b.Equals(box);
    public static void Close(){generation++;current?.Dispose();current=null;}
    internal static bool ToggleExisting(bool motion){
        if(current is not {} host || !PanelEntrance.Enabled(motion) ||
           ShellPopup()!=host.tray || !IsWindowVisible(host.tray))return false;
        if(host.committed)return true;
        if(host.glyphs==null || host.reading)return false;
        host.lens?.Reset();
        host.Play(!host.moving || !host.slide.Closing,host.moving);
        return true;
    }
    void Play(bool closing,bool resume=false){
        if(!OnlyHotspot()){Close();return;}
        slide.Play(closing,resume);
        moving=true;
        lastFrame=Environment.TickCount64;
        if(!rendering){rendering=true;CompositionTarget.Rendering+=OnFrame;}
    }
    void StopFrames(){
        if(rendering){rendering=false;CompositionTarget.Rendering-=OnFrame;}
    }
    void OnFrame(object? sender,EventArgs e){
        if(current!=this || !moving || committed){StopFrames();return;}
        lastFrame=Environment.TickCount64;
        if(!Travel()){StopFrames();moving=false;Close();}
    }
    bool OnlyHotspot(){
        int x=-1,y=-1;
        if(lens!=null && GetCursorPos(out var pt) && !CellAt(lens.Cells,pt.X-box.Left,pt.Y-box.Top).IsEmpty){
            x=pt.X-box.Left;y=pt.Y-box.Top;
        }
        if(contact==(x,y) && (moving || committed))return true;
        contact=(x,y);
        return ApplyMask(x<0?CreateRectRgn(0,0,0,0):CreateRectRgn(x,y,x+1,y+1));
    }
    bool Travel(){
        if(!Valid() || ink==null || glyphs==null || !OnlyHotspot())return false;
        if(committed)return true;
        slide.Advance();
        using(var dc=sprites.RenderOpen()){
            if(!slide.Finished){
                dc.PushTransform(new MatrixTransform(ink.CompositionTarget.TransformFromDevice));
                int pad=(int)Math.Round(scale*4);
                dc.PushTransform(new TranslateTransform(pad,pad));
                glyphs.Draw(dc,slide.Position/PanelEntrance.DurationMs);
                dc.Pop();dc.Pop();
            }
        }
        if(slide.Finished){
            StopFrames();
            if(slide.Closing){
                committed=true;
                ShowWindow(ink.Handle,SW_HIDE);glass.Hide();
                _=CompleteDismiss();
            }
            else{
                moving=false;
                if(!SyncMask(true))return false;
            }
        }
        return true;
    }
    async Task CompleteDismiss(){
        await TrayFlyout.Dismiss(tray);
        // Explorer completes its hide asynchronously. The watch releases us
        // when the popup disappears; only reverse if Explorer kept it open.
        await Task.Delay(550);
        if(current!=this)return;
        if(ShellPopup()!=tray || !IsWindowVisible(tray)){Close();return;}
        committed=false;
        if(ink!=null){
            ShowWindow(glass.Handle,4);
            ShowWindow(ink.Handle,4);
        }
        Play(false,true);
    }
    public static async Task Attach(Func<bool> alive,Func<(bool Focus,bool Lens,int Zoom)> style,bool motion,
        Func<(Desk Screen,int Center,int Top)> anchor,int retries=3){
        Close();
        int ticket=generation;
        nint h=ShellPopup();
        try{
            if(h==0 || !IsWindowVisible(h))return;
            for(int attempt=0;attempt<8;attempt++){
                if(attempt>0)await Task.Delay(10);
                if(ticket!=generation || !alive() || ShellPopup()!=h || !IsWindowVisible(h) || !GetWindowRect(h,out var r))return;
                if(r.Right-r.Left<36 || r.Bottom-r.Top<36)continue;
                var origin=anchor();
                if(!TrayFlyout.EnsureAnchor(h,r,origin))continue;
                if(!MaterialEnabled())return;
                var host=current=new TrayGlass(h,r){animate=PanelEntrance.Enabled(motion)};
                if(!host.Valid() || !host.RegionFree()){
                    host.Dispose();current=null;continue;
                }
                host.lens=new TrayLens(h,r,host.scale,style);
                if(!host.Show() || !host.OnlyHotspot()){Close();return;}
                if(lastGrid.Window==h && lastGrid.Width==r.Right-r.Left && lastGrid.Height==r.Bottom-r.Top &&
                    lastGrid.Scale==host.scale && lastGrid.Cells is {Length:>0} cached && lastGrid.Art!=null && host.animate){
                    host.lens.Cells=cached;
                    host.glyphs=host.lens.Art=lastGrid.Art;
                    host.Play(false);
                    if(current!=host)return;
                    // The button remains live while Explorer finishes its own
                    // animation. Wait for settled UIA bounds only for validation.
                    host.primed=host.verify=true;
                    host.nextCheck=host.opened+PanelEntrance.DurationMs+190;
                }else host.nextCheck=host.opened+(host.animate?72:0);
                host.watch.Tick+=(_,_)=>{
                    if(current!=host){host.watch.Stop();return;}
                    if(!alive() || !Enabled || SystemParameters.HighContrast || ShellPopup()!=h ||
                       !IsWindowVisible(h) || GetAsyncKeyState(27)<0){Close();return;}
                    if(anchor()!=origin || !host.Valid() || GetDpiForWindow(h)!=Math.Round(host.scale*96)){
                        if(!host.committed && !host.slide.Closing && retries>0){
                            _=Attach(alive,style,false,anchor,Environment.TickCount64-host.opened>750?3:retries-1);
                        }else Close();
                        return;
                    }
                    long now=Environment.TickCount64;
                    if(host.moving){
                        if(!host.committed && now-host.lastFrame>45)host.OnFrame(null,EventArgs.Empty);
                        return;
                    }
                    if(!host.reading && now>=host.nextCheck)_=host.ReadButtons();
                };
                CompositionTarget.Rendering+=host.TrackPointer;
                host.watch.Start();
                if(!host.moving && !host.animate)_=host.ReadButtons();
                return;
            }
        }catch(Exception e){if(ticket==generation)Close();App.Log("tray glass: "+e.GetType().Name);}
    }
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    // Do not pace the lens with the 16 ms shell watchdog. While open, give
    // the native hit mask and the magnifier the same compositor-frame sample.
    void TrackPointer(object? sender,EventArgs args){
        if(current!=this || moving || committed || !primed || calibrating)return;
        if(!SyncMask(false))Close();
    }
    bool Show(){
        int pad=(int)Math.Round(scale*4),x=box.Left-pad,y=box.Top-pad;
        int w=box.Right-box.Left+2*pad,h=box.Bottom-box.Top+2*pad;
        double radius=IslandFinish.Corner*scale;
        if(!RegionFree())return false;
        ink=new HwndSource(new HwndSourceParameters("TideDock · Tray glass",w,h){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x080000A8,
            UsesPerPixelOpacity=true,PositionX=x,PositionY=y}){SizeToContent=SizeToContent.Manual};
        CapsuleGlass.ClearSystemBackdrop(ink.Handle);
        ink.CompositionTarget.BackgroundColor=Colors.Transparent;
        var art=new DrawingVisual();
        using(var dc=art.RenderOpen()){
            dc.PushTransform(new MatrixTransform(ink.CompositionTarget.TransformFromDevice));
            bool dark=Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",0),0);
            dc.DrawRoundedRectangle(Liquid?CapsuleGlass.Wash:IslandFinish.Fill(dark,false),new Pen(Liquid?CapsuleGlass.Rim:IslandFinish.Rim,scale),
                new Rect(scale/2,scale/2,w-scale,h-scale),radius,radius);
            dc.Pop();
        }
        var root=new ContainerVisual();
        RenderOptions.SetBitmapScalingMode(sprites,BitmapScalingMode.HighQuality);
        root.Children.Add(art);root.Children.Add(sprites);
        ink.RootVisual=root;
        if(!SetWindowPos(ink.Handle,tray,x,y,w,h,SWP_NOACTIVATE|0x40) ||
           !glass.Place(ink.Handle,x,y,w,h,scale,radius) || !Valid())return false;
        return true;
    }
    // The native cutout and the lens must sample the same physical pixels.
    // The shell's 40 DIP button includes an opaque hover plate around the glyph.
    internal static RECT IconCore(Rect cell,double dpi){
        int side=(int)Math.Round(16*dpi);
        int x=(int)Math.Round(cell.Left+(cell.Width-side)/2);
        int y=(int)Math.Round(cell.Top+(cell.Height-side)/2);
        return new RECT{Left=x,Top=y,Right=x+side,Bottom=y+side};
    }
    internal static nint IconRegion(Rect[] cells,double dpi){
        var all=CreateRectRgn(0,0,0,0);
        if(all==0)return 0;
        try{
            int curve=(int)Math.Round(3*dpi);
            foreach(var b in cells){
                var c=IconCore(b,dpi);
                var part=CreateRoundRectRgn(c.Left,c.Top,c.Right+1,c.Bottom+1,curve,curve);
                if(part==0)return 0;
                try{if(CombineRgn(all,all,part,2)==0)return 0;}
                finally{DeleteObject(part);}
            }
            var result=all;all=0;return result;
        }finally{if(all!=0)DeleteObject(all);}
    }
    internal static Rect CellAt(Rect[] cells,int x,int y){
        foreach(var b in cells)
            if(x>=b.Left && x<b.Right && y>=b.Top && y<b.Bottom)return b;
        return Rect.Empty;
    }
    // Window regions also determine native hit testing. Outside the glyph
    // include just the cursor hotspot, never the entire hovered button.
    // SetWindowRgn takes ownership of the copy, not the cached glyphs.
    internal static nint InputRegion(nint icons,int x,int y){
        var copy=x>=0 && y>=0 ? CreateRectRgn(x,y,x+1,y+1) : CreateRectRgn(0,0,0,0);
        if(copy==0)return 0;
        if(CombineRgn(copy,copy,icons,2)!=0)return copy;
        DeleteObject(copy);return 0;
    }
    bool SyncMask(bool force){
        if(lens==null || lens.Cells.Length==0)return false;
        if(ownsRegion && GetPropW(tray,Marker)!=Environment.ProcessId)return false;
        if(force || cores==0){
            if(cores!=0)DeleteObject(cores);
            cores=glyphs?.Region(lens.Cells,scale)??IconRegion(lens.Cells,scale);
            if(cores==0)return false;
        }
        bool valid=GetCursorPos(out var pt);
        int x=pt.X-box.Left,y=pt.Y-box.Top;
        var hot=valid?CellAt(lens.Cells,x,y):Rect.Empty;
        (int X,int Y) next=hot.IsEmpty || PtInRegion(cores,x,y)?(-1,-1):(x,y);
        if(force || next!=contact){
            if(!ApplyMask(InputRegion(cores,next.X,next.Y)))return false;
            contact=next;
        }
        if(!force)lens.Poll(hot,pt);
        return true;
    }
    bool ApplyMask(nint mask,bool redraw=true){
        if(mask==0)return false;
        try{
            if(!Valid())return false;
            if(!ownsRegion && (!RegionFree() || !SetPropW(tray,Marker,Environment.ProcessId)))return false;
            if(SetWindowRgn(tray,mask,redraw)==0){
                if(!ownsRegion)RemovePropW(tray,Marker);
                return false;
            }
            mask=0;ownsRegion=true;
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
    // Explorer can report the union of a button and its XAML child layers.
    // Its top-left is still on the grid, but the rectangle extends across
    // neighbours to the far edge of the popup. Recover the extent only,
    // never a missing button, shifted origin, clipped row or a guessed count.
    internal static int RepairExtents(Rect[] cells,int w,int h,double dpi){
        if(cells.Length is <5 or >100 || dpi is <1 or >4 || !double.IsFinite(dpi))return 0;
        var sides=new List<double>();
        foreach(var c in cells){
            if(c.IsEmpty || !double.IsFinite(c.X+c.Y+c.Width+c.Height) || c.Left<0 || c.Top<0 ||
                c.Right>w+1 || c.Bottom>h+1)return 0;
            if(c.Width>=28*dpi && c.Width<=60*dpi && Math.Abs(c.Width-c.Height)<=2)sides.Add(c.Width);
        }
        if(sides.Count<4)return 0;
        sides.Sort();
        double pitch=sides[sides.Count/2];
        bool Regular(Rect b)=>Math.Abs(b.Width-pitch)<=2 && Math.Abs(b.Height-pitch)<=2;
        var good=cells.Where(Regular).ToArray();
        if(good.Length==cells.Length || good.Length<4 || good.Length*4<cells.Length*3)return 0;
        var fixedGrid=(Rect[])cells.Clone();
        for(int i=0;i<cells.Length;i++){
            var c=cells[i];
            if(Regular(c))continue;
            if(c.Width<pitch-1 || c.Height<pitch-1 ||
                (c.Width<pitch+4 && c.Height<pitch+4))return 0;
            // An independent row and column must corroborate this exact cell.
            if(!good.Any(b=>Math.Abs(b.Top-c.Top)<=1 && Math.Abs(b.Left-c.Left)>=pitch-2) ||
               !good.Any(b=>Math.Abs(b.Left-c.Left)<=1 && Math.Abs(b.Top-c.Top)>=pitch-2))return 0;
            fixedGrid[i]=new Rect(c.Left,c.Top,pitch,pitch);
        }
        if(!Aligned(fixedGrid,w,h,dpi))return 0;
        double left=fixedGrid.Min(b=>b.Left),top=fixedGrid.Min(b=>b.Top);
        foreach(var b in fixedGrid){
            double dx=b.Left-left,dy=b.Top-top;
            if(Math.Abs(dx-Math.Round(dx/pitch)*pitch)>2 || Math.Abs(dy-Math.Round(dy/pitch)*pitch)>2)return 0;
        }
        fixedGrid.CopyTo(cells,0);
        return cells.Length-good.Length;
    }
    // While Explorer's own grid is sliding up, both its row heights and
    // margins can be transient. Accept only a *uniform* vertical translation
    // of complete cells. Never infer a missing/clipped row.
    internal static int SettleGrid(Rect[] cells,int w,int h,double dpi){
        if(cells.Length is 0 or >100 || cells.Any(c=>c.IsEmpty || c.Bottom>=h || Math.Abs(c.Height-c.Width)>2))return 0;
        double shift=(cells.Min(c=>c.Top)+cells.Max(c=>c.Bottom)-h)*.5;
        if(!double.IsFinite(shift) || shift<1 || shift>16*dpi)return 0;
        int offset=(int)Math.Round(shift);
        for(int j=0;j<cells.Length;j++)cells[j].Offset(0,-offset);
        if(Aligned(cells,w,h,dpi))return offset;
        for(int j=0;j<cells.Length;j++)cells[j].Offset(0,offset);
        return 0;
    }
    nint ProbeRegion(Rect[] cells,int extra){
        nint all=CreateRectRgn(0,0,0,0);
        if(all==0)return 0;
        foreach(var cell in cells){
            var c=IconCore(cell,scale);
            var tile=CreateRectRgn(c.Left-1,c.Top-1,c.Right+1,c.Bottom+extra+1);
            bool ok=tile!=0 && CombineRgn(all,all,tile,2)!=0;
            if(tile!=0)DeleteObject(tile);
            if(!ok){DeleteObject(all);return 0;}
        }
        return all;
    }
    [DllImport("user32.dll")]static extern bool PrintWindow(nint h,nint dc,uint flags);
    readonly object regionGate=new();
    bool SampleGlyphs(nint dc,Rect[] cells,int extra){
        // Prepare the bitmap and both HRGNs before exposing the 1px sampling
        // rim. No awaits, WPF work, animation or allocation inside the swap.
        nint sample=ProbeRegion(cells,extra),saved=CreateRectRgn(0,0,0,0);
        try{
            lock(regionGate){
                if(sample==0 || saved==0 || !ownsRegion || current!=this || !Valid() ||
                   GetPropW(tray,Marker)!=Environment.ProcessId || GetWindowRgn(tray,saved)==0 ||
                   SetWindowRgn(tray,sample,false)==0)return false;
                sample=0;
            }
            try{return PrintWindow(tray,dc,2);}
            finally{
                lock(regionGate){
                    if(ownsRegion && GetPropW(tray,Marker)==Environment.ProcessId && ShellPopup()==tray &&
                       SetWindowRgn(tray,saved,false)!=0)saved=0;
                }
            }
        }finally{if(sample!=0)DeleteObject(sample);if(saved!=0)DeleteObject(saved);}
    }
    // UI Automation supplies geometry only. Never query icon labels.
    async Task ReadButtons(){
        reading=true;
        int sampleY=box.Top;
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
                    b.Offset(-box.Left,-sampleY);cells.Add(b);
                }
                return cells.ToArray();
            });
            if(current!=this || moving || lens==null || !Valid())return;
            int repaired=RepairExtents(items,box.Right-box.Left,box.Bottom-box.Top,scale);
            int extra=!primed && animate && glyphs==null && Environment.TickCount64-opened<290?
                SettleGrid(items,box.Right-box.Left,box.Bottom-box.Top,scale):0;
            if(Aligned(items,box.Right-box.Left,box.Bottom-box.Top,scale)){
                misses=0;
                if(repaired>0 && (!primed || verify))App.Log($"tray corrected {repaired}/{items.Length} oversized bounds");
                if(!primed || verify || !items.SequenceEqual(lens.Cells)){
                    var previous=glyphs;
                    bool cold=previous==null;
                    if(previous!=null && !items.SequenceEqual(lens.Cells) && previous.Rebase(items,scale) is {} adjusted){
                        // Fractional DPI can round the last frame by a pixel.
                        // Move only the contours, never the entire popup.
                        lens.Reset();lens.Cells=items;
                        previous=glyphs=lens.Art=adjusted;
                        if(!SyncMask(true)){Close();return;}
                    }
                    if(previous!=null && items.Length==previous.Count && items.SequenceEqual(lens.Cells) &&
                       await Task.Run(()=>ShellPopup()==tray && previous.Matches(tray,box))){
                        if(current!=this || !Valid())return;
                        lastGrid=(tray,box.Right-box.Left,box.Bottom-box.Top,scale,items,previous);
                        verify=false;
                        primed=true;nextCheck=Environment.TickCount64+1600;
                        App.Log($"tray glyphs={items.Length}/{items.Length} verified warm");
                        return;
                    }
                    if(current!=this || lens==null || !Valid())return;
                    lens.Reset();lens.Cells=items;
                    // One unpainted, tightly cropped 1px calibration rim; no
                    // desktop capture, persistence or per-frame UI Automation.
                    TrayGlyphs? art=null;
                    calibrating=true;
                    try{
                        art=await Task.Run(()=>TrayGlyphs.Capture(tray,box,items,scale,extra,dc=>SampleGlyphs(dc,items,extra)));
                    }catch(Exception ex){App.Log("tray glyph: "+ex.GetType().Name);}
                    finally{calibrating=false;}
                    if(current!=this || lens==null || !Valid())return;
                    if((art==null || art.Count<items.Length) && Environment.TickCount64-opened<310){
                        if(!OnlyHotspot()){Close();return;}
                        nextCheck=Environment.TickCount64+32;return;
                    }
                    glyphs=lens.Art=art;
                    lastGrid=(tray,box.Right-box.Left,box.Bottom-box.Top,scale,items,art);
                    verify=extra>0;
                    primed=true;
                    if(cold && animate && art!=null)Play(false);
                    else if(!SyncMask(true)){Close();return;}
                    App.Log($"tray glyphs={art?.Count??0}/{items.Length} cold={cold} advance={extra}px elapsed={Environment.TickCount64-opened}ms");
                }
                nextCheck=Environment.TickCount64+(extra>0?320:1600);
            }else Retry(items.Length);
        }catch{if(current==this)Retry(-1);}
        finally{reading=false;}
    }
    void Retry(int count){
        if(++misses>=10){lastGrid=default;App.Log($"tray native fallback: grid={count}");Close();return;}
        nextCheck=Environment.TickCount64+26;
    }
    bool RegionFree(){
        if(GetPropW(tray,Marker)!=0)return false;
        var test=CreateRectRgn(0,0,0,0);
        if(test==0)return false;
        try{return GetWindowRgn(tray,test)==0;}finally{DeleteObject(test);}
    }
    public void Dispose(){
        CompositionTarget.Rendering-=TrackPointer;
        StopFrames();watch.Stop();lens?.Dispose();lens=null;
        if(cores!=0){DeleteObject(cores);cores=0;}
        lock(regionGate){
            if(ownsRegion && GetPropW(tray,Marker)==Environment.ProcessId && SetWindowRgn(tray,0,true)!=0)
                RemovePropW(tray,Marker);
            ownsRegion=false;
        }
        glass.Dispose();ink?.Dispose();ink=null;
    }
}
