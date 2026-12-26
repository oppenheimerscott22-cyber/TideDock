using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using static TideDock.Native.Win32;

namespace TideDock.Native;

internal readonly record struct Desk(nint Monitor,int X,int Top,int Right,int Bottom,double Scale,bool Primary) {
    public int Width=>Right-X;
    public int Px(double dip)=>(int)Math.Round(dip*Scale);
    [StructLayout(LayoutKind.Sequential)]internal struct MI{public int Size;public RECT Bounds,Work;public int Flags;}
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint m,ref MI i);
    delegate bool Walker(nint m,nint dc,nint r,nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc,nint clip,Walker walker,nint param);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint w,int mode);
    internal static Desk[] List(){
        List<Desk> all=[];
        EnumDisplayMonitors(0,0,(m,dc,r,p)=>{
            MI info=new(){Size=Marshal.SizeOf<MI>()};
            if(GetMonitorInfoW(m,ref info)){
                var b=info.Bounds;
                double s=GetDpiForMonitor(m,0,out uint dpi,out _)==0 && dpi>=96 ? dpi/96d:1;
                all.Add(new(m,b.Left,b.Top,b.Right,b.Bottom,s,(info.Flags&1)!=0));
            }
            return true;
        },0);
        return all.OrderByDescending(x=>x.Primary).ToArray();
    }
    public bool Covered(nint foreground){
        if(foreground==0 || IsIconic(foreground) || MonitorFromWindow(foreground,0)!=Monitor ||
           !GetWindowRect(foreground,out var r) || r.Left>X || r.Right<Right || r.Top>Top || r.Bottom<Bottom)return false;
        if(Services.DockLayout.Class(foreground) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "Windows.UI.Core.CoreWindow" or "TopLevelWindowForOverflowXamlIsland" or "XamlExplorerHostIslandWindow" or
            "ControlCenterWindow" or "Windows.UI.Composition.DesktopWindowContentBridge")return false;
        GetWindowThreadProcessId(foreground,out uint pid);
        try{
            using var p=Process.GetProcessById((int)pid);
            return p.ProcessName is not ("ShellExperienceHost" or "ShellHost" or "StartMenuExperienceHost" or "SearchHost" or "TextInputHost");
        }catch{return false;}
    }
}

// One small AppBar per screen reserves only the difference from the work area
// Explorer already keeps. Removing it restores the shell's original allocation.
internal sealed class BottomMargin:IDisposable {
    [StructLayout(LayoutKind.Sequential)]struct ABData {
        public uint Size;public nint Window;public uint Message,Edge;public RECT Rect;public nint Param;
    }
    [DllImport("shell32.dll")]static extern nuint SHAppBarMessage(uint type,ref ABData data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessageW(string name);
    static readonly uint created=RegisterWindowMessageW("TaskbarCreated");
    readonly HwndSource source;
    readonly Desk desk;
    readonly uint callback=0x8000+72;
    ABData data;
    bool added,dirty=true,reset;
    public BottomMargin(Desk d){
        desk=d;
        source=new HwndSource(new HwndSourceParameters("TideDock.Reservation",1,1){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080,
            PositionX=d.X+1,PositionY=d.Bottom-1
        });
        source.AddHook(Message);
        data=new(){Size=(uint)Marshal.SizeOf<ABData>(),Window=source.Handle,Message=callback,Edge=3};
        added=SHAppBarMessage(0,ref data)!=0;
        Update();
    }
    nint Message(nint h,int msg,nint w,nint l,ref bool handled){
        if(msg==callback && w==1)dirty=true;
        if(created!=0 && msg==created)reset=true;
        return 0;
    }
    public void Update(){
        if(reset||!added){
            reset=false;
            if(added)SHAppBarMessage(1,ref data);
            data.Rect=default;
            added=SHAppBarMessage(0,ref data)!=0;
            dirty=true;
        }
        if(!added||!dirty)return;
        dirty=false;
        int top=desk.Bottom-desk.Px(65);
        var next=data;
        next.Rect=new(){Left=desk.X,Right=desk.Right,Top=top,Bottom=desk.Bottom};
        if(SHAppBarMessage(2,ref next)==0)return;
        next.Rect.Top=Math.Min(top,next.Rect.Bottom);
        if(next.Rect.Equals(data.Rect))return;
        if(SHAppBarMessage(3,ref next)!=0){
            data=next;var b=data.Rect;
            SetWindowPos(source.Handle,0,b.Left,b.Top,Math.Max(b.Right-b.Left,1),Math.Max(b.Bottom-b.Top,1),SWP_NOACTIVATE|SWP_NOZORDER);
        }
    }
    public void Dispose(){
        if(added){added=false;SHAppBarMessage(1,ref data);}
        source.RemoveHook(Message);source.Dispose();
    }
}

internal sealed class DesktopLease:IDisposable {
    Process? guard;
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(nint hwnd,uint command);
    public async Task Connect(){
        var child=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"TideGuard.exe"),Environment.ProcessId.ToString()){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=Encoding.ASCII,StandardOutputEncoding=Encoding.ASCII
        })??throw new IOException("guard not started");
        guard=child;
        if(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(4))!="READY")throw new IOException("no guard");
    }
    public void Send(char code){
        var g=guard;
        if(g==null||g.HasExited)throw new IOException("guard unavailable");
        g.StandardInput.Write(code);g.StandardInput.Flush();
    }
    static void Emergency(){
        EnumWindows((h,_)=>{
            if(!IsWindowVisible(h) && Services.DockLayout.Class(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"){
                GetWindowThreadProcessId(h,out uint id);
                try{using var p=Process.GetProcessById((int)id);if(p.ProcessName=="explorer")ShowWindowAsync(h,SW_SHOWNOACTIVATE);}catch{}
            }
            return true;
        },0);
    }
    public void Dispose(){
        var g=guard;
        if(g==null)return;
        try{Send('Q');g.StandardInput.Close();if(!g.WaitForExit(550))Emergency();}
        catch{Emergency();}
        finally{g.Dispose();guard=null;}
    }
}
