using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TideDock.Native;
using TideDock.Services;
using static TideDock.Native.Win32;
using Forms=System.Windows.Forms;

namespace TideDock.Views;

// One transparent visual and one GPU-only backdrop per monitor. No capture of the wallpaper.
internal sealed partial class TideBar:IDisposable
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(nint h);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int v);
    [DllImport("user32.dll")]static extern bool PostMessageW(nint h,int msg,nint w,nint l);
    [DllImport("TideGlass.dll")]static extern int GlassCreate(nint window,int w,int h,float scale,out nint result);
    [DllImport("TideGlass.dll")]static extern int GlassResize(nint glass,int w,int h,float scale);
    [DllImport("TideGlass.dll")]static extern int GlassReveal(nint glass,float x,float y,float width,float height,float scale);
    [DllImport("TideGlass.dll")]static extern void GlassClose(nint glass);
    readonly DockPreview preview=new();
    readonly WindowCue cue=new();
    public bool Motion;
    readonly DockSystemZone system;
    readonly DockCatalog catalog;
    readonly Action openMenu,wake;
    readonly HwndSource front;
    readonly FileHover files;
    FileKind fromIsland;
    internal void DragHint(FileKind kinds){
        if(fromIsland==kinds || disposed)return;
        fromIsland=kinds;dirty=true;wake();
    }
    readonly DrawingVisual paint=new(),effects=new(),tray=new();
    Point[] signalCenters=[];
    string playingSource="",playingKey="";
    bool signalsDrawn,hadLinks;
    readonly ContainerVisual root=new();
    readonly GlassTip tooltip=new();
    readonly Desk d;
    [DllImport("gdi32.dll")]static extern bool DeleteObject(nint handle);
    nint back,glass;
    readonly double s;
    const double H=60,Pad=16;
    int first,slots,left,top,w,h,selected=-1,pressed=-1;
    double pitch,icon,tw,sys,width,focus,power;
    bool showing,disposed,dirty=true,sysDirty=true,previewed,wasMoving;
    long hover,leave,completed,pressTime,tipSince;
    double frameTime;
    bool suppressTip,blockCard;
    bool startShown,panelWasOpen,holdStart;
    static int PanelFor(int slot,string? app,string? part)=>slot switch{
        0=>1,-2 when part=="Clock"=>2,>0 when app=="explorer"=>0,_=>-1
    };
    int startTicket;
    internal static bool CanHoverStart(int slot,long elapsed,bool shown,bool blocked,bool down)=>
        slot==0 && elapsed>=250 && !shown && !blocked && !down;
    bool StartDown()=>GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0||GetAsyncKeyState(4)<0||GetAsyncKeyState(27)<0;
    bool PresentStart(bool passive){
        var button=new Int32Rect(left,top,d.Px(Pad+pitch),h);
        return App.Present(1,(d,left+d.Px(Center(0)),top),button,passive);
    }
    internal bool ShowStartFromKey(){
        if(disposed||!showing)return false;
        ++startTicket;
        tooltip.Hide();
        return App.Present(1,(d,left+d.Px(Center(0)),top));
    }
    void QueueStart(){
        int ticket=++startTicket;
        startShown=suppressTip=true;
        tooltip.Hide();
        front.Dispatcher.BeginInvoke(new Action(()=>{
            if(ticket!=startTicket || holdStart || App.VisiblePanel(1,d)!=null)return;
            if(disposed||!showing||!startShown||selected!=0||blockCard||GlassMenu.IsOpen||StartDown()||
                !GetCursorPos(out var pt)||!Near(pt)||WindowFromPoint(pt)!=front.Handle||Hit((pt.X-left)/s)!=0)return;
            PresentStart(true);
        }));
    }
    POINT blockedAt;
    string pressId="";
    double pressX;
    internal LayoutMemory? Layouts {get;init;}
    double mouse=-1;
    nint active;
    DockApp[] apps=[];
    bool AnimateIcons=>Motion && !Arriving && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    readonly Dictionary<string,double> oldPos=new();
    double layoutStart;
    double arrivalMs=DockArrival.Duration;
    bool revealing,skipAperture;
    internal bool Arriving=>arrivalMs<DockArrival.Duration;
    internal bool OnScreen=>showing&&!disposed;
    internal void BeginArrival(){
        if(disposed || !Motion)return;
        Leave();
        power=0;
        oldPos.Clear();cue.Clear();layoutStart=0;
        arrivalMs=0;
        StepArrival(0);
    }
    void RevealShell(){
        if(glass==0 || skipAperture)return;
        if(arrivalMs<480){
            Rect part=DockArrival.Shell(arrivalMs,width,H);
            try{
                if(GlassReveal(glass,(float)(part.X*s),(float)(part.Y*s),
                    (float)(part.Width*s),(float)(part.Height*s),(float)s)>=0){
                    revealing=true;return;
                }
            }catch(EntryPointNotFoundException){ /* Older installed native component. */ }
            skipAperture=true;
        }
        if(!revealing && !skipAperture)return;
        revealing=false;
        if(GlassResize(glass,w,h,(float)s)<0){
            ShowWindow(back,SW_HIDE);GlassClose(glass);glass=0;
        }
    }
    internal void StepArrival(double ms){
        if(!Arriving)return;
        arrivalMs=Motion?Math.Clamp(ms,0,DockArrival.Duration):DockArrival.Duration;
        RevealShell();
        double opacity=DockArrival.Tray(arrivalMs);
        tray.Opacity=opacity;
        tray.Transform=opacity is >0 and <1?new TranslateTransform(0,(1-opacity)*5):null;
        dirty=true;
    }
    Forms.ContextMenuStrip? context;
    string? contextId;
    public Desk Display=>d;
    internal RECT? FreeSide(POINT p)=>OnScreen ? d.FreeSide(p,left,left+w,top) : null;
    internal (Desk Screen,int X,int BarY)? SettingsAnchor(POINT p){
        if(!showing || disposed || p.X<d.X || p.X>=d.Right || p.Y<d.Top || p.Y>=d.Bottom)return null;
        int x=Near(p)?p.X:left+d.Px(sys+system.AnchorX(tw));
        return (d,x,top);
    }
    public bool IsPreview=>preview.IsOpen;
    public bool HasGlass=>glass!=0;
    public int Groups=>apps.Count(a=>a.Windows.Length>1);
    public int Count=>apps.Length+1;
    public string Details=>$"{d.Monitor}:{left},{top},{w}x{h} {Count} slots={slots+1} px={icon*s:0.#} {(glass!=0?"gpu":"solid")} {(showing?"visible":"away")} fileHover={files.Registered}";
    public int ZoomPercent=20,PreviewDelay=335;
    public bool Focus=true,Lens=true,Links=true,Previews=true;
    static readonly Brush tint=Panels.CapsuleGlass.Wash,
        fallback=Frozen(new SolidColorBrush(Color.FromArgb(224,32,33,36))),
        live=Frozen(new SolidColorBrush(Color.FromRgb(94,205,253))),
        dot=Frozen(new SolidColorBrush(Color.FromArgb(156,255,255,255))),
        startBrush=Frozen(new LinearGradientBrush(Color.FromRgb(121,226,255),Color.FromRgb(0,142,242),70));
    static readonly Pen rim=Frozen(new Pen(Panels.CapsuleGlass.Rim,1));
    static readonly Pen focusPen=Frozen(new Pen(Brushes.White,1)),pulsePen=Frozen(new Pen(Brushes.LightCyan,1.4));
    static readonly Pen fileEdge=Frozen(new Pen(live,1.35));
    static readonly Brush fileTint=Frozen(new SolidColorBrush(Color.FromArgb(38,94,205,253)));
    static T Frozen<T>(T item)where T:Freezable{item.Freeze();return item;}
    public TideBar(Desk display,DockCatalog data,Action menu,Action animate){
        d=display;s=d.Scale;catalog=data;openMenu=menu;wake=animate;
        system=new(menu,OpenTray);
        h=d.Px(H);top=d.Bottom-d.Px(64);
        root.Children.Add(paint);root.Children.Add(effects);root.Children.Add(tray);
        // Draw text directly on the glass. A shadow on the whole tray also
        // outlines every glyph in the input indicator, clock and battery.
        TextOptions.SetTextRenderingMode(tray,TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(tray,TextFormattingMode.Display);
        TextOptions.SetTextHintingMode(tray,TextHintingMode.Fixed);
        RenderOptions.SetBitmapScalingMode(paint,BitmapScalingMode.HighQuality);
        front=new HwndSource(new HwndSourceParameters("潮汐坞 · 独立任务栏",1,h){
            PositionX=d.X+1,PositionY=top,WindowStyle=unchecked((int)0x80000000),
            ExtendedWindowStyle=0x08000088,UsesPerPixelOpacity=true
        }){SizeToContent=SizeToContent.Manual,RootVisual=root};
        front.AddHook(Message);
        files=new FileHover(front,FileDragChanged);
        TideDock.Panels.CapsuleGlass.ClearSystemBackdrop(front.Handle);
        front.DpiChanged+=(_,_)=>front.Dispatcher.BeginInvoke(new Action(()=>{
            if(!disposed && showing)Place();
        }));
        front.CompositionTarget.BackgroundColor=Colors.Transparent;
    }
    void FileDragChanged(){
        if(disposed)return;
        ++startTicket;
        pressed=-1;hover=Environment.TickCount64;
        tooltip.Hide();dirty=true;wake();
    }
    // The icon centre and the popup share the painter's cell and actual HWND
    // origin, including after a display handoff or a change in the slot count.
    (Desk Screen,int Center,int Top) TrayAnchor(){
        int offset=d.Px(sys+system.TrayAnchorX(tw));
        return GetWindowRect(front.Handle,out var b)?(d,b.Left+offset,b.Top):(d,left+offset,top);
    }
    internal async void OpenTray(){
        if(disposed || !showing)return;
        if(TrayGlass.ToggleExisting(Motion))return;
        var anchor=TrayAnchor();
        var ok=await TrayFlyout.Show(d,anchor.Center,anchor.Top);
        if(ok==true && !disposed && showing)await TrayGlass.Attach(()=>!disposed && showing,()=> (Focus,Lens,ZoomPercent),Motion,TrayAnchor);
        if(ok==false && !disposed && showing)openMenu();
    }
    internal static (int Slots,double Pitch,double Size,double Width) Fit(double screen,double zone,int count){
        // Keep 55 DIP centres until both sections together span the available width.
        double inner=Math.Max(50,screen-16-Pad*2-zone);
        int n=Math.Clamp(count+1,1,Math.Max(2,(int)(inner/32)));
        double p=Math.Min(55,inner/n);
        return(n-1,p,Math.Min(32,p-8),Pad*2+n*p+zone);
    }
    void Reflow(){
        tw=system.Width(Math.Clamp(d.Width/s*.35,72,284));
        var fit=Fit(d.Width/s,tw,apps.Length);
        slots=fit.Slots;pitch=fit.Pitch;icon=fit.Size;first=Math.Clamp(first,0,apps.Length-slots);
        sys=Pad+(slots+1)*pitch;
        width=fit.Width;
        w=d.Px(width);left=d.X+(d.Width-w)/2;
        if(back==0){
            back=CreateWindowExW(0x082000A8,"STATIC","TideDock · Glass",0x80000000,left,top,w,h,0,0,0,0);
            if(back==0)throw new IOException("glass host");
            try{
                int hr=GlassCreate(back,w,h,(float)s,out glass);
                if(hr<0)App.Log($"glass unavailable 0x{hr:X}");
            }catch(Exception e){App.Log("glass "+e.GetType().Name);}
        }else if(glass!=0 && GlassResize(glass,w,h,(float)s)<0){GlassClose(glass);glass=0;}
        // Neither the glass host nor the WPF surface owns the transparent
        // corners. Rebuild only on layout changes, not on every animation frame.
        ClipCapsule(back);
        ClipCapsule(front.Handle);
        if(Arriving)RevealShell();
        if(showing)Place();
        dirty=sysDirty=true;
    }
    void ClipCapsule(nint hwnd){
        nint region=CreateRoundRectRgn(0,0,w+1,h+1,h,h);
        // The system takes ownership only if SetWindowRgn succeeds.
        if(region!=0 && SetWindowRgn(hwnd,region,showing)==0)DeleteObject(region);
    }
    void Place(){
        const uint flags=SWP_NOACTIVATE|0x40;
        if(glass!=0 && !SetWindowPos(back,-1,left,top,w,h,flags))throw new IOException("backdrop placement");
        if(!SetWindowPos(front.Handle,-1,left,top,w,h,flags))throw new IOException("bar placement");
        // HwndSource is per-monitor aware; all drawing and hit tests share this transform.
        var matrix=front.CompositionTarget.TransformFromDevice;
        matrix.Scale(s,s);root.Transform=new MatrixTransform(matrix);
        dirty=sysDirty=true;
    }
    public void Visible(bool on){
        if(on==showing)return;
        showing=on;
        if(on){Place();wake();}
        else{
            files.Cancel();
            cue.Clear();
            StepArrival(DockArrival.Duration);
            Leave();
            ShowWindow(front.Handle,SW_HIDE);
            if(back!=0)ShowWindow(back,SW_HIDE);
        }
    }
    public void Update(DockApp[] items,bool force=false){
        // A live preview owns its drag target. Defer reordering until mouse-up,
        // even if an unrelated application opens or closes during the gesture.
        if(preview.IsDragging || files.Active || preview.FileOver)return;
        bool layout=back==0||!items.Select(a=>a.Id).SequenceEqual(apps.Select(a=>a.Id));
        bool redraw=force||layout;
        long now=Environment.TickCount64;
        if(!layout){
            for(int i=0;i<items.Length;i++){
                if(apps[i].Progress!=items[i].Progress || !apps[i].Windows.SequenceEqual(items[i].Windows) || apps[i].Icon!=items[i].Icon){
                    if(AnimateIcons && items[i].Windows.Length>apps[i].Windows.Length)
                        cue.Begin(items[i].Id,0,WindowCue.Kind.Launch,WindowCue.Now);
                    if(selected>0 && i==first+selected-1 && !apps[i].Windows.SequenceEqual(items[i].Windows)){
                        preview.Hide();previewed=false;hover=now;
                    }
                    redraw=true;
                }
            }
        }else{
            oldPos.Clear();
            if(back!=0 && !Arriving && SystemParameters.ClientAreaAnimation){
                for(int i=0;i<slots;i++)oldPos[apps[i+first].Id]=left/s+Center(i+1);
                if(AnimateIcons)foreach(var item in items)if(!apps.Any(a=>a.Id==item.Id))
                    cue.Begin(item.Id,0,WindowCue.Kind.Launch,WindowCue.Now);
                layoutStart=DockMotionClock.Milliseconds;
            }
            Leave();
        }
        apps=items;
        if(layout)Reflow();
        if(redraw){dirty=true;wake();}
    }
    public void Refresh(){
        if(system.Refresh()){
            if(tw!=system.Width(Math.Clamp(d.Width/s*.35,72,284)))Reflow();
            sysDirty=true;wake();
        }
    }
    public void Finish(long now){if(now>0)completed=now;dirty=true;wake();}
    double Center(int slot)=>Pad+(slot+.5)*pitch;
    int Hit(double x)=>x<Pad?0:x>=sys?-2:Math.Clamp((int)((x-Pad)/pitch),0,slots);
    DockApp? At(int slot)=>slot>0 && slot<=slots?apps[first+slot-1]:null;
    void Leave(){
        startTicket++;
        startShown=false;
        selected=-1;pressed=-1;previewed=false;mouse=-1;leave=0;suppressTip=false;tooltip.Hide();
        preview.Hide();dirty=sysDirty=true;
    }
    // Rendering stops when the lens reaches equilibrium. The existing 90 ms
    // housekeeping pulse must still dismiss a card after a fast mouse exit.
    public void CheckCards(long now,POINT p,bool cursorOk,bool changed){
        cue.Expire(WindowCue.Now);
        if(fromIsland!=FileKind.None && (GetAsyncKeyState(1)>=0 || GetAsyncKeyState(27)<0))DragHint(FileKind.None);
        files.CheckHeld();
        if(!cursorOk)files.Cancel();
        // A stationary lens stops rendering, even if focus blocked a tooltip.
        if(blockCard && cursorOk && !Near(p))blockCard=false;
        if(holdStart && cursorOk && (!Near(p)||Hit((p.X-left)/s)!=0))holdStart=false;
        if(disposed || (!preview.IsOpen && !tooltip.IsOpen && selected==-1))return;
        if(preview.IsDragging && cursorOk && !changed && !GlassMenu.IsOpen)return;
        bool invalid=preview.IsOpen && preview.Stale;
        bool dismiss=!showing || changed || !cursorOk || GlassMenu.IsOpen || invalid || GetAsyncKeyState(27)<0;
        if(!dismiss && ((Near(p) && (files.Active || WindowFromPoint(p)==front.Handle)) || preview.Contains(p.X,p.Y))){
            leave=0;
            if(tooltip.IsOpen && now-tipSince>=4500){tooltip.Hide();suppressTip=true;}
            return;
        }
        if(leave==0)leave=now;
        if(!dismiss && now-leave<(preview.IsOpen?245:65))return;
        if(dismiss && cursorOk && Near(p)){blockCard=true;blockedAt=p;}
        Leave();hover=now;wake();
    }
    public bool Near(POINT p){
        if(!showing || p.X<left || p.X>=left+w || p.Y<top || p.Y>=top+h)return false;
        double r=h*.5,x=p.X-left+.5,dy=p.Y-top+.5-r;
        double dx=Math.Max(0,r-Math.Min(x,w-x));
        return dx*dx+dy*dy<=r*r;
    }
    public void Invalidate(){Leave();wake();}
    public bool Render(long now,POINT p,nint fg,ISet<string> busy,DockSignals signals){
        if(!showing||disposed)return false;
        if(active!=fg){active=fg;dirty=true;}
        double stamp=DockMotionClock.Milliseconds;
        double elapsed=stamp-frameTime;
        frameTime=stamp;
        // No preview or Start flyout just because a slot passes under the cursor.
        files.CheckHeld();
        bool inside=!Arriving && Near(p) && (files.Active || WindowFromPoint(p)==front.Handle) && !GlassMenu.IsOpen;
        if(pressed!=-1 && now-pressTime>250 && GetAsyncKeyState(1)>=0 && GetAsyncKeyState(2)>=0){
            pressed=-1;dirty=true;
        }
        if(blockCard && (!inside || Math.Abs(p.X-blockedAt.X)+Math.Abs(p.Y-blockedAt.Y)>5))blockCard=false;
        bool overPreview=preview.Contains(p.X,p.Y);
        if(files.Active && (!inside || overPreview))files.Reset();
        int pick=-1;
        if(inside && !overPreview){
            leave=0;
            var x=(p.X-left)/s;
            pick=Hit(x);
            if(selected!=pick){
                startShown=false;
                suppressTip=false;
                preview.Hide();previewed=false;tooltip.Hide();
                selected=pick;hover=now;dirty=sysDirty=true;
            }
            if(pick==-2 && Math.Abs(mouse-x)>.1){
                sysDirty=true;
                if(system.ActionId(mouse-sys,tw)!=system.ActionId(x-sys,tw)){hover=now;suppressTip=false;tooltip.Hide();}
            }
            mouse=x;
            DockApp? item=At(pick);
            if(GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0)hover=now;
            if(files.Active){
                // Never launch a pin, open Start or toggle-minimize during a drag.
                // A group is a choice, not permission to pick the first window.
                var windows=item?.Windows ?? Array.Empty<nint>();
                double previous=files.Progress;
                if(files.Advance(pick,windows.Length>0?windows[0]:0,stamp,FileHover.IconDelay)){
                    if(windows.Length==1){
                        preview.Hide();
                        Switch(windows[0],false);
                    }else{
                        preview.Show(windows,left+d.Px(Center(pick)),top,d.X,d.Right);
                        previewed=true;
                    }
                }
                if(previous!=files.Progress)dirty=true;
            }else if(pick==0 && CanHoverStart(pick,now-hover,startShown||holdStart,blockCard,StartDown())){
                QueueStart();
            }else if(!blockCard && Previews && !previewed && item!=null && item.Windows.Length>0 && now-hover>=PreviewDelay){
                preview.Show(item.Windows,left+d.Px(Center(pick)),top,d.X,d.Right);
                previewed=true;
            }else if(!blockCard && !preview.IsOpen && now-hover>=(Previews && item?.Windows.Length>0?Math.Max(560,PreviewDelay+60):560) && !suppressTip && !tooltip.IsOpen){
                string tip=pick==-2?system.Hint(x-sys,tw):pick==0?"开始":item?.Label??"";
                if(tip.Length>0){
                    try{tipSince=now;tooltip.Show(d,tip,pick<0?p.X:left+d.Px(Center(pick)),top);}
                    catch(Exception ex){App.Log("tip "+ex.Message);tooltip.Hide();hover=now+4000;}
                }
            }
        }else if(overPreview){
            leave=0;tooltip.Hide();
            var destination=preview.FilePick(p,stamp);
            if(destination!=0){
                preview.Hide();
                Switch(destination,false);
            }
        }
        else if(selected!=-1||preview.IsOpen){
            if(leave==0)leave=now;
            if(now-leave>(preview.IsOpen?245:65))Leave();
        }
        if(pick!=0)holdStart=false;
        bool hot=selected>=0 && (inside || overPreview);
        double target=hot?1:0;
        if(Math.Abs(target-power)>.001 || (hot && Math.Abs(mouse-focus)>.02)){
            if(power==0)focus=mouse;
            double step=SystemParameters.ClientAreaAnimation?DockMotionClock.Step(elapsed):1;
            power+=(target-power)*step;
            if(hot)focus+=(mouse-focus)*step;
            if(Math.Abs(target-power)<.001)power=target;
            if(hot && Math.Abs(mouse-focus)<.02)focus=mouse;
            dirty=true;
        }
        if(sysDirty){
            using var panel=tray.RenderOpen();
            system.Draw(panel,sys,0,tw,H,selected==-2?mouse-sys:-100,s);
            sysDirty=false;
        }
        if(Links){
            var source=signals.PlayingProcess;
            if(playingSource!=source){playingSource=source;playingKey=DockLayout.Canon(source);}
        }
        if(stamp-completed>=900)completed=0;
        if(cue.Active && !AnimateIcons)cue.Clear();
        bool pose=cue.Active || layoutStart>0;
        if(dirty || pose || wasMoving || hadLinks!=Links){
            Draw(now,busy,signals,playingKey);
            dirty=false;hadLinks=Links;
        }
        wasMoving=pose;
        // Playback meters and agent activity run at compositor cadence without
        // recording the glass, every icon, progress bar and label each frame.
        bool activity=Links && !Arriving && DrawSignals(stamp,busy,signals,playingKey);
        if(!activity && signalsDrawn){using var clear=effects.RenderOpen();}
        signalsDrawn=activity;
        bool moving=pose || activity;
        bool waiting=inside && (files.Active || !tooltip.IsOpen && !preview.IsOpen && now-hover<Math.Max(650,PreviewDelay+150));
        return waiting || selected!=-1 && !inside || preview.IsOpen || Math.Abs(target-power)>.001 ||
               hot && Math.Abs(mouse-focus)>.02 || moving;
    }
    internal static (double Zoom,double Shift,double Rise) LensAt(double distance,double force){
        var t=Math.Clamp(Math.Abs(distance)/100,0,1);
        double amount=force*.5*(1+Math.Cos(Math.PI*t));
        return(1+.20*amount,Math.Sign(distance)*4.1*Math.Sin(t*Math.PI)*force,-4.8*amount);
    }
    internal static void DrawFocus(DrawingContext dc,double cx,double cy,double pitch,double opacity,double ratio=1){
        dc.PushOpacity(Math.Clamp(opacity,0,1)*.17);
        dc.DrawRoundedRectangle(null,focusPen,
            new Rect(cx-pitch*.43,cy-24*ratio,pitch*.86,48*ratio),17*ratio,17*ratio);
        dc.Pop();
    }
    bool Working(string key,ISet<string> busy){
        if(busy.Contains(key))return true;
        if(key!="terminal" || !busy.Contains("claude"))return false;
        foreach(var item in apps)if(item.Key=="claude")return false;
        return true;
    }
    bool DrawSignals(double stamp,ISet<string> busy,DockSignals signals,string player){
        DrawingContext? frame=null;
        long chatAt=signals.WeChatAt;
        try{
            for(int j=1;j<=slots;j++){
                if(At(j) is not {} app)continue;
                bool working=Working(app.Key,busy);
                if(!working && !(app.Key=="codex" && completed>0) &&
                    !(app.Key=="wechat" && chatAt>0 && stamp-chatAt is >=0 and <900) &&
                    !(player!="" && app.Key==player))continue;
                var p=signalCenters[j];
                DrawSignal(frame??=effects.RenderOpen(),app,p.X,p.Y,stamp,working,chatAt,signals,player);
            }
            return frame!=null;
        }finally{frame?.Close();}
    }
    void DrawSignal(DrawingContext dc,DockApp app,double cx,double cy,double stamp,bool working,long chatAt,DockSignals signals,string player){
        if(working){
            double t=stamp%1600/1600d;
            double radius=Math.Min(18,pitch*.42);
            dc.DrawRoundedRectangle(dot,null,new Rect(cx-radius,H-4,radius*2,1.25),1,1);
            dc.DrawRoundedRectangle(live,null,new Rect(cx-radius+(radius*2-10)*t,H-4.6,10,2),1,1);
        }
        if(app.Key=="codex"&&completed>0){
            double t=Math.Clamp((stamp-completed)/900d,0,1);
            dc.PushOpacity(1-t);for(int dir=-1;dir<=1;dir+=2)dc.DrawEllipse(live,null,new Point(cx+dir*(1-t)*15,H-7),2,2);dc.Pop();
        }
        if(app.Key=="wechat" && chatAt>0 && stamp-chatAt is >=0 and <900){
            double t=Math.Clamp((stamp-chatAt)/900d,0,1);
            dc.PushOpacity(1-t);dc.DrawEllipse(null,pulsePen,new Point(cx,cy),12+15*t,12+15*t);dc.Pop();
        }
        if(player!="" && app.Key==player){
            for(int q=0;q<5;q++){
                double level=2+signals.Peak*(6+3*Math.Sin(stamp*.016+q*1.6));
                dc.DrawRoundedRectangle(live,null,new Rect(cx-9+q*4,H-4-level,2,level),1,1);
            }
        }
    }
    void Draw(long now,ISet<string> busy,DockSignals signals,string player){
        using var dc=paint.RenderOpen();
        bool growing=arrivalMs<480 && (glass==0 || !skipAperture);
        Rect shell=growing?DockArrival.Shell(arrivalMs,width,H):new Rect(0,0,width,H);
        dc.DrawRoundedRectangle(glass==0?fallback:tint,rim,Rect.Inflate(shell,-.5,-.5),shell.Height*.5,shell.Height*.5);
        if(growing)dc.PushClip(new RectangleGeometry(shell,shell.Height*.5,shell.Height*.5));
        double stamp=DockMotionClock.Milliseconds;
        if(layoutStart>0 && stamp-layoutStart>=240){layoutStart=0;oldPos.Clear();}
        if(signalCenters.Length<=slots)signalCenters=new Point[slots+1];
        long iconTime=cue.Active?WindowCue.Now:0;
        for(int j=0;j<=slots;j++){
            double cx=Center(j),cy=H*.5-1;
            var wave=Arriving?DockArrival.Icon(arrivalMs,cx*2/width-1):default;
            if(Arriving && wave.Opacity<=0)continue;
            using var reveal=Arriving?new DockArrival.Slot(dc,cx,cy,wave.Scale,wave.Offset,wave.Opacity):default;
            var app=At(j);
            if(app!=null && layoutStart>0 && oldPos.TryGetValue(app.Id,out double from))
                cx+=(from-left/s-cx)*Math.Pow(1-(stamp-layoutStart)/240d,3);
            double dist=cx-focus;
            var lens=LensAt(dist,power);
            double size=icon;
            if(Lens && power>0){
                double strength=ZoomPercent/20d;
                size*=1+(lens.Zoom-1)*strength;cx+=lens.Shift*strength;cy+=lens.Rise;
            }
            if(Focus && power>0 && Math.Abs(dist)<pitch*.95){
                DrawFocus(dc,cx,29,pitch,power*Math.Max(0,1-Math.Abs(dist)/pitch));
            }
            if((files.Active || fromIsland!=FileKind.None) && app is {Windows.Length:>0} && FileAffinity.Fits(files.Kinds|fromIsland,app.Key)){
                double edge=Math.Min(46,pitch-3);
                dc.DrawRoundedRectangle(fileTint,fileEdge,new Rect(cx-edge*.5,5,edge,48),Math.Min(16,edge*.45),16);
            }
            if(pressed==j && now-pressTime<750)size*=.91;
            if(j>0 && selected==j && pressed>0 && pressed!=j && Layouts?.Ready==true &&
               Math.Abs(mouse-pressX)>6 && GetAsyncKeyState(1)<0){
                double edge=Center(j)+(j>pressed?1:-1)*pitch*.5;
                dc.DrawRoundedRectangle(live,null,new Rect(edge-1,14,2,H-28),1,1);
            }
            double x=cx-size/2,y=cy-size/2;
            // Fractional motion between frames, pixel-snapped at rest.
            if(layoutStart==0 && (power<=0 || Math.Abs(dist)>=100)){
                x=Math.Round(x*s)/s;y=Math.Round(y*s)/s;
            }
            if(iconTime!=0 && app!=null && pressed!=j){
                var pose=cue.At(app.Id,iconTime);
                // Pixel-align the rest position only. Keep fractional movement
                // at high refresh rates and clear the edge at maximum zoom.
                double delta=size*(pose.Scale-1);
                x-=delta*.5;
                size+=delta;
                y=Math.Clamp(y+pose.Y-delta*.5,1,H-size-1);
            }
            if(j==0){
                double a=(size-1.35)/2;
                for(int k=0;k<4;k++)dc.DrawRoundedRectangle(startBrush,null,new Rect(x+(k%2)*(size-a),y+(k/2)*(size-a),a,a),.75,.75);
                continue;
            }
            if(app==null)continue;
            if(app.Icon!=null)dc.DrawImage(app.Icon,new Rect(x,y,size,size));
            else{
                var txt=new FormattedText(app.Label.Length>0?app.Label[..1]:"·",CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"),size*.6,Brushes.White,s);
                dc.DrawText(txt,new Point(x+(size-txt.Width)*.5,y+(size-txt.Height)*.5));
            }
            if(app.Windows.Length>0){
                double a=app.Windows.Length>1?9:4.5;
                bool dwell=selected==j && files.Progress>0;
                if(dwell)a+=(Math.Min(30,pitch*.65)-a)*(AnimateIcons?files.Progress:1);
                dc.DrawRoundedRectangle(dwell||app.Windows.Contains(active)?live:dot,null,new Rect(cx-a*.5,H-9,a,4.2),2.1,2.1);
            }
            if(!Links)continue;
            DrawNotice(dc,app,x,y,size,pitch,s);
            signalCenters[j]=new Point(cx,cy);
            // The entrance clip and per-icon transforms belong to the base visual.
            if(Arriving)DrawSignal(dc,app,cx,cy,stamp,Working(app.Key,busy),signals.WeChatAt,signals,player);
            if(app.Progress is double value && value>=0 && value<1){
                double span=Math.Min(34,pitch-6);
                dc.DrawRoundedRectangle(live,null,new Rect(cx-span/2,H-5,span*value,2.4),1,1);
            }
        }
        if(!Arriving && slots<apps.Length){
            if(first>0)dc.DrawEllipse(dot,null,new Point(Pad+pitch,30),2,2);
            if(first+slots<apps.Length)dc.DrawEllipse(dot,null,new Point(sys-3,30),2,2);
        }
        if(growing)dc.Pop();
    }
    internal void WindowChanged(nint target,bool restore,long at,bool pressedHere=false){
        if(disposed || !showing || !AnimateIcons)return;
        var app=Array.Find(apps,a=>a.Windows.Contains(target));
        if(app==null)return;
        var action=restore?WindowCue.Kind.Restore:WindowCue.Kind.Minimize;
        if(cue.Begin(app.Id,target,action,at,pressedHere)){dirty=true;wake();}
    }
    void Switch(nint target,bool toggle){
        if(toggle && GetCursorPos(out var point)){
            blockCard=true;blockedAt=point;
        }
        var result=TaskWindow.Switch(target,toggle);
        if(result is {} action)
            WindowChanged(target,action==WindowCue.Kind.Restore,WindowCue.Now,toggle);
        // Opening the group preview or minimizing a foreground window isn't a read.
        if(result!=WindowCue.Kind.Minimize && (result==WindowCue.Kind.Restore || GetForegroundWindow()==target)
            && Array.Find(apps,a=>a.Windows.Contains(target)) is {} opened)App.ReadNotices(opened);
    }
    [DllImport("user32.dll")]static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")]static extern nint GetLastActivePopup(nint h);
    void MoveIcon(string source,string target){
        if(disposed || Layouts?.Ready!=true || !apps.Any(a=>a.Id==source) || !apps.Any(a=>a.Id==target))return;
        Update(Layouts.Reorder(d,apps,source,target));
        wake();
    }
    static void LaunchExplorer(){
        try{
            string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using var launch=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                System.IO.Path.Combine(windows,"explorer.exe")){UseShellExecute=true});
        }catch(Exception ex){App.Log("explorer "+ex.GetType().Name);}
    }
    void AppMenu(DockApp item){
        if(contextId==item.Id && GlassMenu.DismissSame(context))return;
        contextId=item.Id;
        context?.Dispose();var menu=context=new Forms.ContextMenuStrip{ShowImageMargin=false};
        if(item.Key=="explorer"){
            menu.Items.Add("潮汐坞文件",null,(_,_)=>App.Present(0));
            menu.Items.Add("潮汐栖境 · 桌面组件",null,(_,_)=>App.OpenSpace());
            menu.Items.Add("环形收纳",null,(_,_)=>App.OpenOrbit());
            menu.Items.Add("Windows 原版",null,(_,_)=>LaunchExplorer());
            menu.Items.Add(App.PreferExplorer?"左键改用潮汐坞":"左键改用 Windows 原版",null,(_,_)=>App.FlipExplorer());
        }else menu.Items.Add(item.Label,null,(_,_)=>catalog.Launch(item));
        if(Layouts?.Ready==true){
            int i=Array.FindIndex(apps,a=>a.Id==item.Id);
            if(i>0){
                var prev=apps[i-1].Id;
                menu.Items.Add("向左移一位",null,(_,_)=>MoveIcon(item.Id,prev));
            }
            if(i>=0 && i<apps.Length-1){
                var next=apps[i+1].Id;
                menu.Items.Add("向右移一位",null,(_,_)=>MoveIcon(item.Id,next));
            }
        }
        if(item.Windows.Length>0)App.FrostOption(menu,item.Windows[0]);
        for(int i=0;i<item.Windows.Length;i++){
            nint target=item.Windows[i];
            string label=IsIconic(target)?"还原窗口":"切换窗口";
            if(item.Windows.Length>1)label+=" "+(i+1);
            menu.Items.Add(label,null,(_,_)=>Switch(target,false));
        }
        if(item.Windows.Length!=0)menu.Items.Add(new Forms.ToolStripSeparator());
        TaskEndTarget.AddActions(menu,item.Windows);
        for(int i=0;i<item.Windows.Length;i++){
            nint target=item.Windows[i];GetWindowThreadProcessId(target,out uint pid);
            var chars=new char[65];int len=GetWindowTextW(target,chars,chars.Length);
            string label=item.Windows.Length==1?"关闭窗口":$"关闭 {i+1} · "+new string(chars,0,Math.Min(len,16));
            menu.Items.Add(label,null,(_,_)=>RequestClose(target,pid));
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("潮汐坞设置",null,(_,_)=>openMenu());
        try{GlassMenu.Show(menu,top);}
        catch(Exception ex){GlassMenu.Dismiss();App.Log("app menu fallback "+ex.Message);menu.Show(Forms.Cursor.Position);}
    }
    nint Message(nint hwnd,int msg,nint wp,nint lp,ref bool handled){
        if(msg==0x21){handled=true;return 3;}
        if(!showing||disposed)return 0;
        if(msg==0x200){wake();return 0;}
        if(Arriving && msg is 0x201 or 0x203 or 0x204 or 0x207 or 0x20a){
            StepArrival(DockArrival.Duration);wake();
        }
        if(msg==0x20a && preview.IsOpen && !preview.IsDragging && At(selected)?.Windows.Length>1){
            preview.Wheel(unchecked((short)((long)wp>>16)));handled=true;return 0;
        }
        if(msg==0x20a && slots<apps.Length){
            int dir=Math.Sign(unchecked((short)((long)wp>>16)));
            first=Math.Clamp(first-dir,0,apps.Length-slots);Leave();wake();handled=true;return 0;
        }
        // Some HWND classes report the second button down as WM_LBUTTONDBLCLK.
        if(msg==0x203){
            int clicked=Hit(unchecked((short)lp)/s);
            if(clicked<=0 || At(clicked)?.Key=="explorer")msg=0x201;
        }
        if(msg is not (0x201 or 0x202 or 0x205 or 0x208))return 0;
        handled=true;
        try{
            double x=unchecked((short)lp)/s;
            var slot=Hit(x);var item=At(slot);tooltip.Hide();
            long now=Environment.TickCount64;
            if(msg==0x201){
                pressX=x;
                if(slot==0)startTicket++;
                var part=slot==-2?system.ActionId(x-sys,tw):null;
                panelWasOpen=App.VisiblePanel(PanelFor(slot,item?.Key,part),d)!=null;
                if(slot==-2)system.Pressed(part,d,left+d.Px(sys),tw,top);
                pressed=slot;pressId=slot==-2?system.ActionId(x-sys,tw):item?.Id??"";pressTime=now;dirty=true;wake();return 0;
            }
            bool valid=pressed==slot && pressId==(slot==-2?system.ActionId(x-sys,tw):item?.Id??"");
            bool reorder=msg==0x202 && pressed>0 && slot>0 && pressed!=slot && At(pressed)?.Id==pressId &&
                Math.Abs(x-pressX)>6 && item!=null && Layouts?.Ready==true;
            pressed=-1;dirty=true;hover=now;wake();
            if(reorder){preview.Hide();previewed=false;MoveIcon(pressId,item!.Id);return 0;}
            if(msg==0x202 && !valid)return 0;
            if(msg==0x202 && item!=null && item.Windows.Length>0){
                var live=item.Windows.Where(DockCatalog.TaskSurface).ToArray();
                if(live.Length!=item.Windows.Length){
                    preview.Hide();previewed=false;
                    // Never launch a replacement from a stale two-window click.
                    if(live.Length==0)return 0;
                    item=item with{Windows=live};
                }
            }
            preview.Hide();previewed=false;
            if(msg==0x202){
                int panel=PanelFor(slot,item?.Key,pressId);
                if(panel>=0 && (panel!=0 || App.PreferExplorer==(GetAsyncKeyState(0x10)<0))){
                    if(panel==1)holdStart=startShown=suppressTip=true;
                    // Snapshot on mouse-down as well: focus can move before button-up.
                    var activePanel=App.VisiblePanel(panel,d);
                    if(panelWasOpen || activePanel!=null){activePanel?.Dismiss();return 0;}
                    if(panel==1){if(!PresentStart(false))DockSystemZone.StartMenu();return 0;}
                    if(App.Present(panel,(d,left+d.Px(x),top)))return 0;
                }
            }
            if(slot==-2){
                if(msg==0x208)return 0;
                system.Click(x-sys,tw,msg==0x205,d,left+d.Px(sys),top,Motion);
            }else if(msg==0x205){
                if(item!=null)AppMenu(item);else openMenu();
            }else if(item!=null){
                if(msg==0x202 && item.Key=="systemsettings" && item.Windows.Length==0 && App.Present(3))return 0;
                if(msg==0x208 || item.Windows.Length==0){
                    if(AnimateIcons)cue.Begin(item.Id,0,WindowCue.Kind.Launch,WindowCue.Now,msg==0x202);
                    if(item.Key=="explorer")LaunchExplorer();else catalog.Launch(item);
                }
                else if(item.Windows.Length==1)Switch(item.Windows[0],true);
                else{
                    preview.Show(item.Windows,left+d.Px(Center(slot)),top,d.X,d.Right);
                    selected=slot;previewed=true;
                }
            }
        }catch(Exception e){App.Log("click "+e.GetType().Name);}
        return 0;
    }
    internal static void RequestClose(nint target,uint pid){
        if(pid==0 || GetWindowThreadProcessId(target,out uint id)==0 || id!=pid || !IsWindowVisible(target))return;
        if(!IsWindowEnabled(target)){if(!ModalRecovery.Reveal(target))SetForegroundWindow(GetLastActivePopup(target));return;}
        if(!PostMessageW(target,0x112,0xF060,0))App.Log("close request declined by window");
    }
    public void Dispose(){
        if(disposed)return;disposed=true;
        Visible(false);Leave();if(context!=null)GlassMenu.Dismiss(context);
        cue.Clear();tooltip.Dispose();context?.Dispose();preview.Dispose();system.Dispose();
        files.Dispose();front.RemoveHook(Message);front.Dispose();
        if(glass!=0){GlassClose(glass);glass=0;}
        if(back!=0){DestroyWindow(back);back=0;}
    }
}
