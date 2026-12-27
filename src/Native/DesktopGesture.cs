using System.Runtime.InteropServices;
using Accessibility;
using TideDock.Services;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// Watches the mouse button transition only. No keyboard registration or input suppression.
// Explorer remains responsible for opening desktop items and drawing selection boxes.
internal sealed class DesktopGesture : IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct Device {
        public ushort page,usage; public uint flags; public nint hwnd;
    }
    [StructLayout(LayoutKind.Explicit,Size=48)] struct MousePacket {
        [FieldOffset(0)] public uint type;
        [FieldOffset(28)] public ushort buttons;
    }
    [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterRawInputDevices(in Device device,uint count,uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(nint h,uint command,out MousePacket packet,ref uint size,uint header);
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int id);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint h,uint flag);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint FindWindowW(string cls,string? text);
    bool registered;
    long first,lockUntil;
    int generation;
    POINT at;
    Action? onDrop;
    bool watchPair,fromDesktop;
    POINT down;
    public bool Active=>registered&&watchPair;
    public void Configure(nint target,bool enable,Action? layoutChanged=null){
        if(watchPair!=enable){generation++;first=0;}
        watchPair=enable;onDrop=layoutChanged;
        enable|=layoutChanged!=null;
        if(registered==enable)return;
        Device d=new(){page=1,usage=2,flags=enable?0x100u:1u,hwnd=enable?target:0};
        if(!RegisterRawInputDevices(in d,1,(uint)Marshal.SizeOf<Device>())){
            App.Log("desktop click registration failed: "+Marshal.GetLastWin32Error());
            return;
        }
        registered=enable;generation++;first=0;fromDesktop=false;
    }
    static bool Desktop(POINT p){
        nint win=WindowFromPoint(p);
        if(win==0 || DockLayout.Class(win) is not ("SysListView32" or "SHELLDLL_DefView" or "WorkerW" or "Progman"))return false;
        if(DockLayout.Class(GetAncestor(win,2)) is not ("WorkerW" or "Progman"))return false;
        GetWindowThreadProcessId(FindWindowW("Shell_TrayWnd",null),out uint shell);
        return shell!=0 && GetWindowThreadProcessId(win,out uint id)!=0 && id==shell;
    }
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(nint hwnd,uint obj,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IAccessible list);
    internal static bool Blank(int x,int y){
        try{
            POINT p=new(){X=x,Y=y};
            if(!Desktop(p))return false;
            var h=WindowFromPoint(p);
            // Bind the hit test to Explorer's own list, not to the wallpaper under it.
            if(DockLayout.Class(h)!="SysListView32")return !ShellAdapter.IconsVisible();
            var iid=typeof(IAccessible).GUID;
            if(AccessibleObjectFromWindow(h,0xFFFFFFFC,ref iid,out var list)!=0 || list==null)return false;
            return list.accHitTest(x,y) is int child && child==0;
        }catch{return false;}
    }
    internal static bool Pair(long gap,int dx,int dy)=>gap>=0 && gap<=GetDoubleClickTime() &&
        Math.Abs(dx)<=Math.Max(1,GetSystemMetrics(36)/2) && Math.Abs(dy)<=Math.Max(1,GetSystemMetrics(37)/2);
    public void Input(nint raw){
        if(!registered)return;
        uint bytes=48;
        if(GetRawInputData(raw,0x10000003,out var packet,ref bytes,24)!=48 || packet.type!=0 ||
           (packet.buttons&15)==0)return;
        int main=GetSystemMetrics(23)==0?1:4;
        if((packet.buttons&(main<<1))!=0){
            if(fromDesktop && onDrop!=null && GetCursorPos(out var end) &&
               (Math.Abs(end.X-down.X)>4 || Math.Abs(end.Y-down.Y)>4) && Desktop(end))onDrop();
            fromDesktop=false;
        }
        if((packet.buttons&5)==0)return;
        fromDesktop=onDrop!=null && (packet.buttons&main)!=0 && GetCursorPos(out down) && Desktop(down);
        if(!watchPair || (packet.buttons&main)==0 || GetAsyncKeyState(0x11)<0 ||
           GetAsyncKeyState(0x10)<0 || GetAsyncKeyState(0x12)<0 || !GetCursorPos(out var p) || !Desktop(p)){
            first=0;return;
        }
        Accept(p.X,p.Y,Environment.TickCount64);
    }
    internal async void Accept(int x,int y,long now){
        if(!registered||now<lockUntil)return;
        if(first==0 || !Pair(now-first,x-at.X,y-at.Y)){at=new POINT{X=x,Y=y};first=now;return;}
        var before=at;
        first=0;lockUntil=now+GetDoubleClickTime();
        int epoch=generation;
        bool visible=ShellAdapter.IconsVisible();
        if(!await Task.Run(()=>Blank(x,y) && (before.X==x && before.Y==y || Blank(before.X,before.Y))))return;
        if(epoch!=generation || !registered || Environment.TickCount64-now>600 || !Desktop(new POINT{X=x,Y=y}) ||
           ShellAdapter.IconsVisible()!=visible)return;
        ShellAdapter.ToggleIcons();
    }
    public void Dispose(){Configure(0,false);}
}
