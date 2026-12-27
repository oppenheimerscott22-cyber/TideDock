using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TideDock.Native;
using TideDock.Services;
using static TideDock.Native.Win32;
using Forms=System.Windows.Forms;

namespace TideDock.Views;

// One transparent visual and one GPU-only backdrop per monitor. No capture of the wallpaper.
internal sealed class TideBar:IDisposable
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(nint h);
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(nint h,uint how);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int v);
    [DllImport("user32.dll")]static extern bool PostMessageW(nint h,int msg,nint w,nint l);
    [DllImport("TideGlass.dll")]static extern int GlassCreate(nint window,int w,int h,float scale,out nint result);
    [DllImport("TideGlass.dll")]static extern int GlassResize(nint glass,int w,int h,float scale);
    [DllImport("TideGlass.dll")]static extern void GlassClose(nint glass);
    readonly DockPreview preview=new();
    readonly WindowCue cue=new();
    public bool Motion;
    readonly DockSystemZone system;
    readonly DockCatalog catalog;
    readonly Action openMenu,wake;
    readonly HwndSource front;
    readonly DrawingVisual paint=new(),tray=new();
    readonly ContainerVisual root=new();
    readonly GlassTip tooltip=new();
    readonly Desk d;
    BottomMargin? margin;
    nint back,glass;
    readonly double s;
    const double H=60,Pad=16;
    int first,slots,left,top,w,h,selected=-1,pressed=-1;
    double pitch,icon,tw,sys,width,focus,power;
    bool showing,enabled,disposed,dirty=true,sysDirty=true,previewed,wasMoving;
    long hover,leave,completed,pressTime,frameTime,tipSince;
    bool suppressTip,blockCard;
    bool startShown;
    internal static bool CanHoverStart(int slot,long elapsed,bool shown,bool blocked,bool down)=>
        slot==0 && elapsed>=250 && !shown && !blocked && !down;
    bool StartDown()=>GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0||GetAsyncKeyState(4)<0||GetAsyncKeyState(27)<0;
    bool PresentStart(bool passive){
        var button=new Int32Rect(left,top,d.Px(Pad+pitch),h);
        return App.Present(1,(d,left+d.Px(Center(0)),top),button,passive);
    }
    void QueueStart(){
        startShown=suppressTip=true;
        tooltip.Hide();
        front.Dispatcher.BeginInvoke(new Action(()=>{
            if(disposed||!showing||!startShown||selected!=0||blockCard||GlassMenu.IsOpen||StartDown()||
                !GetCursorPos(out var pt)||!Near(pt)||WindowFromPoint(pt)!=front.Handle||Hit((pt.X-left)/s)!=0)return;
            PresentStart(true);
        }));
    }
    POINT blockedAt;
    string pressId="";
    double mouse=-1;
    nint active;
    DockApp[] apps=[];
    readonly Dictionary<string,long> launch=new();
    readonly Dictionary<string,double> oldPos=new();
    long layoutStart;
    Forms.ContextMenuStrip? context;
    public Desk Display=>d;
    internal (Desk Screen,int X,int BarY)? SettingsAnchor(POINT p){
        if(!showing || disposed || p.X<d.X || p.X>=d.Right || p.Y<d.Top || p.Y>=d.Bottom)return null;
        int x=Near(p)?p.X:left+d.Px(sys+system.AnchorX(tw));
        return (d,x,top);
    }
    public bool IsPreview=>preview.IsOpen;
    public bool HasGlass=>glass!=0;
    public int Groups=>apps.Count(a=>a.Windows.Length>1);
    public int Count=>apps.Length+1;
    public string Details=>$"{d.Monitor}:{left},{top},{w}x{h} {Count} slots={slots+1} px={icon*s:0.#} {(glass!=0?"gpu":"solid")} {(showing?"visible":"away")}";
    public int ZoomPercent=20,PreviewDelay=335;
    public bool Focus=true,Lens=true,Links=true,Previews=true;
    static readonly Brush tint=Frozen(new SolidColorBrush(Color.FromArgb(0x14,9,9,9))),
        fallback=Frozen(new SolidColorBrush(Color.FromArgb(224,32,33,36))),
        live=Frozen(new SolidColorBrush(Color.FromRgb(94,205,253))),
        dot=Frozen(new SolidColorBrush(Color.FromArgb(156,255,255,255))),
        startBrush=Frozen(new LinearGradientBrush(Color.FromRgb(121,226,255),Color.FromRgb(0,142,242),70));
    static readonly Pen rim=MakeRim();
    static T Frozen<T>(T item)where T:Freezable{item.Freeze();return item;}
    static Pen MakeRim(){
        var b=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(0,1)};
        foreach(var (v,t,a) in new[]{(224,0d,105),(112,.1,112),(80,.25,112),(41,.5,112),(80,.75,112),(112,.9,112),(208,1d,101)})
            b.GradientStops.Add(new(Color.FromArgb((byte)a,(byte)v,(byte)v,(byte)v),t));
        return Frozen(new Pen(b,1));
    }
    public TideBar(Desk display,DockCatalog data,Action menu,Action animate){
        d=display;s=d.Scale;catalog=data;openMenu=menu;wake=animate;
        system=new(menu,OpenTray);
        h=d.Px(H);top=d.Bottom-d.Px(64);
        root.Children.Add(paint);root.Children.Add(tray);
        tray.Effect=Frozen(new DropShadowEffect{BlurRadius=3.2,ShadowDepth=0,Color=Colors.Black,Opacity=.92});
        RenderOptions.SetBitmapScalingMode(paint,BitmapScalingMode.HighQuality);
        front=new HwndSource(new HwndSourceParameters("潮汐坞 · 独立任务栏",1,h){
            PositionX=d.X+1,PositionY=top,WindowStyle=unchecked((int)0x80000000),
            ExtendedWindowStyle=0x08000088,UsesPerPixelOpacity=true
        }){SizeToContent=SizeToContent.Manual,RootVisual=root};
        front.AddHook(Message);
        front.CompositionTarget.BackgroundColor=Colors.Transparent;
    }
    internal async void OpenTray(){
        if(disposed || !showing)return;
        var ok=await TrayFlyout.Show(d,left+d.Px(sys+18),top);
        if(ok==true && !disposed && showing)await TrayGlass.Attach(()=>!disposed && showing,()=> (Focus,Lens,ZoomPercent));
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
        if(showing)Place();
        dirty=sysDirty=true;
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
    public void Enable(bool on){
        if(on==enabled)return;
        enabled=on;
        if(on)margin=new BottomMargin(d);
        else{margin?.Dispose();margin=null;Visible(false);}
    }
    public void Visible(bool on){
        if(on==showing)return;
        showing=on;
        if(on){Place();wake();}
        else{
            Leave();
            ShowWindow(front.Handle,SW_HIDE);
            if(back!=0)ShowWindow(back,SW_HIDE);
        }
    }
    public void Update(DockApp[] items,bool force=false){
        // A live preview owns its drag target. Defer reordering until mouse-up,
        // even if an unrelated application opens or closes during the gesture.
        if(preview.IsDragging)return;
        bool layout=back==0||!items.Select(a=>a.Id).SequenceEqual(apps.Select(a=>a.Id));
        bool redraw=force||layout;
        long now=Environment.TickCount64;
        if(!layout){
            for(int i=0;i<items.Length;i++){
                if(apps[i].Progress!=items[i].Progress || !apps[i].Windows.SequenceEqual(items[i].Windows) || apps[i].Icon!=items[i].Icon){
                    if(items[i].Windows.Length>apps[i].Windows.Length)launch[items[i].Id]=now;
                    if(selected>0 && i==first+selected-1 && !apps[i].Windows.SequenceEqual(items[i].Windows)){
                        preview.Hide();previewed=false;hover=now;
                    }
                    redraw=true;
                }
            }
        }else{
            oldPos.Clear();
            if(back!=0 && SystemParameters.ClientAreaAnimation){
                for(int i=0;i<slots;i++)oldPos[apps[i+first].Id]=left/s+Center(i+1);
                foreach(var item in items)if(!apps.Any(a=>a.Id==item.Id))launch[item.Id]=now;
                layoutStart=now;
            }
            Leave();
        }
        apps=items;
        if(layout)Reflow();
        if(redraw){dirty=true;wake();}
    }
    public void Refresh(){
        margin?.Update();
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
        startShown=false;
        selected=-1;pressed=-1;previewed=false;mouse=-1;leave=0;suppressTip=false;tooltip.Hide();
        preview.Hide();dirty=sysDirty=true;
    }
    // Rendering stops when the lens reaches equilibrium. The existing 90 ms
    // housekeeping pulse must still dismiss a card after a fast mouse exit.
    public void CheckCards(long now,POINT p,bool cursorOk,bool changed){
        cue.Expire();
        if(disposed || (!preview.IsOpen && !tooltip.IsOpen && selected==-1))return;
        if(preview.IsDragging && cursorOk && !changed && !GlassMenu.IsOpen)return;
        bool invalid=preview.IsOpen && preview.Stale;
        bool dismiss=!showing || changed || !cursorOk || GlassMenu.IsOpen || invalid || GetAsyncKeyState(27)<0;
        if(!dismiss && ((Near(p) && WindowFromPoint(p)==front.Handle) || preview.Contains(p.X,p.Y))){
            leave=0;
            if(tooltip.IsOpen && now-tipSince>=4500){tooltip.Hide();suppressTip=true;}
            return;
        }
        if(leave==0)leave=now;
        if(!dismiss && now-leave<(preview.IsOpen?245:65))return;
        if(dismiss && cursorOk && Near(p)){blockCard=true;blockedAt=p;}
        Leave();hover=now;wake();
    }
    public bool Near(POINT p)=>showing && p.X>=left && p.X<left+w && p.Y>=top && p.Y<top+h;
    public void Invalidate(){Leave();wake();}
    public bool Render(long now,POINT p,nint fg,ISet<string> busy,DockSignals signals){
        if(!showing||disposed)return false;
        if(active!=fg){active=fg;dirty=true;}
        double dt=Math.Clamp((now-frameTime)/1000d,.001,.08);frameTime=now;
        bool inside=Near(p) && WindowFromPoint(p)==front.Handle && !GlassMenu.IsOpen;
        if(pressed!=-1 && now-pressTime>250 && GetAsyncKeyState(1)>=0 && GetAsyncKeyState(2)>=0){
            pressed=-1;dirty=true;
        }
        if(blockCard && (!inside || Math.Abs(p.X-blockedAt.X)+Math.Abs(p.Y-blockedAt.Y)>5))blockCard=false;
        bool overPreview=preview.Contains(p.X,p.Y);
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
            if(pick==0 && CanHoverStart(pick,now-hover,startShown,blockCard,StartDown())){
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
        }else if(overPreview){leave=0;tooltip.Hide();}
        else if(selected!=-1||preview.IsOpen){
            if(leave==0)leave=now;
            if(now-leave>(preview.IsOpen?245:65))Leave();
        }
        bool hot=selected>=0 && (inside || overPreview);
        double target=hot?1:0;
        if(Math.Abs(target-power)>.001 || (hot && Math.Abs(mouse-focus)>.02)){
            if(power==0)focus=mouse;
            double step=SystemParameters.ClientAreaAnimation?1-Math.Exp(-dt*24):1;
            power+=(target-power)*step;
            if(hot)focus+=(mouse-focus)*step;
            if(Math.Abs(target-power)<.001)power=target;
            if(hot && Math.Abs(mouse-focus)<.02)focus=mouse;
            dirty=true;
        }
        if(sysDirty){
            using var panel=tray.RenderOpen();
            system.Draw(panel,sys,0,tw,H,selected==-2?mouse-sys:-100);
            sysDirty=false;
        }
        string player=Links?DockLayout.Canon(signals.PlayingProcess):"";
        bool moving=launch.Count>0 || layoutStart>0 || (Links && (completed>0|| now-signals.WeChatAt<950||
            apps.Any(a=>busy.Contains(a.Key)||a.Key==player && player!="")));
        if(dirty||moving||wasMoving){
            Draw(now,busy,signals,player);
            dirty=false;
        }
        wasMoving=moving;
        bool waiting=inside && !tooltip.IsOpen && !preview.IsOpen && now-hover<Math.Max(650,PreviewDelay+150);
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
        dc.DrawRoundedRectangle(null,new Pen(Brushes.White,1),
            new Rect(cx-pitch*.43,cy-24*ratio,pitch*.86,48*ratio),17*ratio,17*ratio);
        dc.Pop();
    }
    void Draw(long now,ISet<string> busy,DockSignals signals,string player){
        using var dc=paint.RenderOpen();
        dc.DrawRoundedRectangle(glass==0?fallback:tint,rim,new Rect(.5,.5,width-1,H-1),H*.5,H*.5);
        if(layoutStart>0 && now-layoutStart>=240){layoutStart=0;oldPos.Clear();}
        if(now-completed>=900)completed=0;
        if(launch.Count>0)foreach(var id in launch.Keys.ToArray())if(now-launch[id]>=470)launch.Remove(id);
        for(int j=0;j<=slots;j++){
            double cx=Center(j),cy=H*.5-1;
            var app=At(j);
            if(app!=null && layoutStart>0 && oldPos.TryGetValue(app.Id,out double from))
                cx+=(from-left/s-cx)*Math.Pow(1-(now-layoutStart)/240d,3);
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
            if(app!=null && launch.TryGetValue(app.Id,out long start) && SystemParameters.ClientAreaAnimation){
                double t=(now-start)/470d;
                cy-=Math.Abs(Math.Sin(t*6.283))*6*(1-t);
            }
            if(pressed==j && now-pressTime<750)size*=.91;
            double x=Math.Round((cx-size/2)*s)/s,y=Math.Round((cy-size/2)*s)/s;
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
                dc.DrawText(txt,new Point(cx-txt.Width/2,cy-txt.Height/2));
            }
            if(app.Windows.Length>0){
                double a=app.Windows.Length>1?9:4.5;
                dc.DrawRoundedRectangle(app.Windows.Contains(active)?live:dot,null,new Rect(cx-a*.5,H-9,a,4.2),2.1,2.1);
            }
            if(!Links)continue;
            if(busy.Contains(app.Key) || (app.Key=="terminal" && busy.Contains("claude") && !apps.Any(a=>a.Key=="claude"))){
                double t=now%1600/1600d;
                double radius=Math.Min(18,pitch*.42);
                dc.DrawRoundedRectangle(dot,null,new Rect(cx-radius,H-4,radius*2,1.25),1,1);
                dc.DrawRoundedRectangle(live,null,new Rect(cx-radius+(radius*2-10)*t,H-4.6,10,2),1,1);
            }
            if(app.Key=="codex"&&completed>0){
                double t=(now-completed)/900d;
                dc.PushOpacity(1-t);foreach(int dir in new[]{-1,1})dc.DrawEllipse(live,null,new Point(cx+dir*(1-t)*15,H-7),2,2);dc.Pop();
            }
            if(app.Key=="wechat" && signals.WeChatAt>0 && now-signals.WeChatAt is >=0 and <900){
                double t=(now-signals.WeChatAt)/900d;
                dc.PushOpacity(1-t);dc.DrawEllipse(null,new Pen(Brushes.LightCyan,1.4),new Point(cx,cy),12+15*t,12+15*t);dc.Pop();
            }
            if(player!="" && app.Key==player){
                for(int q=0;q<5;q++){
                    double level=2+signals.Peak*(6+3*Math.Sin(now*.016+q*1.6));
                    dc.DrawRoundedRectangle(live,null,new Rect(cx-9+q*4,H-4-level,2,level),1,1);
                }
            }
            if(app.Progress is double value && value>=0 && value<1){
                double span=Math.Min(34,pitch-6);
                dc.DrawRoundedRectangle(live,null,new Rect(cx-span/2,H-5,span*value,2.4),1,1);
            }
        }
        if(slots<apps.Length){
            if(first>0)dc.DrawEllipse(dot,null,new Point(Pad+pitch,30),2,2);
            if(first+slots<apps.Length)dc.DrawEllipse(dot,null,new Point(sys-3,30),2,2);
        }
    }
    nint requested;
    long requestedUntil;
    public bool ExternalMotion(nint target,bool restore,RECT? before){
        if(disposed||!showing||!Motion)return false;
        if(target==requested && Environment.TickCount64<requestedUntil)return true;
        int pos=Array.FindIndex(apps,a=>a.Windows.Contains(target));
        if(pos<0)return false;
        int x=left+d.Px(Center(Math.Clamp(pos-first+1,0,slots)));
        if(restore)RestoreCue(target,x);
        else cue.Play(target,x,top,false,before);
        return true;
    }
    void Switch(nint target,bool toggle){
        if(!IsWindowVisible(target))return;
        int slot=Array.FindIndex(apps,a=>a.Windows.Contains(target))-first+1;
        int x=left+d.Px(Center(Math.Clamp(slot,0,slots)));
        if(toggle && GetForegroundWindow()==target && !IsIconic(target)){
            if(Motion){requested=target;requestedUntil=Environment.TickCount64+420;cue.Play(target,x,top,false);}
            ShowWindowAsync(target,6);return;
        }
        if(IsIconic(target)){
            if(Motion){requested=target;requestedUntil=Environment.TickCount64+420;}
            ShowWindowAsync(target,SW_RESTORE);
            if(Motion)RestoreCue(target,x);
        }
        SetForegroundWindow(target);
    }
    async void RestoreCue(nint target,int x){
        for(int i=0;i<8 && IsIconic(target);i++)await Task.Delay(16);
        if(!disposed && Motion && showing && GetForegroundWindow()==target && !IsIconic(target))cue.Play(target,x,top,true);
    }
    [DllImport("user32.dll")]static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")]static extern nint GetLastActivePopup(nint h);
    void AppMenu(DockApp item){
        context?.Dispose();var menu=context=new Forms.ContextMenuStrip{ShowImageMargin=false};
        if(item.Key=="explorer")menu.Items.Add("潮汐坞文件",null,(_,_)=>App.Present(0));
        menu.Items.Add(item.Label,null,(_,_)=>catalog.Launch(item));
        if(item.Windows.Length>0)App.FrostOption(menu,item.Windows[0]);
        for(int i=0;i<item.Windows.Length;i++){
            nint target=item.Windows[i];
            string label=IsIconic(target)?"还原窗口":"切换窗口";
            if(item.Windows.Length>1)label+=" "+(i+1);
            menu.Items.Add(label,null,(_,_)=>Switch(target,false));
        }
        if(item.Windows.Length!=0)menu.Items.Add(new Forms.ToolStripSeparator());
        for(int i=0;i<item.Windows.Length;i++){
            nint target=item.Windows[i];GetWindowThreadProcessId(target,out uint pid);
            var chars=new char[65];int len=GetWindowTextW(target,chars,chars.Length);
            string label=item.Windows.Length==1?"关闭窗口":$"关闭 {i+1} · "+new string(chars,0,Math.Min(len,16));
            menu.Items.Add(label,null,(_,_)=>{
                if(pid==0 || GetWindowThreadProcessId(target,out uint id)==0 || id!=pid || !IsWindowVisible(target))return;
                if(!IsWindowEnabled(target)){SetForegroundWindow(GetLastActivePopup(target));return;}
                if(!PostMessageW(target,0x112,0xF060,0))App.Log("close request declined by window");
            });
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
        if(msg==0x20a && preview.IsOpen && !preview.IsDragging && At(selected)?.Windows.Length>1){
            preview.Wheel(unchecked((short)((long)wp>>16)));handled=true;return 0;
        }
        if(msg==0x20a && slots<apps.Length){
            int dir=Math.Sign(unchecked((short)((long)wp>>16)));
            first=Math.Clamp(first-dir,0,apps.Length-slots);Leave();wake();handled=true;return 0;
        }
        if(msg is not (0x201 or 0x202 or 0x205 or 0x208))return 0;
        handled=true;
        try{
            double x=unchecked((short)lp)/s;
            var slot=Hit(x);var item=At(slot);tooltip.Hide();
            long now=Environment.TickCount64;
            if(msg==0x201){
                pressed=slot;pressId=slot==-2?system.ActionId(x-sys,tw):item?.Id??"";pressTime=now;dirty=true;wake();return 0;
            }
            bool valid=pressed==slot && pressId==(slot==-2?system.ActionId(x-sys,tw):item?.Id??"");
            pressed=-1;dirty=true;hover=now;wake();
            if(msg==0x202 && !valid)return 0;
            preview.Hide();previewed=false;
            if(slot==-2){
                if(msg==0x208)return 0;
                if(x>=sys+tw)openMenu();
                else system.Click(x-sys,tw,msg==0x205);
            }else if(msg==0x205){
                if(item!=null)AppMenu(item);else openMenu();
            }else if(slot==0){
                if(msg==0x202){
                    startShown=suppressTip=true;
                    if(!PresentStart(false))DockSystemZone.StartMenu();
                }
            }else if(item!=null){
                if(msg==0x202 && item.Key=="explorer" && GetAsyncKeyState(0x10)>=0 && App.Present(0))return 0;
                if(msg==0x202 && item.Key=="systemsettings" && item.Windows.Length==0 && App.Present(3))return 0;
                if(msg==0x208 || item.Windows.Length==0){launch[item.Id]=now;catalog.Launch(item);}
                else if(item.Windows.Length==1)Switch(item.Windows[0],true);
                else{
                    preview.Show(item.Windows,left+d.Px(Center(slot)),top,d.X,d.Right);
                    selected=slot;previewed=true;
                }
            }
        }catch(Exception e){App.Log("click "+e.GetType().Name);}
        return 0;
    }
    public void Dispose(){
        if(disposed)return;disposed=true;
        Enable(false);Leave();if(context!=null)GlassMenu.Dismiss(context);
        cue.Dispose();tooltip.Dispose();context?.Dispose();preview.Dispose();system.Dispose();
        front.RemoveHook(Message);front.Dispose();
        if(glass!=0){GlassClose(glass);glass=0;}
        if(back!=0){DestroyWindow(back);back=0;}
    }
}
