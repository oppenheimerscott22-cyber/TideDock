using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using TideDock.Services;
using TideDock.Views;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// Never change the target's opacity or draw on top of its text. Opaque XAML
// remains opaque. Native backdrops are limited to verified shell windows.
internal sealed class ShellAdapter : IDisposable {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint FindWindowExW(nint parent,nint after,string cls,string? title);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint h,int msg,nint w,nint l);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h,int key,out int value,int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h,int key,out RECT value,int size);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint h);
    public static bool IconsVisible()=>!Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced","HideIcons",0),1);
    public static void ToggleIcons(){
        // Ask Explorer to execute View > Show desktop icons. No persistent hook.
        EnumWindows((h,_)=>{
            if(DockLayout.Class(h) is not ("Progman" or "WorkerW"))return true;
            nint view=FindWindowExW(h,0,"SHELLDLL_DefView",null);
            if(view==0 || FindWindowExW(view,0,"SysListView32",null)==0)return true;
            if(!OwnShellProcess(view,"explorer"))return true;
            return !PostMessageW(view,0x111,0x7402,0);
        },0);
    }
    static bool OwnShellProcess(nint h,string expected){
        try{
            GetWindowThreadProcessId(h,out uint id);
            using var p=Process.GetProcessById((int)id);
            return p.ProcessName.Equals(expected,StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }
    internal static string Category(string exe,string cls)=> (exe.ToLowerInvariant(),cls) switch{
        ("explorer","CabinetWClass")=>"Explorer",
        ("startmenuexperiencehost" or "searchhost" or "searchapp","Windows.UI.Core.CoreWindow" or "Windows.UI.Composition.DesktopWindowContentBridge")=>"Start",
        ("shellexperiencehost" or "shellhost","Windows.UI.Core.CoreWindow" or "ControlCenterWindow" or "XamlExplorerHostIslandWindow")=>"Notifications",
        ("systemsettings","Windows.UI.Core.CoreWindow" or "WinUIDesktopWin32WindowClass")=>"Settings",
        _=>""
    };
    static string Identify(nint h){
        try{
            string c=DockLayout.Class(h);
            if(c=="ApplicationFrameWindow"){
                var child=FindWindowExW(h,0,"Windows.UI.Core.CoreWindow",null);
                return child!=0 && OwnShellProcess(child,"SystemSettings")?"Settings":"";
            }
            GetWindowThreadProcessId(h,out uint pid);
            using var p=Process.GetProcessById((int)pid);
            return Category(p.ProcessName,c);
        }catch{return "";}
    }
    nint target;
    string category="";
    RECT last;
    long due,nextTheme,requestedAt;
    double scale;
    bool dark,enabled;
    int previousMask;
    readonly ShellRegions regions=new();
    internal bool LiquidGlass;
    Task<Rect[]>? pending;
    bool retryEmpty;
    readonly System.Windows.Threading.Dispatcher ui=System.Windows.Threading.Dispatcher.CurrentDispatcher;
    Rect[] shown=[];
    internal readonly record struct Surface(int Flag,float Blur,float Radius,uint Tint,uint Stroke=0);
    internal static Surface Profile(string kind,bool dark)=>kind switch{
        "Explorer"=>new(1,0,0,0),
        "Start"=>new(2,25,15,0x25323232),
        "Notifications"=>new(4,25,15,0x25323232),
        "Settings"=>new(8,0,8,dark?0x09FFFFFFu:0x55FFFFFFu,dark?0x19000000u:0x0F000000u),
        _=>default
    };
    Surface profile;
    const int SystemBackdrop=38,Transient=3;
    int? previousBackdrop;
    uint backdropPid;
    bool ShellWindow(nint h,out uint pid){
        if(category=="Explorer")return ExplorerWindow(h,out pid);
        pid=0;
        return category=="Settings" && GetWindowThreadProcessId(h,out pid)!=0 && Identify(h)=="Settings";
    }
    static bool ExplorerWindow(nint h,out uint pid){
        pid=0;
        if(DockLayout.Class(h)!="CabinetWClass" || GetWindowThreadProcessId(h,out pid)==0)return false;
        try{
            using var p=Process.GetProcessById((int)pid);
            return string.Equals(p.MainModule?.FileName,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }
    void Acrylic(){
        if(!ShellWindow(target,out var pid) || GetForegroundWindow()!=target ||
            DwmGetWindowAttribute(target,SystemBackdrop,out int current,4)!=0 || current is <0 or >4 || current==Transient)return;
        // Yield if another theme changed the attribute during the lease.
        if(previousBackdrop.HasValue)return;
        int value=Transient;
        if(DwmSetWindowAttribute(target,SystemBackdrop,ref value,4)==0){
            previousBackdrop=current;backdropPid=pid;
        }
    }
    void Clear(){
        if(previousBackdrop is int restore && ShellWindow(target,out uint pid) && pid==backdropPid &&
           DwmGetWindowAttribute(target,SystemBackdrop,out int val,4)==0 && val==Transient)
            DwmSetWindowAttribute(target,SystemBackdrop,ref restore,4);
        previousBackdrop=null;
        pending=null;shown=[];regions.Dispose();last=default;due=0;
    }
    static bool ThemeValue(string key,int expected)=>Equals(Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",key,1),expected);
    public void Tick(nint h,long now,int mask){
        if(target!=h || previousMask!=mask){
            Dispose();
            target=h;previousMask=mask;
            if(h!=0 && mask!=0){
                category=Identify(h);
                if((ShellThemes.Bit(category)&mask)==0)category="";
            }
        }
        if(category=="")return;
        if(now>=nextTheme){
            bool current=ThemeValue("AppsUseLightTheme",0);
            bool allow=ThemeValue("EnableTransparency",1) && (ShellThemes.Current.Blocked&ShellThemes.Bit(category))==0;
            if(current!=dark || !allow)Clear();
            dark=current;enabled=allow;nextTheme=now+1250;
            profile=ShellThemes.Current.Get(category,dark);
        }
        if(!enabled || SystemParameters.HighContrast || !IsWindowVisible(h) || IsIconic(h) || GetForegroundWindow()!=h ||
           DwmGetWindowAttribute(h,14,out int cloak,4)!=0 || cloak!=0 ||
           DwmGetWindowAttribute(h,9,out RECT r,16)!=0){
            Clear();return;
        }
        if(profile.Flag==1){
            if(due==0){Acrylic();due=long.MaxValue;}
            return;
        }
        double dpi=Math.Clamp(GetDpiForWindow(h)/96d,1,4);
        if(!r.Equals(last) || scale!=dpi){
            bool moved=last.Right>last.Left;
            if(profile.Flag==8 && moved){
                pending=null;shown=[];regions.Dispose();due=0;
            }else Clear();
            if(profile.Flag==8 && !moved)Acrylic();
            last=r;scale=dpi;retryEmpty=true;
            if(moved){due=now+60;return;}
        }
        if(pending!=null){
            if(!pending.IsCompleted)return;
            var work=pending;pending=null;
            if(!work.IsCompletedSuccessfully || now-requestedAt>950 || Identify(h)!=category){
                Clear();return;
            }
            var parts=work.Result;
            if(!parts.SequenceEqual(shown)){
                if(parts.Length==0)regions.Dispose();
                else if(!regions.Place(h,parts,scale,profile,LiquidGlass)){Clear();return;}
                shown=parts;
            }
            due=now+(retryEmpty && parts.Length==0?80:profile.Flag==8?3500:1250);
            retryEmpty=false;
        }
        if(now<due || r.Right<=r.Left || r.Bottom<=r.Top)return;
        requestedAt=now;
        pending=ShellRegions.Find(h,profile.Flag,new Rect(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top),scale);
        if(pending==null){due=now+75;return;}
        var query=pending;
        _=query.ContinueWith(_=>{
            if(ui.HasShutdownStarted)return;
            ui.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,new Action(()=>{
                if(query!=pending || target!=h || GetForegroundWindow()!=h)return;
                try{Tick(h,Environment.TickCount64,mask);}catch{Clear();}
            }));
        },TaskScheduler.Default);
    }
    public void Dispose(){
        Clear();target=0;category="";previousMask=0;nextTheme=0;enabled=false;
    }
}

// Compositor-only motion for window state changes. No capture to disk, opacity changes,
// forced activation, window parking or replaying a close as a restore.
internal sealed class WindowCue:IDisposable {
    [StructLayout(LayoutKind.Sequential,Pack=1)]
    struct Properties {
        public uint Flags;
        public RECT Destination,Source;
        public byte Opacity;
        public int Visible,ClientArea;
    }
    [DllImport("dwmapi.dll")]static extern int DwmRegisterThumbnail(nint dst,nint src,out nint thumb);
    [DllImport("dwmapi.dll")]static extern int DwmUnregisterThumbnail(nint thumb);

    [DllImport("dwmapi.dll")]static extern int DwmUpdateThumbnailProperties(nint thumb,in Properties props);
    [DllImport("user32.dll")]static extern bool GetWindowDisplayAffinity(nint h,out uint affinity);
    nint thumbnail,source;
    HwndSource? host;
    uint owner;
    long stamp;
    Rect rect;
    double dx,dy;
    bool restore;
    static double Ease(double t){
        t=Math.Clamp(t,0,1);
        return t*t*(3-2*t);
    }
    // The center never overshoots the window. Only scale settles back, so
    // long diagonal flights don't bounce past the edge of the display.
    internal static Rect Pop(Rect box,double x,double y,double time,bool opening){
        var t=Math.Clamp(time,0,1);
        var travel=opening?1-Math.Pow(1-t,3)*(1+3*t):1-Ease(t);
        var size=opening?(t<.78?1.016*Ease(t/.78):1+.016*(1-Ease((t-.78)/.22))):travel;
        var scale=Math.Min(1,46/Math.Max(box.Width,box.Height));
        scale+=(1-scale)*size;
        double w=box.Width*scale,h=box.Height*scale;
        var cx=x+(box.X+box.Width*.5-x)*travel;
        var cy=y+(box.Y+box.Height*.5-y)*travel;
        return new Rect(cx-w*.5,cy-h*.5,w,h);
    }
    internal static int Openings,Closings;
    double Elapsed=>System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
    public void Play(nint hwnd,int x,int y,bool reverse,RECT? previous=null){
        Dispose();
        if(!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast||!IsWindowVisible(hwnd)
            || !GetWindowRect(hwnd,out var r) || GetWindowThreadProcessId(hwnd,out owner)==0 ||
            (GetWindowDisplayAffinity(hwnd,out uint affinity)&&affinity!=0))return;
        if(!reverse && previous.HasValue)r=previous.Value;
        if(!reverse && (r.Left<-16000||r.Top<-16000)){
            var wp=new WINDOWPLACEMENT{length=Marshal.SizeOf<WINDOWPLACEMENT>()};
            if(GetWindowPlacement(hwnd,ref wp))r=wp.rcNormalPosition;
        }
        if(r.Left<-16000||r.Top<-16000||r.Right-r.Left<100||r.Bottom-r.Top<90||y-r.Top<70)return;
        rect=new Rect(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
        Rect bounds=Rect.Union(rect,new Rect(x-24,y-24,48,48));
        bounds.Inflate(Math.Ceiling(rect.Width*.01)+2,Math.Ceiling(rect.Height*.01)+2);
        if(bounds.Width*bounds.Height>14000000)return;
        rect.Offset(-bounds.X,-bounds.Y);
        dx=x-bounds.X;dy=y-bounds.Y;restore=reverse;source=hwnd;
        try{
            host=new HwndSource(new HwndSourceParameters("TideDock · Motion",(int)bounds.Width,(int)bounds.Height){
                UsesPerPixelOpacity=true,WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x080000A0,
                PositionX=(int)bounds.X,PositionY=(int)bounds.Y});
            host.CompositionTarget.BackgroundColor=Colors.Transparent;
            host.RootVisual=new DrawingVisual();
            if(DwmRegisterThumbnail(host.Handle,hwnd,out thumbnail)!=0){Dispose();return;}
            if(!SetWindowPos(host.Handle,-1,(int)bounds.X,(int)bounds.Y,(int)bounds.Width,(int)bounds.Height,SWP_NOACTIVATE|0x40)){
                Dispose();return;
            }
            if(reverse)Openings++;else Closings++;
            stamp=System.Diagnostics.Stopwatch.GetTimestamp();
            CompositionTarget.Rendering+=Paint;
            Paint(null,EventArgs.Empty);
        }catch{Dispose();}
    }
    public void Expire(){if(host!=null && Elapsed>320)Dispose();}
    void Paint(object? sender,EventArgs args){
        double t=Elapsed/(restore?276:222);
        if(t>=1||host==null||!IsWindowVisible(source)||GetWindowThreadProcessId(source,out uint pid)==0||pid!=owner){
            Dispose();return;
        }
        Rect r=Pop(rect,dx,dy,t,restore);
        double fade=restore?Ease(t/.16)*(1-Ease((t-.78)/.22)):1-Ease((t-.69)/.31);
        var p=new Properties{
            Flags=1|4|8,Visible=1,Opacity=(byte)Math.Round(255*fade),
            Destination=new RECT{Left=(int)Math.Round(r.Left),Top=(int)Math.Round(r.Top),Right=(int)Math.Round(r.Right),Bottom=(int)Math.Round(r.Bottom)}
        };
        if(DwmUpdateThumbnailProperties(thumbnail,in p)!=0)Dispose();
    }
    public void Dispose(){
        CompositionTarget.Rendering-=Paint;
        if(thumbnail!=0){DwmUnregisterThumbnail(thumbnail);thumbnail=0;}
        host?.Dispose();host=null;source=0;
    }
}
