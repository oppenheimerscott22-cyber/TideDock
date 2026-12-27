using System.Runtime.InteropServices;
using static TideDock.Native.Win32;
using static TideDock.Panels.CapsuleGlass;

namespace TideDock.Native;

// Only for a verified shell host while a TideGlass plate is attached. Never
// switch off system transparency globally. On failure leave the host native.
internal sealed class ShellBackdrop:IDisposable {
    const string Tag="TideDock.ShellBackdrop";
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint GetPropW(nint h,string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool SetPropW(nint h,string name,nint value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint RemovePropW(nint h,string name);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint h,int k,out int value,int size);
    nint window,stamp;
    uint pid;
    static int Read(nint h)=>DwmGetWindowAttribute(h,BackdropAttribute,out int v,4)==0?v:-1;
    bool Owned=>window!=0 && GetWindowThreadProcessId(window,out uint id)!=0 && id==pid && GetPropW(window,Tag)==stamp;
    internal bool Intact=>Owned && Read(window)==NoBackdrop;
    // On its initial XAML load the frame may restore its exact launch brush.
    // Only retry that original value, under our original PID + HWND lease.
    internal bool RecoverLaunch(){
        if(stamp==0 || !Owned || Read(window)!=(int)(stamp&255)-1)return false;
        int value=NoBackdrop;
        return DwmSetWindowAttribute(window,BackdropAttribute,ref value,4)==0 && Intact;
    }
    internal bool Acquire(nint h){
        Dispose();
        if(h==0 || GetWindowThreadProcessId(h,out pid)==0 || GetPropW(h,Tag)!=0)return false;
        int before=Read(h);
        if(before is <0 or >4)return false;
        window=h;
        if(before==NoBackdrop)return true;
        // The guard can recover even AUTO (zero) on abnormal termination.
        stamp=((nint)Environment.ProcessId<<8)|(before+1);
        int none=NoBackdrop;
        if(SetPropW(h,Tag,stamp) && DwmSetWindowAttribute(h,BackdropAttribute,ref none,4)==0 && Intact)return true;
        Dispose();return false;
    }
    public void Dispose(){
        if(stamp!=0 && Owned){
            int prior=(int)(stamp&255)-1;
            if(Read(window)==NoBackdrop)DwmSetWindowAttribute(window,BackdropAttribute,ref prior,4);
            RemovePropW(window,Tag);
        }
        window=stamp=0;
    }
}
