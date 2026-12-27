using System.Runtime.InteropServices;
using System.Windows.Automation;
using TideDock.Services;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// The shell already owns the notification icons. Invoke just its chevron, not the
// entire taskbar, then anchor its transient flyout over the originating capsule.
internal static class TrayFlyout {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint FindWindowW(string name,string? title);
    delegate bool Child(nint hwnd,nint data);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(nint parent,Child cb,nint param);
    static int opening;
    static long last;
    static nint Flyout(uint owner){
        nint pane=FindWindowW("TopLevelWindowForOverflowXamlIsland",null);
        return pane!=0 && IsWindowVisible(pane) && GetWindowThreadProcessId(pane,out uint id)!=0 && id==owner ? pane:0;
    }
    // null means the pane was closing or a duplicate click was coalesced.
    static bool? Toggle(Desk desk,int center,int top){
        nint bar=FindWindowW("Shell_TrayWnd",null);
        if(bar==0 || GetWindowThreadProcessId(bar,out uint pid)==0)return false;
        nint bridge=0;
        EnumChildWindows(bar,(child,_)=>{
            if(DockLayout.Class(child)!="Windows.UI.Composition.DesktopWindowContentBridge")return true;
            bridge=child;return false;
        },0);
        if(bridge==0)return false;
        var parent=AutomationElement.FromHandle(bridge);
        var filter=new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty,"SystemTrayIcon"),
            new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.NormalButton"));
        var candidates=parent.FindAll(TreeScope.Descendants,filter);
        foreach(AutomationElement node in candidates){
            var name=node.Current.Name;
            if(!name.Contains("隐藏的图标") && !name.Contains("隐藏图标") &&
               !name.Contains("隱藏的圖示") && !name.Contains("hidden icons",StringComparison.OrdinalIgnoreCase))continue;
            if(!node.TryGetCurrentPattern(InvokePattern.Pattern,out var obj) || obj is not InvokePattern invoke)continue;
            bool closing=Flyout(pid)!=0;
            invoke.Invoke();
            if(closing)return null;
            for(int i=0;i<60;i++){
                if(i>0)Thread.Sleep(8);
                var hwnd=Flyout(pid);
                if(hwnd==0 || !GetWindowRect(hwnd,out var r))continue;
                if(r.Right-r.Left<20||r.Bottom-r.Top<20)continue;
                // Re-read after WM_DPICHANGED instead of resizing Windows' own popup.
                for(int pass=0;pass<2;pass++){
                    int offset=desk.Px(9),width=r.Right-r.Left,height=r.Bottom-r.Top;
                    int x=Math.Clamp(center-width/2,desk.X+offset,Math.Max(desk.X+offset,desk.Right-width-offset));
                    int y=Math.Max(desk.Top+offset,top-height-offset);
                    if(Flyout(pid)!=hwnd)break;
                    SetWindowPos(hwnd,0,x,y,0,0,SWP_NOACTIVATE|SWP_NOZORDER|1|0x4000);
                    if(pass==0){
                        // Wait only for actual DPI/position changes; same-DPI opens settle quickly.
                        for(int step=0;step<8;step++){
                            if(step>0)Thread.Sleep(4);
                            if(!GetWindowRect(hwnd,out var next))return false;
                            r=next;
                            if(next.Left==x && next.Top==y)break;
                        }
                        if(r.Left==x && r.Top==y && r.Right-r.Left==width && r.Bottom-r.Top==height)break;
                    }
                }
                return true;
            }
            return false;
        }
        return false;
    }
    public static async Task<bool?> Show(Desk desk,int center,int top){
        if(Environment.TickCount64-Interlocked.Read(ref last)<250 || Interlocked.CompareExchange(ref opening,1,0)!=0)return null;
        try{
            Interlocked.Exchange(ref last,Environment.TickCount64);
            return await Task.Run(()=>Toggle(desk,center,top));
        }catch(Exception ex){App.Log("tray: "+ex.GetType().Name);return false;}
        finally{Volatile.Write(ref opening,0);}
    }
}
