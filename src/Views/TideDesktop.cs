using System.Runtime.InteropServices;
using System.Diagnostics;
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
    internal readonly WindowFit WindowFit=new();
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
    readonly ShellAdapter explorerMaterial=new();
    internal readonly AppFrost Frost=new();
    public bool LiquidGlass {set{adapter.LiquidGlass=settingsMaterial.LiquidGlass=explorerMaterial.LiquidGlass=value;Frost.LiquidGlass=value;}}
    readonly DesktopGesture gesture=new();
    internal void SpaceGesture(Action? onPair){gesture.Collect=onPair;Invalidate();}
    internal LayoutMemory Layouts{get;}
    public bool FileRepair,DesktopDoubleClick,Motion;
    public int Surfaces;
    public bool GestureActive=>gesture.Active;
    readonly DispatcherTimer pulse=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(90)};
    readonly Action menu,stop;
    readonly List<TideBar> bars=[];
    readonly HashSet<string> busy=new();
    readonly HwndSource keyWindow;
    StartTap? startTap;
    void ToggleStart(){
        if(!ready||disposed||failed||peekUntil!=0)return;
        foreach(var bar in bars){
            if(App.VisiblePanel(1,bar.Display) is not {} shown)continue;
            shown.Dismiss();
            return;
        }
        if(GetCursorPos(out var pt)){
            foreach(var bar in bars){
                var d=bar.Display;
                if(pt.X>=d.X && pt.X<d.Right && pt.Y>=d.Top && pt.Y<d.Bottom &&
                    bar.ShowStartFromKey())return;
            }
        }
        DockSystemZone.StartMenu();
    }
    bool drawing,scanning,ready,disposed,failed,connected;
    long nextScan,nextLease,nextHealth,nextStatus,peekUntil,scanStarted;
    TimeSpan lastPresented=TimeSpan.MinValue;
    nint foreground;
    public int Groups=>bars.Sum(x=>x.Groups);
    public bool PreviewOpen=>bars.Any(b=>b.IsPreview);
    public int Monitors=>bars.Count;
    public void OpenTray()=>bars.FirstOrDefault(b=>b.Display.Primary)?.OpenTray();
    internal void DragHint(FileKind kinds){
        foreach(var bar in bars)bar.DragHint(kinds);
    }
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
        " startTap="+(startTap?.Attached==true && ready && peekUntil==0)+" "+string.Join(" | ",bars.Select(b=>b.Details));
    bool startupPending;
    internal Action<long,bool>? ArrivalCue {get;init;}
    bool bootArrival;
    long arrivalStart;
    int arrivalFrames,arrivalScreens;
    bool CanArrive=>DockArrival.Allowed(Motion,System.Windows.SystemParameters.ClientAreaAnimation,
        System.Windows.SystemParameters.HighContrast);
    public TideDesktop(Action menu,Action stop,bool startup=false){
        startupPending=startup;
        Layouts=new(Path.Combine(App.Home,"screen-layouts"),()=>nextScan=0);
        signals.Flash=(h,pid)=>{
            if(!disposed && AlertBubbles && h!=GetForegroundWindow())BubbleEvent?.Invoke($"flash:{h}:{pid}");
        };
        this.menu=menu;this.stop=stop;
        keyWindow=new HwndSource(new HwndSourceParameters("TideDock.Recover",0,0){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080});
        keyWindow.AddHook(Key);
        if(!RegisterHotKey(keyWindow.Handle,1806,0x4003,0x79))App.Log("Ctrl+Alt+F10 unavailable");
        if(!RegisterHotKey(keyWindow.Handle,1807,0x4001,0x20)){
            if(RegisterHotKey(keyWindow.Handle,1807,0x4003,0x20))App.Log("Search shortcut: Ctrl+Alt+Space");
            else App.Log("Search shortcut: file panel Ctrl+P");
        }else App.Log("Search shortcut: Alt+Space");
        pulse.Tick+=Tick;pulse.Start();
        _=Connect();
    }
    nint Key(nint hwnd,int msg,nint w,nint l,ref bool handled){
        if(msg==0x7e && !disposed){WindowFit.Changing();Layouts.DisplayChanging();nextScan=0;}
        if(msg==0xff && !disposed && ready && peekUntil==0)gesture.Input(l);
        if(msg==0x312 && w==1806){handled=true;keyWindow.Dispatcher.BeginInvoke(stop);}
        if(msg==0x312 && w==1807&&!disposed){handled=true;keyWindow.Dispatcher.BeginInvoke(new Action(App.SuperSearch));}
        return 0;
    }
    long previousRecovery;
    void SendGuard(char code){
        if(!connected||disposed||failed)return;
        try{lease.Send(code);}
        catch(IOException)when(lease.Exited){
            // A stopped heartbeat hands the native taskbar back to Explorer.
            // Only re-acquire after READY. Never undo a manual pause or loop on crashes.
            long now=AwakeMs();
            if(previousRecovery!=0 && now-previousRecovery<60000)throw;
            previousRecovery=now;
            connected=false;
            App.Log("desktop guard ended; reconnecting");
            lease.Dispose();
            nextLease=nextHealth=nextScan=0;
            _=Connect();
        }
    }
    async Task Connect(){
        try{
            await lease.Connect();
            if(disposed||failed)return;
            connected=true;
            if(previousRecovery!=0)App.Log("desktop guard connected");
            Tick(null,EventArgs.Empty);
        }catch(Exception e){Fail(e);}
    }
    void Fail(Exception e){
        if(disposed||failed)return;
        failed=true;startTap?.Dispose();App.Log("desktop: "+e.GetType().Name+" "+e.Message+" "+e.StackTrace);
        try{lease.Dispose();}catch{}
        keyWindow.Dispatcher.BeginInvoke(stop);
    }
    void Configure(TideBar bar){
        bar.ZoomPercent=ZoomPercent;bar.PreviewDelay=PreviewDelay;
        bar.Motion=Motion;bar.Focus=Focus;bar.Previews=Previews;bar.Links=Links;bar.Lens=Lens;
    }
    RECT? IconSpace(POINT p){
        if(!disposed && ready && peekUntil==0)
            foreach(var bar in bars)if(bar.FreeSide(p) is RECT area)return area;
        return null;
    }
    public void Invalidate(){
        gesture.Configure(keyWindow.Handle,DesktopDoubleClick||gesture.Collect!=null,Layouts.Enabled?Layouts.DesktopEdited:null,IconSpace);
        WatchMotion(Motion);
        WatchForeground(FileRepair || Frost.Active || Surfaces!=0);
        ShellAdapter.SettingsReady-=OnSettingsReady;
        if((Surfaces&8)!=0)ShellAdapter.SettingsReady+=OnSettingsReady;
        adapter.Dispose();settingsMaterial.Dispose();explorerMaterial.Dispose();
        nextScan=nextHealth=0;
        foreach(var b in bars){Configure(b);b.Invalidate();}
        Animate();
    }
    public void Activity(bool codex,bool done,AgentSample[] rows){
        busy.Clear();
        if(codex)busy.Add("codex");
        foreach(var app in rows)busy.Add(DockLayout.Canon(app.App));
        foreach(var b in bars)b.Finish(done?WindowCue.Now:0);
        Animate();
    }
    internal void NoticesChanged(){
        foreach(var b in bars)b.Finish(0);
    }
    internal bool GoToApp(string key)=>bars.Any(b=>b.GoToApp(key));
    public void ShowStrip(){
        if(!ready||disposed)return;
        try{
            peekUntil=Environment.TickCount64+8000;
            if(startTap!=null)startTap.Enabled=false;
            foreach(var b in bars)b.Visible(false);
            SendGuard('S');nextLease=nextHealth=0;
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
    void ArmArrival(int screens,bool startup=false){
        if(screens==0){
            if(startup)ArrivalCue?.Invoke(0,true);
            return;
        }
        // Start the clock on the first rendered frame, not during catalog scan or GPU setup.
        bootArrival=startup;
        arrivalStart=-1;arrivalFrames=0;arrivalScreens=screens;Animate();
    }
    internal void ReplayArrival(){
        if(!ready || disposed || failed || peekUntil!=0 || !CanArrive || arrivalStart!=0 || PreviewOpen)return;
        int screens=0;
        foreach(var bar in bars){
            if(!bar.OnScreen || bar.Display.HideForPlayback(GetForegroundWindow()))continue;
            bar.BeginArrival();screens++;
        }
        ArmArrival(screens);
    }
    bool AdvanceArrival(bool cursorOk){
        if(arrivalStart==0)return false;
        long stamp=Stopwatch.GetTimestamp();
        if(arrivalStart<0){
            arrivalStart=stamp;
            // A single QPC timestamp, not a stream of per-frame messages.
            ArrivalCue?.Invoke(cursorOk && CanArrive?stamp:0,bootArrival);
        }
        double ms=Stopwatch.GetElapsedTime(arrivalStart,stamp).TotalMilliseconds;
        double progress=cursorOk && CanArrive?ms:DockArrival.Duration;
        bool more=false;
        foreach(var bar in bars){
            bar.StepArrival(progress);
            more|=bar.Arriving;
        }
        arrivalFrames++;
        if(!more){
            App.Log($"arrival screens={arrivalScreens} frames={arrivalFrames} elapsed={ms:0}ms cue={arrivalStart}");
            arrivalStart=0;
        }
        return more;
    }
    // Out-of-process notifications only: no application injection or input hooks.
    delegate void MotionEvent(nint hook,uint kind,nint h,int obj,int child,uint thread,uint at);
    [DllImport("user32.dll")]static extern nint SetWinEventHook(uint min,uint max,nint module,MotionEvent callback,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")]static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")]static extern nint MonitorFromWindow(nint hwnd,uint flags);
    MotionEvent? motionHandler;
    nint motionHook;
    nint focusHook;
    MotionEvent? focusHandler;
    bool focusPending;
    void OnSettingsReady(nint h){
        if(disposed || failed || !connected || peekUntil!=0 || (Surfaces&8)==0)return;
        try{settingsMaterial.TickSettings(h,Environment.TickCount64,true);}
        catch(Exception ex){App.Log("settings frame "+ex.GetType().Name);}
    }
    void SyncMaterials(nint fg,long now){
        if(peekUntil!=0)fg=0;
        bool explorer=(Surfaces&1)!=0 && DockLayout.Class(fg)=="CabinetWClass";
        if(peekUntil!=0)Frost.Dispose();else Frost.Tick(fg,now);
        adapter.Tick((Surfaces&6)!=0?fg:0,now,Surfaces&6);
        explorerMaterial.TickExplorer(fg,now,peekUntil==0 && (Surfaces&1)!=0);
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
        if(!on && motionHook!=0){UnhookWinEvent(motionHook);motionHook=0;}
        if(on && motionHook==0){
            motionHandler??=OnMotion;
            motionHook=SetWinEventHook(0x16,0x17,0,motionHandler,0,0,2);
            if(motionHook==0)App.Log("motion events unavailable");
        }
    }
    void OnMotion(nint hook,uint kind,nint h,int obj,int child,uint thread,uint at){
        if(disposed||!Motion||!ready||hook!=motionHook||peekUntil!=0||h==0||obj!=0||child!=0)return;
        try{
            long now=Environment.TickCount64;
            int age=unchecked((int)((uint)now-at)); // WinEvent uses the low 32 bits.
            if(age>220 || !IsWindowVisible(h) || TideMusic.HeartWindow.IsInternalMotion(h,at))return;
            // MonitorFromWindow uses the pre-minimize rectangle for iconic windows.
            var screen=MonitorFromWindow(h,2);
            foreach(var b in bars)if(b.Display.Monitor==screen){
                b.WindowChanged(h,kind==0x17,WindowCue.Now-Math.Max(0,age));
                break;
            }
        }catch(Exception e){App.Log("motion "+e.GetType().Name);}
    }
    public bool MotionAttached=>motionHook!=0;
    bool painting;
    void Frame(object? s,EventArgs args){
        if(painting)return;
        painting=true;
        try{
            if(disposed||failed){StopFrame();return;}
            // Deduplicate only repeat callbacks for the same compositor frame.
            // Several distinct high-refresh frames share one Windows uptime tick.
            if(args is RenderingEventArgs frame){
                if(lastPresented==frame.RenderingTime)return;
                lastPresented=frame.RenderingTime;
            }
            long now=Environment.TickCount64;
            bool cursorOk=GetCursorPos(out var cursor);
            if(!cursorOk && arrivalStart==0){StopFrame();return;}
            if(!cursorOk)cursor=new POINT{X=int.MinValue,Y=int.MinValue};
            bool keep=AdvanceArrival(cursorOk);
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
            SyncMaterials(fg,now);
            bool cursorOk=GetCursorPos(out var pointer);
            ShellAdapter.ObserveQuickCard(fg,pointer,cursorOk,now);
            foreach(var bar in bars)bar.CheckCards(now,pointer,cursorOk,foreground!=fg);
            if(foreground!=fg){
                foreground=fg;nextHealth=0;nextScan=Math.Min(nextScan,now+115);Animate();
            }
            // A delayed timer tick (e.g. a busy login) isn't a hung scan.
            if(scanning && AwakeMs()-scanStarted>14000)throw new IOException("no catalog refresh");
            if(!scanning && now>=nextScan){nextScan=now+1170;_=Scan();}
            if(peekUntil>0 && now>=peekUntil){
                peekUntil=0;nextHealth=nextLease=0;
                if(startTap!=null)startTap.Enabled=ready;
            }
            if(now>=nextHealth){
                nextHealth=now+440;
                ModalRecovery.Observe(fg);
                foreach(var b in bars)b.Visible(ready && peekUntil==0 && !b.Display.HideForPlayback(fg));
            }
            if(now>=nextLease){
                nextLease=now+700;
                SendGuard(ready && peekUntil==0?'H':'S');
            }
            if(now>=nextStatus){
                nextStatus=now+1000;
                foreach(var b in bars)b.Refresh();
            }
            if(!drawing && (signals.WeChatAt>0 && WindowCue.Now-signals.WeChatAt<950 || signals.PlayingApp.Length>0 ||
                cursorOk&&bars.Any(b=>b.Near(pointer))))Animate();
        }catch(Exception e){Fail(e);}
    }
    async Task Scan(){
        scanStarted=AwakeMs();
        scanning=true;
        try{
            var displays=Desk.List();
            if(displays.Length==0){
                Layouts.Observe(displays);
                // Windows briefly reports no active outputs during mode switches.
                // Return the desktop to Explorer, then reacquire on the next good frame.
                if(ready){ready=false;SendGuard('S');}
                if(startTap!=null)startTap.Enabled=false;
                foreach(var b in bars)b.Dispose();
                bars.Clear();arrivalStart=0;peekUntil=0;Frost.Dispose();adapter.Dispose();settingsMaterial.Dispose();explorerMaterial.Dispose();
                nextScan=Environment.TickCount64+450;
                return;
            }
            var monitors=displays.Select(d=>d.Monitor).ToArray();
            bool separate=Adaptive;
            var rows=await Task.Run(()=>catalog.Scan(separate?monitors:[monitors[0]]));
            if(disposed||failed)return;
            if(!displays.SequenceEqual(Desk.List())){nextScan=Environment.TickCount64+270;return;}
            PublishProgress(rows);
            WindowFit.Observe(displays,rows.Values.SelectMany(group=>group));
            Layouts.Observe(displays);
            if(!bars.Select(b=>b.Display).SequenceEqual(displays)){
                if(ready){ready=false;SendGuard('S');}
                foreach(var b in bars)b.Dispose();
                bars.Clear();arrivalStart=0;
                foreach(var d in displays){
                    var bar=new TideBar(d,catalog,menu,Animate){Layouts=Layouts};
                    bars.Add(bar);Configure(bar);
                }
            }
            if(peekUntil==0){
                var handles=rows[monitors[0]].SelectMany(item=>item.Windows).Distinct().ToArray();
                foreach(var h in handles)ModalRecovery.CheckOwner(h);
                if(Frost.Active)Frost.Reconcile(handles);
            }
            foreach(var b in bars){
                b.Update(Layouts.Arrange(b.Display,rows[separate?b.Display.Monitor:monitors[0]]));
            }
            if(!ready){
                ready=true;nextHealth=nextLease=0;
                startTap??=new StartTap(keyWindow.Dispatcher,ToggleStart);
                startTap.Enabled=peekUntil==0;
                bool play=startupPending && CanArrive;
                startupPending=false;
                int count=0;
                foreach(var b in bars){
                    bool visible=peekUntil==0 && !b.Display.HideForPlayback(foreground);
                    if(visible && play){b.BeginArrival();count++;}
                    b.Visible(visible);
                }
                // Once the replacement windows exist, don't wait for the next
                // housekeeping tick to dismiss the old Explorer strip behind them.
                if(peekUntil==0){nextLease=Environment.TickCount64+700;SendGuard('H');}
                ArmArrival(count,play);
                Animate();
            }
        }catch(Exception e){Fail(e);}
        finally{scanning=false;}
    }
    public void Dispose(){
        if(disposed)return;disposed=true;
        startTap?.Dispose();
        ShellAdapter.SettingsReady-=OnSettingsReady;
        pulse.Stop();pulse.Tick-=Tick;StopFrame();Layouts.Dispose();
        TrayGlass.Close();
        WatchForeground(false);WatchMotion(false);Frost.Dispose();gesture.Dispose();adapter.Dispose();settingsMaterial.Dispose();explorerMaterial.Dispose();fileSurface.Dispose();
        lease.Dispose();
        UnregisterHotKey(keyWindow.Handle,1807);
        UnregisterHotKey(keyWindow.Handle,1806);keyWindow.RemoveHook(Key);keyWindow.Dispose();
        foreach(var b in bars)try{b.Dispose();}catch(Exception e){App.Log("release "+e.Message);}
        bars.Clear();signals.Dispose();catalog.Dispose();
    }
}
