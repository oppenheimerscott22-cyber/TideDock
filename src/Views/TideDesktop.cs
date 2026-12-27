using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Native;
using TideDock.Services;
using static TideDock.Native.Win32;

namespace TideDock.Views;

internal sealed class TideDesktop:IDisposable {
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")]static extern bool RegisterHotKey(nint hwnd,int id,uint mod,uint key);
    [DllImport("user32.dll")]static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("kernel32.dll")]static extern bool QueryUnbiasedInterruptTime(out ulong stamp);
    static long AwakeMs()=>QueryUnbiasedInterruptTime(out ulong stamp)?(long)(stamp/10000):Environment.TickCount64;
    readonly DockCatalog catalog=new();
    readonly DockSignals signals=new();
    internal bool TaskBubbles,AlertBubbles;
    internal Action<string>? BubbleEvent;
    readonly Dictionary<nint,int> bubbleProgress=new();
    void PublishProgress(Dictionary<nint,DockApp[]> rows){
        if(!TaskBubbles){bubbleProgress.Clear();return;}
        if(bubbleProgress.Count==0 && !rows.Values.Any(a=>a.Any(x=>x.Progress.HasValue)))return;
        var live=new HashSet<nint>();
        foreach(var group in rows.Values)foreach(var item in group){
            if(item.Progress is not double value || item.ProgressWindow==0)continue;
            nint h=item.ProgressWindow;
            int percent=Math.Clamp((int)Math.Floor(value*100+1e-6),0,100);
            live.Add(h);
            if(bubbleProgress.TryGetValue(h,out int previous) && previous==percent)continue;
            if(GetWindowThreadProcessId(h,out var pid)==0)continue;
            bubbleProgress[h]=percent;
            BubbleEvent?.Invoke($"progress:{h}:{pid}:{percent}");
        }
        foreach(var old in bubbleProgress.Keys.Where(h=>!live.Contains(h)).ToArray())bubbleProgress.Remove(old);
    }
    readonly DesktopLease lease=new();
    readonly FileSurface fileSurface=new();
    readonly ShellAdapter adapter=new();
    readonly ShellAdapter settingsMaterial=new();
    internal readonly AppFrost Frost=new();
    public bool LiquidGlass {set{adapter.LiquidGlass=value;Frost.LiquidGlass=value;}}
    readonly DesktopGesture gesture=new();
    public bool FileRepair,DesktopDoubleClick,Motion;
    public int Surfaces;
    public bool GestureActive=>gesture.Active;
    readonly DispatcherTimer pulse=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(90)};
    readonly Action menu,stop;
    readonly List<TideBar> bars=[];
    readonly HashSet<string> busy=new();
    readonly HwndSource keyWindow;
    bool drawing,scanning,ready,disposed,failed,connected;
    long nextScan,nextLease,nextHealth,nextStatus,lastFrame,peekUntil,lastScan;
    nint foreground;
    public int Groups=>bars.Sum(x=>x.Groups);
    public bool PreviewOpen=>bars.Any(b=>b.IsPreview);
    public int Monitors=>bars.Count;
    public void OpenTray()=>bars.FirstOrDefault(b=>b.Display.Primary)?.OpenTray();
    internal (Desk Screen,int X,int BarY)? SettingsAnchor(){
        if(!disposed && GetCursorPos(out var p))
            foreach(var b in bars)if(b.SettingsAnchor(p) is {} at)return at;
        return null;
    }
    public int Slots=>bars.Sum(b=>b.Count);
    public int Working=>busy.Count;
    public int ZoomPercent=20,PreviewDelay=335;
    public bool Focus=true,Previews=true,Links=true,Lens=true,Adaptive=true;
    public string Report=>(!ready?"starting":peekUntil>0?"native":"replacement")+
        " "+string.Join(" | ",bars.Select(b=>b.Details));
    public TideDesktop(Action menu,Action stop){
        signals.Flash=(h,pid)=>{
            if(!disposed && AlertBubbles && h!=GetForegroundWindow())BubbleEvent?.Invoke($"flash:{h}:{pid}");
        };
        this.menu=menu;this.stop=stop;
        keyWindow=new HwndSource(new HwndSourceParameters("TideDock.Recover",0,0){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080});
        keyWindow.AddHook(Key);
        if(!RegisterHotKey(keyWindow.Handle,1806,0x4003,0x79))App.Log("Ctrl+Alt+F10 unavailable");
        pulse.Tick+=Tick;pulse.Start();
        _=Connect();
    }
    nint Key(nint hwnd,int msg,nint w,nint l,ref bool handled){
        if(msg==0xff && !disposed && ready && peekUntil==0)gesture.Input(l);
        if(msg==0x312 && w==1806){handled=true;keyWindow.Dispatcher.BeginInvoke(stop);}
        return 0;
    }
    async Task Connect(){
        try{
            await lease.Connect();
            if(disposed)return;
            connected=true;lastScan=AwakeMs();
            Tick(null,EventArgs.Empty);
        }catch(Exception e){Fail(e);}
    }
    void Fail(Exception e){
        if(disposed||failed)return;
        failed=true;App.Log("desktop: "+e.GetType().Name+" "+e.Message+" "+e.StackTrace);
        try{lease.Dispose();}catch{}
        keyWindow.Dispatcher.BeginInvoke(stop);
    }
    void Configure(TideBar bar){
        bar.ZoomPercent=ZoomPercent;bar.PreviewDelay=PreviewDelay;
        bar.Motion=Motion;bar.Focus=Focus;bar.Previews=Previews;bar.Links=Links;bar.Lens=Lens;
    }
    public void Invalidate(){
        gesture.Configure(keyWindow.Handle,DesktopDoubleClick);
        WatchMotion(Motion);
        WatchForeground(FileRepair || Frost.Active || Surfaces!=0);
        adapter.Dispose();settingsMaterial.Dispose();
        nextScan=nextHealth=0;
        foreach(var b in bars){Configure(b);b.Invalidate();}
        Animate();
    }
    public void Activity(bool codex,bool done,AgentSample[] rows){
        busy.Clear();
        if(codex)busy.Add("codex");
        foreach(var app in rows)busy.Add(DockLayout.Canon(app.App));
        foreach(var b in bars)b.Finish(done?Environment.TickCount64:0);
        Animate();
    }
    public void ShowStrip(){
        if(!ready||disposed)return;
        try{
            peekUntil=Environment.TickCount64+8000;
            foreach(var b in bars)b.Visible(false);
            lease.Send('S');nextLease=nextHealth=0;
        }catch(Exception e){Fail(e);}
    }
    void Animate(){
        if(disposed||failed||drawing)return;
        drawing=true;CompositionTarget.Rendering+=Frame;
    }
    void StopFrame(){
        if(!drawing)return;
        drawing=false;CompositionTarget.Rendering-=Frame;
    }
    // Out-of-process notifications only: no application injection or input hooks.
    delegate void MotionEvent(nint hook,uint kind,nint h,int obj,int child,uint thread,uint at);
    [DllImport("user32.dll")]static extern nint SetWinEventHook(uint min,uint max,nint module,MotionEvent callback,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")]static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")]static extern nint MonitorFromWindow(nint hwnd,uint flags);
    MotionEvent? motionHandler;
    nint motionHook,lastWindow;
    RECT lastBox;
    uint lastPid;
    nint focusHook;
    MotionEvent? focusHandler;
    bool focusPending;
    void SyncMaterials(nint fg,long now){
        if(peekUntil!=0)fg=0;
        bool explorer=(Surfaces&1)!=0 && DockLayout.Class(fg)=="CabinetWClass";
        if(peekUntil!=0)Frost.Dispose();else Frost.Tick(fg,now);
        adapter.Tick((Surfaces&7)!=0?fg:0,now,Surfaces&7);
        settingsMaterial.TickSettings(fg,now,peekUntil==0 && (Surfaces&8)!=0);
        fileSurface.Tick(FileRepair && !explorer?fg:0,now);
    }
    void WatchForeground(bool on){
        if(!on && focusHook!=0){UnhookWinEvent(focusHook);focusHook=0;}
        if(!on||focusHook!=0)return;
        focusHandler??=(_,_,_,_,_,_,_)=>{
            if(disposed||failed||!connected||focusPending||focusHook==0)return;
            focusPending=true;
            keyWindow.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{
                focusPending=false;
                if(disposed||failed||focusHook==0)return;
                try{SyncMaterials(GetForegroundWindow(),Environment.TickCount64);}
                catch(Exception ex){App.Log("material refresh "+ex.GetType().Name);}
            }));
        };
        focusHook=SetWinEventHook(3,3,0,focusHandler,0,0,0);
    }
    void WatchMotion(bool on){
        if(!on && motionHook!=0){UnhookWinEvent(motionHook);motionHook=0;lastWindow=0;}
        if(on && motionHook==0){
            motionHandler??=OnMotion;
            motionHook=SetWinEventHook(0x16,0x17,0,motionHandler,0,0,2);
            if(motionHook==0)App.Log("motion events unavailable");
        }
    }
    void OnMotion(nint hook,uint kind,nint h,int obj,int child,uint thread,uint at){
        if(disposed||!Motion||!ready||hook!=motionHook||peekUntil!=0||h==0||obj!=0||child!=0)return;
        try{
            if(GetWindowThreadProcessId(h,out uint pid)==0||!IsWindowVisible(h))return;
            bool opening=kind==0x17;
            RECT? box=!opening&&lastWindow==h&&lastPid==pid?lastBox:null;
            var screen=box is RECT normal?MonitorFromPoint(new POINT{X=(normal.Left+normal.Right)/2,Y=(normal.Top+normal.Bottom)/2},2):MonitorFromWindow(h,2);
            foreach(var b in bars)if(b.Display.Monitor==screen && b.ExternalMotion(h,opening,box))break;
        }catch(Exception e){App.Log("motion "+e.GetType().Name);}
    }
    public bool MotionAttached=>motionHook!=0;
    bool painting;
    void Frame(object? s,EventArgs args){
        if(painting)return;
        painting=true;
        try{
            if(disposed||failed){StopFrame();return;}
            long now=Environment.TickCount64;
            if(now==lastFrame)return;
            lastFrame=now;
            if(!GetCursorPos(out var cursor)){StopFrame();return;}
            bool keep=false;
            foreach(var bar in bars)keep|=bar.Render(now,cursor,foreground,busy,signals);
            if(!keep)StopFrame();
        }catch(Exception e){Fail(e);}
        finally{painting=false;}
    }
    void Tick(object? sender,EventArgs args){
        if(disposed||failed||!connected)return;
        try{
            long now=Environment.TickCount64;
            var fg=GetForegroundWindow();
            if(Motion&&fg!=0&&!IsIconic(fg)&&GetWindowRect(fg,out var box)&&box.Left>=-16000&&box.Top>=-16000&&
                GetWindowThreadProcessId(fg,out var pid)!=0){lastWindow=fg;lastBox=box;lastPid=pid;}
            SyncMaterials(fg,now);
            bool cursorOk=GetCursorPos(out var pointer);
            foreach(var bar in bars)bar.CheckCards(now,pointer,cursorOk,foreground!=fg);
            if(foreground!=fg){
                foreground=fg;nextHealth=0;nextScan=Math.Min(nextScan,now+115);Animate();
            }
            if(AwakeMs()-lastScan>14000)throw new IOException("no catalog refresh");
            if(!scanning && now>=nextScan){nextScan=now+1170;_=Scan();}
            if(peekUntil>0 && now>=peekUntil){
                peekUntil=0;nextHealth=nextLease=0;
            }
            if(now>=nextHealth){
                nextHealth=now+440;
                foreach(var b in bars)b.Visible(ready && peekUntil==0 && !b.Display.Covered(fg));
            }
            if(now>=nextLease){
                nextLease=now+700;
                lease.Send(ready && peekUntil==0?'H':'S');
            }
            if(now>=nextStatus){
                nextStatus=now+1000;
                foreach(var b in bars)b.Refresh();
            }
            if(!drawing && (signals.WeChatAt>0 && now-signals.WeChatAt<950 || signals.PlayingApp.Length>0 ||
                cursorOk&&bars.Any(b=>b.Near(pointer))))Animate();
        }catch(Exception e){Fail(e);}
    }
    async Task Scan(){
        scanning=true;
        try{
            var displays=Desk.List();
            if(displays.Length==0){
                // Windows briefly reports no active outputs during mode switches.
                // Return the desktop to Explorer, then reacquire on the next good frame.
                if(ready){lease.Send('S');ready=false;}
                foreach(var b in bars)b.Dispose();
                bars.Clear();peekUntil=0;Frost.Dispose();adapter.Dispose();settingsMaterial.Dispose();
                lastScan=AwakeMs();nextScan=Environment.TickCount64+450;
                return;
            }
            var monitors=displays.Select(d=>d.Monitor).ToArray();
            bool separate=Adaptive;
            var rows=await Task.Run(()=>catalog.Scan(separate?monitors:[monitors[0]]));
            if(disposed||failed)return;
            if(!displays.SequenceEqual(Desk.List())){lastScan=AwakeMs();nextScan=Environment.TickCount64+270;return;}
            PublishProgress(rows);
            if(!bars.Select(b=>b.Display).SequenceEqual(displays)){
                if(ready){lease.Send('S');ready=false;}
                foreach(var b in bars)b.Dispose();
                bars.Clear();
                foreach(var d in displays){
                    var bar=new TideBar(d,catalog,menu,Animate);
                    bars.Add(bar);Configure(bar);
                }
            }
            if(peekUntil==0 && Frost.Active)
                Frost.Reconcile(rows.Values.SelectMany(list=>list).SelectMany(item=>item.Windows));
            foreach(var b in bars){
                b.Update(rows[separate?b.Display.Monitor:monitors[0]]);
                b.Enable(true);
            }
            if(!ready){
                ready=true;nextHealth=nextLease=0;
                foreach(var b in bars)b.Visible(peekUntil==0 && !b.Display.Covered(foreground));
                Animate();
            }
            lastScan=AwakeMs();
        }catch(Exception e){Fail(e);}
        finally{scanning=false;}
    }
    public void Dispose(){
        if(disposed)return;disposed=true;
        pulse.Stop();pulse.Tick-=Tick;StopFrame();
        TrayGlass.Close();
        WatchForeground(false);WatchMotion(false);Frost.Dispose();gesture.Dispose();adapter.Dispose();settingsMaterial.Dispose();fileSurface.Dispose();
        lease.Dispose();
        UnregisterHotKey(keyWindow.Handle,1806);keyWindow.RemoveHook(Key);keyWindow.Dispose();
        foreach(var b in bars)try{b.Dispose();}catch(Exception e){App.Log("release "+e.Message);}
        bars.Clear();signals.Dispose();catalog.Dispose();
    }
}
