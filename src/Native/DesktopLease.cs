using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static TideDock.Native.Win32;

namespace TideDock.Native;

internal readonly record struct Desk(nint Monitor,int X,int Top,int Right,int Bottom,double Scale,bool Primary) {
    public int Width=>Right-X;
    public int Px(double dip)=>(int)Math.Round(dip*Scale);
    [StructLayout(LayoutKind.Sequential)]internal struct MI{public int Size;public RECT Bounds,Work;public int Flags;}
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint m,ref MI i);
    internal RECT? FreeSide(POINT p,int left,int right,int top){
        if(p.Y<top || p.Y>=Bottom || p.X<X || p.X>=Right || (p.X>=left && p.X<right))return null;
        MI info=new(){Size=Marshal.SizeOf<MI>()};
        if(!GetMonitorInfoW(Monitor,ref info) || info.Work.Bottom!=Bottom || info.Work.Top>top ||
           p.X<info.Work.Left || p.X>=info.Work.Right)return null;
        var area=info.Work;
        area.Top=top;
        if(p.X<left)area.Right=Math.Min(area.Right,left);
        else area.Left=Math.Max(area.Left,right);
        return area;
    }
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
    // With the work area extended, a normal maximized window can cover all
    // four monitor edges too. Only borderless fullscreen should hide the dock.
    internal static bool MaximizedDesktop(nint hwnd){
        const long maximize=0x01000000,caption=0x00C00000,thickFrame=0x00040000;
        long style=GetWindowLongPtrW(hwnd,-16);
        return (style&maximize)!=0 && ((style&caption)==caption || (style&thickFrame)!=0);
    }
    [DllImport("user32.dll")] static extern nint WindowFromPoint(POINT point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd,uint flags);
    internal bool HideForPlayback(nint foreground){
        if(foreground!=0 && MonitorFromWindow(foreground,0)==Monitor)
            return IsWindowVisible(foreground)&&Covered(foreground);
        // Focus may be on another display while a borderless player keeps running.
        // Only test the exposed window, never enumerate background processes.
        var center=WindowFromPoint(new POINT{X=X+Width/2,Y=Top+(Bottom-Top)/2});
        var other=center==0?0:GetAncestor(center,2);
        return other!=0&&IsWindowVisible(other)&&Covered(other);
    }
    public bool Covered(nint foreground){
        if(foreground==0 || IsIconic(foreground) || MonitorFromWindow(foreground,0)!=Monitor ||
           !GetWindowRect(foreground,out var r) || r.Left>X+2 || r.Right<Right-2 || r.Top>Top+2 || r.Bottom<Bottom-2)return false;
        if(MaximizedDesktop(foreground))return false;
        if(Services.DockLayout.Class(foreground) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "TopLevelWindowForOverflowXamlIsland" or "XamlExplorerHostIslandWindow" or
            "ControlCenterWindow" or "Windows.UI.Composition.DesktopWindowContentBridge")return false;
        GetWindowThreadProcessId(foreground,out uint pid);
        try{
            using var p=Process.GetProcessById((int)pid);
            return p.ProcessName is not ("ShellExperienceHost" or "ShellHost" or "StartMenuExperienceHost" or "SearchHost" or "TextInputHost" or "LockApp" or "TideDock" or "AI-Island" or "wallpaper32" or "wallpaper64" or "DeskBox");
        }catch{return false;}
    }
}

internal sealed class DesktopLease:IDisposable {
    Process? guard;
    internal bool Exited=>guard is {HasExited:true};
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
