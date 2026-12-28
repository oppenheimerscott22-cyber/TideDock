using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AI_Island.Native;

namespace AI_Island.Views;

// The compositor supplies the fast clock. The background timer only probes a
// still backdrop and provides a watchdog if WPF stops presenting altogether.
internal sealed class GlassCadence {
    const int QuietMs=650;
    static int displayVersion;
    internal static void DisplaysChanged()=>Interlocked.Increment(ref displayVersion);
    internal static bool UnderPressure {get;set;}

    readonly Window owner;
    readonly Action sample;
    readonly DispatcherTimer probe=new(DispatcherPriority.Background);
    bool requested,subscribed;
    long activeUntil,lastRequest,retryAt,lastFrame=-1,nextFrame,period;
    int version=-1;
    nint monitor;

    public bool IsEnabled=>probe.IsEnabled;
    internal bool Following=>subscribed;
    internal int DisplayHz {get;private set;}

    internal GlassCadence(Window owner,Action sample){
        this.owner=owner;
        this.sample=sample;
        probe.Tick+=Probe;
        owner.IsVisibleChanged+=(_,_)=>Sync();
        owner.StateChanged+=(_,_)=>Sync();
        owner.LocationChanged+=(_,_)=>Moved();
        owner.DpiChanged+=(_,_)=>Moved();
        owner.Closed+=(_,_)=>Stop();
    }
    internal void Start(){requested=true;Sync();}
    internal void Stop(){requested=false;Sync();}
    void Sync(){
        if(!requested || !owner.IsVisible || owner.WindowState==WindowState.Minimized){
            Follow(false);
            probe.Stop();
            return;
        }
        if(IsEnabled)return;
        retryAt=0;
        SetProbeInterval();
        probe.Start();
        ReadDisplay(true);
        Wake();
        Request();
    }
    void Moved(){
        if(!IsEnabled)return;
        ReadDisplay(false);
        Wake();
    }
    void SetProbeInterval(){
        var interval=TimeSpan.FromMilliseconds(retryAt!=0?1000:UnderPressure?128:(!subscribed && Environment.TickCount64-activeUntil>3000 ? 120 : 64));
        if(probe.Interval!=interval)probe.Interval=interval;
    }
    internal void Wake(){
        if(!IsEnabled || retryAt!=0)return;
        activeUntil=Environment.TickCount64+QuietMs;
        Follow(true);
    }
    internal void BackOff(){
        if(!IsEnabled)return;
        Follow(false);
        retryAt=Environment.TickCount64+1000;
        SetProbeInterval();
    }
    void Follow(bool enable){
        if(subscribed==enable)return;
        subscribed=enable;
        if(enable){
            lastFrame=-1;nextFrame=0;
            CompositionTarget.Rendering+=Render;
        }else CompositionTarget.Rendering-=Render;
    }
    void Request(){
        lastRequest=Environment.TickCount64;
        sample(); // Each surface drops busy frames; no queued capture work.
    }
    void Probe(object? sender,EventArgs e){
        if(!IsEnabled)return;
        long now=Environment.TickCount64;
        if(now<retryAt)return;
        retryAt=0;
        SetProbeInterval();
        if(version!=Volatile.Read(ref displayVersion))Moved();
        if(now>=activeUntil)Follow(false);
        if(!subscribed || now-lastRequest>=probe.Interval.TotalMilliseconds)Request();
    }
    void Render(object? sender,EventArgs e){
        if(!subscribed)return;
        if(Environment.TickCount64>=activeUntil){Follow(false);return;}
        long frame=((RenderingEventArgs)e).RenderingTime.Ticks;
        if(frame==lastFrame)return;
        if(frame<lastFrame)nextFrame=0;
        lastFrame=frame;
        if(TakeFrame(frame,period,ref nextFrame))Request();
    }

    // WPF can tick at the faster monitor's rate. Keep a fractional-ms deadline
    // for this window, tolerate compositor jitter and never replay late frames.
    internal static bool TakeFrame(long frame,long period,ref long next){
        if(period<=0)return true; // Unknown display: use every compositor frame.
        if(frame+period/5<next)return false;
        next=(next==0 || frame-next>=period?frame:next)+period;
        return true;
    }
    void ReadDisplay(bool force){
        int current=Volatile.Read(ref displayVersion);
        var hwnd=new WindowInteropHelper(owner).Handle;
        nint screen=hwnd==0?0:MonitorFromWindow(hwnd,2);
        if(!force && monitor==screen && version==current)return;
        monitor=screen;version=current;
        DisplayHz=RefreshHz(screen);
        period=DisplayHz>1?(long)Math.Round((double)TimeSpan.TicksPerSecond/DisplayHz):0;
        nextFrame=0;
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct MonitorInfo {
        public int Size;
        public Win32.RECT Screen,Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device;
    }
    // DEVMODEW, wingdi.h. Only dmSize and dmDisplayFrequency are needed.
    [StructLayout(LayoutKind.Explicit,Size=220)]
    struct DisplayMode {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public int Frequency;
    }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfoW(nint screen,ref MonitorInfo info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device,int index,ref DisplayMode mode);
    static int RefreshHz(nint screen){
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        var mode=new DisplayMode{Size=(ushort)Marshal.SizeOf<DisplayMode>()};
        return screen!=0 && GetMonitorInfoW(screen,ref info) && EnumDisplaySettingsW(info.Device,-1,ref mode)
            && mode.Frequency>1?mode.Frequency:0;
    }
}
