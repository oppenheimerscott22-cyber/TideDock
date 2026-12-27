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
    internal static bool Visible=>GetWindowThreadProcessId(FindWindowW("Shell_TrayWnd",null),out var pid)!=0 && Flyout(pid)!=0;
    internal static (int X,int Y) Place(Desk desk,int center,int top,int width,int height){
        int gap=desk.Px(9);
        int gx=Math.Clamp((desk.Width-width)/2,0,gap);
        int gy=Math.Clamp((desk.Bottom-desk.Top-height)/2,0,gap);
        int x=Math.Clamp(center-width/2,desk.X+gx,Math.Max(desk.X+gx,desk.Right-width-gx));
        int y=Math.Clamp(top-height-gap,desk.Top+gy,Math.Max(desk.Top+gy,desk.Bottom-height-gy));
        return (x,y);
    }
    internal static bool EnsureAnchor(nint pane,RECT box,(Desk Screen,int Center,int Top) anchor){
        var (x,y)=Place(anchor.Screen,anchor.Center,anchor.Top,box.Right-box.Left,box.Bottom-box.Top);
        if(box.Left==x && box.Top==y)return true;
        // Never resize Explorer. It can choose a new size on a DPI handoff.
        SetWindowPos(pane,0,x,y,0,0,SWP_NOACTIVATE|SWP_NOZORDER|1|0x4000);
        return false;
    }
    // A delayed dismissal must not invoke Explorer's button after it has
    // already closed the popup, since that would reopen it.
    internal static Task Dismiss(nint expected)=>Task.Run(()=>{
        try{Toggle(default,0,0,expected);}
        catch(Exception ex){App.Log("tray dismiss "+ex.GetType().Name);}
    });
    // null means the pane was closing or a duplicate click was coalesced.
    static bool? Toggle(Desk desk,int center,int top,nint expected=0){
        nint bar=FindWindowW("Shell_TrayWnd",null);
        if(bar==0 || GetWindowThreadProcessId(bar,out uint pid)==0)return false;
        nint bridge=0;
        EnumChildWindows(bar,(child,_)=>{
            if(DockLayout.Class(child)!="Windows.UI.Composition.DesktopWindowContentBridge")return true;
            bridge=child;return false;
        },0);
        if(bridge==0)return false;
        // Resolve the shell button in a single accessibility round-trip.
        var cache=new CacheRequest{TreeScope=TreeScope.Element};
        cache.Add(AutomationElement.NameProperty);
        cache.Add(InvokePattern.Pattern);
        using var scope=cache.Activate();
        var parent=AutomationElement.FromHandle(bridge);
        var filter=new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty,"SystemTrayIcon"),
            new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.NormalButton"));
        var candidates=parent.FindAll(TreeScope.Descendants,filter);
        foreach(AutomationElement node in candidates){
            var name=node.Cached.Name;
            if(!name.Contains("隐藏的图标") && !name.Contains("隐藏图标") &&
               !name.Contains("隱藏的圖示") && !name.Contains("hidden icons",StringComparison.OrdinalIgnoreCase))continue;
            if(!node.TryGetCachedPattern(InvokePattern.Pattern,out var obj) || obj is not InvokePattern invoke)continue;
            nint visible=Flyout(pid);
            if(expected!=0 && visible!=expected)return null;
            bool closing=visible!=0;
            invoke.Invoke();
            if(closing)return null;
            for(int i=0;i<60;i++){
                if(i>0)Thread.Sleep(8);
                var hwnd=Flyout(pid);
                if(hwnd==0 || !GetWindowRect(hwnd,out var r))continue;
                if(r.Right-r.Left<20||r.Bottom-r.Top<20)continue;
                EnsureAnchor(hwnd,r,(desk,center,top));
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
