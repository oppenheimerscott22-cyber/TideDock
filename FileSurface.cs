using System.Runtime.InteropServices;
using TideDock.Services;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// Repaint after the shell has finished sizing a file view. Never assign opacity,
// change a process-wide theme or extend a DWM frame into document contents.
internal sealed class FileSurface {
    delegate bool Child(nint h,nint data);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(nint h,Child visit,nint data);
    [DllImport("user32.dll")]static extern bool RedrawWindow(nint h,nint area,nint region,uint flags);
    [DllImport("user32.dll")]static extern bool IsIconic(nint h);
    nint active;
    RECT previous;
    long due;
    uint owner;
    bool eligible;
    static bool FileWindow(nint h){
        string cls=DockLayout.Class(h);
        if(cls!="CabinetWClass" && cls!="#32770")return false;
        bool view=false,field=false;
        EnumChildWindows(h,(child,_)=>{
            var kind=DockLayout.Class(child);
            view|=kind=="SHELLDLL_DefView";
            field|=kind=="ComboBoxEx32" || kind=="Edit" || kind=="DirectUIHWND";
            return !view || !field;
        },0);
        return view && (cls=="CabinetWClass" || field);
    }
    public void Tick(nint h,long now){
        if(h!=active){
            active=h;eligible=false;due=0;previous=default;
            if(h==0 || GetWindowThreadProcessId(h,out owner)==0)return;
            string c=DockLayout.Class(h);
            if(c is "CabinetWClass" or "#32770")due=now+220;
            return;
        }
        if(h==0 || (!eligible && due==0))return;
        if(!GetWindowRect(h,out var rect) || !IsWindowVisible(h) || IsIconic(h))return;
        if(!previous.Equals(rect)){previous=rect;due=now+180;return;}
        if(due==0 || now<due)return;
        due=0;
        eligible=GetWindowThreadProcessId(h,out var pid)!=0 && pid==owner && h==GetForegroundWindow() && FileWindow(h);
        if(eligible)RedrawWindow(h,0,0,0x0001|0x0004|0x0080|0x0400);
    }
}
