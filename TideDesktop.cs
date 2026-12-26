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
    readonly DesktopLease lease=new();
    readonly FileSurface fileSurface=new();
    public bool FileRepair;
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
    public int Slots=>bars.Sum(b=>b.Count);
    public int Working=>busy.Count;
    public bool Focus=true,Previews=true,Links=true,Lens=true,Adaptive=true;
    public string Report=>(!ready?"starting":peekUntil>0?"native":"replacement")+
        " "+string.Join(" | ",bars.Select(b=>b.Details));
    public TideDesktop(Action menu,Action stop){
        this.menu=menu;this.stop=stop;
        keyWindow=new HwndSource(new HwndSourceParameters("TideDock.Recover",0,0){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080});
        keyWindow.AddHook(Key);
        if(!RegisterHotKey(keyWindow.Handle,1806,0x4003,0x79))App.Log("Ctrl+Alt+F10 unavailable");
        pulse.Tick+=Tick;pulse.Start();
        _=Connect();
    }
    nint Key(nint hwnd,int msg,nint w,nint l,ref bool handled){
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
        bar.Focus=Focus;bar.Previews=Previews;bar.Links=Links;bar.Lens=Lens;
    }
    public void Invalidate(){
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
            fileSurface.Tick(FileRepair && peekUntil==0?fg:0,now);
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
                GetCursorPos(out var pt)&&bars.Any(b=>b.Near(pt))))Animate();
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
                bars.Clear();peekUntil=0;
                lastScan=AwakeMs();nextScan=Environment.TickCount64+450;
                return;
            }
            var monitors=displays.Select(d=>d.Monitor).ToArray();
            bool separate=Adaptive;
            var rows=await Task.Run(()=>catalog.Scan(separate?monitors:[monitors[0]]));
            if(disposed||failed)return;
            if(!displays.SequenceEqual(Desk.List())){lastScan=AwakeMs();nextScan=Environment.TickCount64+270;return;}
            if(!bars.Select(b=>b.Display).SequenceEqual(displays)){
                if(ready){lease.Send('S');ready=false;}
                foreach(var b in bars)b.Dispose();
                bars.Clear();
                foreach(var d in displays){
                    var bar=new TideBar(d,catalog,menu,Animate);
                    bars.Add(bar);Configure(bar);
                }
            }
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
        fileSurface.Dispose();
        lease.Dispose();
        UnregisterHotKey(keyWindow.Handle,1806);keyWindow.RemoveHook(Key);keyWindow.Dispose();
        foreach(var b in bars)try{b.Dispose();}catch(Exception e){App.Log("release "+e.Message);}
        bars.Clear();signals.Dispose();catalog.Dispose();
    }
}
