using System.Runtime.InteropServices;
using AI_Island.Native;
using TideMusic;

namespace AI_Island.Services;

// Only an explicit click can take this lease. A provider that publishes its
// minimized transport stays minimized. Other players need a protected frame
// off all monitors (including NetEase 3.1, whose CEF surface shrinks to 0x0).
internal sealed class PlayerBackground : IDisposable {
    const uint KeepZAndFocus=0x215; // NOSIZE | NOZORDER | NOACTIVATE | NOOWNERZORDER
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint h,uint flags);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(nint h);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")] static extern nint GetWindow(nint h,uint cmd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h,int key,out int value,int length);
    delegate bool MonitorProc(nint monitor,nint dc,ref Win32.RECT bounds,nint param);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorProc callback,nint param);
    readonly nint window;
    readonly uint pid;
    readonly HeartWindow.Placement before;
    bool acquired;
    int closed;
    internal bool InPlace {get;}
    PlayerBackground(nint h,uint owner,HeartWindow.Placement saved,bool inPlace){
        window=h;pid=owner;before=saved;InPlace=inPlace;
    }
    bool Owner=>Win32.GetWindowThreadProcessId(window,out var id)!=0 && id==pid;
    internal bool Protected=>Volatile.Read(ref closed)==0 && Owner && Win32.IsWindowVisible(window) &&
        IsWindowEnabled(window) && Win32.GetForegroundWindow()!=window &&
        (InPlace ? Win32.IsIconic(window) && HeartWindow.Covered(window) :
            !Win32.IsIconic(window) && MonitorFromWindow(window,0)==0 && HeartWindow.Active(window));
    static bool Independent(nint h,uint id){
        nint owner=GetWindow(h,4);
        // A window hidden from the taskbar can have an invisible owner.
        return owner==0 || (!Win32.IsWindowVisible(owner) &&
            Win32.GetWindowThreadProcessId(owner,out var actual)!=0 && actual==id);
    }
    internal static bool Possible(nint h,uint id,string app,bool inPlace)=>
        HeartWindow.Available(h,inPlace) && HeartWindow.Known(h,id,app) && IsWindowEnabled(h) &&
        Independent(h,id) && !IsHungAppWindow(h) && Win32.GetForegroundWindow()!=h &&
        (app!="cloudmusic" || NetEaseBar.Supported(h,id)) &&
        DwmGetWindowAttribute(h,14,out var cloak,4)==0 && cloak==0;
    internal static PlayerBackground? Open(nint h,uint id,string app,bool inPlace){
        if(!Possible(h,id,app,inPlace))return null;
        var wp=new HeartWindow.Placement{Size=Marshal.SizeOf<HeartWindow.Placement>()};
        if(!HeartWindow.GetWindowPlacement(h,ref wp) || wp.Mode!=2)return null;
        int w=wp.Right-wp.Left,height=wp.Bottom-wp.Top;
        if(!inPlace && (w is <420 or >8192 || height is <300 or >8192 || (long)w*height>36000000))return null;
        if(app=="cloudmusic" && (inPlace || w<740))return null;
        int x=int.MaxValue,y=int.MaxValue;
        bool Visit(nint mon,nint dc,ref Win32.RECT rect,nint p){
            if(rect.Left<x || (rect.Left==x && rect.Top<y)){x=rect.Left;y=rect.Top;}
            return true;
        }
        if(!EnumDisplayMonitors(0,0,Visit,0) || x==int.MaxValue || !Win32.IsIconic(h))return null;
        var lease=new PlayerBackground(h,id,wp,inPlace);
        try{
            AppDomain.CurrentDomain.ProcessExit+=lease.OnExit;
            lease.acquired=lease.Owner && HeartWindow.Begin(h,wp,inPlace);
            if(lease.acquired){
                if(inPlace){
                    if(lease.Protected)return lease;
                    lease.Dispose();return null;
                }
                // Windows clamps a completely disjoint restore rectangle. Keep
                // its single anchor pixel transparent, move clear, verify.
                wp.Mode=(int)Win32.SW_SHOWNOACTIVATE;wp.Flags=0;
                wp.Left=x-w+1;wp.Top=y-height+1;wp.Right=x+1;wp.Bottom=y+1;
                if(Win32.IsIconic(h) && HeartWindow.SetWindowPlacement(h,ref wp) &&
                    Win32.SetWindowPos(h,0,x-w-96,y-height-96,0,0,KeepZAndFocus) &&
                    HeartWindow.EnableOffscreenRead(h) && lease.Protected)return lease;
            }
        }catch{lease.Dispose();throw;}
        lease.Dispose();
        return null;
    }
    void OnExit(object? sender,EventArgs args)=>Dispose();
    public void Dispose(){
        if(Interlocked.Exchange(ref closed,1)!=0)return;
        AppDomain.CurrentDomain.ProcessExit-=OnExit;
        if(acquired && Owner)HeartWindow.Finish(window,Environment.ProcessId,before,InPlace);
    }
}
