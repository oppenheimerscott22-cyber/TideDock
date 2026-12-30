using System.Runtime.InteropServices;

namespace TideDock.Native;

internal static class ModalRecovery {
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L,T,R,B; }
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern nint GetWindow(nint h,uint cmd);
    static bool OwnedBy(nint dialog,nint owner){
        for(int i=0;i<12 && dialog!=0;i++){
            dialog=GetWindow(dialog,4);
            if(dialog==owner)return true;
        }
        return false;
    }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h,out Rect r);
    [DllImport("user32.dll")] static extern nint MonitorFromRect(ref Rect r,uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint z,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint h,int cmd);
    static bool Valid(nint owner,nint dialog) =>
        owner!=0 && dialog!=0 && dialog!=owner && !IsWindowEnabled(owner) &&
        IsWindowVisible(owner) && IsWindowVisible(dialog) && IsWindowEnabled(dialog) &&
        OwnedBy(dialog,owner) &&
        GetWindowThreadProcessId(owner,out var a)!=0 && GetWindowThreadProcessId(dialog,out var b)!=0 && a==b;
    static void Recenter(nint owner,nint dialog){
        if(IsIconic(owner)||IsIconic(dialog)||!GetWindowRect(owner,out var o)||!GetWindowRect(dialog,out var d)
            ||d.R<=d.L||d.B<=d.T||MonitorFromRect(ref d,0)!=0||MonitorFromRect(ref o,0)==0)return;
        SetWindowPos(dialog,0,(o.L+o.R-d.R+d.L)/2,(o.T+o.B-d.B+d.T)/2,0,0,0x4015);
    }
    internal static void CheckOwner(nint owner){
        if(owner==0 || IsWindowEnabled(owner) || IsIconic(owner))return;
        var dialog=GetWindow(owner,6);
        if(Valid(owner,dialog))Recenter(owner,dialog);
    }
    internal static void Observe(nint foreground){
        if(foreground==0)return;
        var owner=GetWindow(foreground,4);
        if(Valid(owner,foreground))Recenter(owner,foreground);
        else CheckOwner(foreground);
    }
    internal static bool Reveal(nint owner){
        if(IsWindowEnabled(owner))return false;
        var dialog=GetWindow(owner,6);
        if(!Valid(owner,dialog))return false;
        if(IsIconic(owner))ShowWindowAsync(owner,9);
        if(IsIconic(dialog))ShowWindowAsync(dialog,9);
        Recenter(owner,dialog);
        SetForegroundWindow(dialog);
        return true;
    }
}
