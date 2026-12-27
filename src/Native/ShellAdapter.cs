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
                if(child!=0)return OwnShellProcess(child,"SystemSettings")?"Settings":"";
                // A minimized Settings frame can have no CoreWindow until it
                // is restored. Require both the system host and exact package.
                return OwnShellProcess(h,"ApplicationFrameHost") &&
                    DockLayout.IsSettingsId(DockCatalog.FrameAppId(h))?"Settings":"";
            }
            GetWindowThreadProcessId(h,out uint pid);
            using var p=Process.GetProcessById((int)pid);
            return Category(p.ProcessName,c);
        }catch{return "";}
    }
    nint target;
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(nint hwnd,uint cmd);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(POINT point);
    [DllImport("user32.dll")]static extern nint GetAncestor(nint h,uint flag);
    static int placementId;
    static nint launchedSettings;
    nint lastFocus;
    long nextCheck;
    // Settings has a separate lifetime. Do not drop its glass when a flyout
    // takes focus, or when the shell reuses an already visible frame.
    internal void TickSettings(nint focus,long now,bool active){
        var opened=launchedSettings;
        launchedSettings=0;
        if(!active){if(target!=0)Dispose();lastFocus=0;return;}
        if(opened==0 && focus==lastFocus && (target==0 || now<nextCheck))return;
        lastFocus=focus;nextCheck=now+250;
        nint h=opened!=0?opened:target;
        if(focus!=h && IsSettingsFrame(focus))h=focus;
        if(!IsSettingsFrame(h)||IsIconic(h))h=0;
        if(h!=0||target!=0)Tick(h,now,8);
    }
    static bool IsSettingsFrame(nint h)=>h!=0 && IsWindowVisible(h) &&
        DockLayout.Class(h) is ("ApplicationFrameWindow" or "Windows.UI.Core.CoreWindow" or "WinUIDesktopWin32WindowClass") &&
        Identify(h)=="Settings" && DwmGetWindowAttribute(h,14,out int cloak,4)==0 && cloak==0;
    static nint UniqueSettings(){
        nint found=0;
        EnumWindows((h,_)=>{
            if(!IsSettingsFrame(h))return true;
            if(found!=0){found=0;return false;}
            found=h;return true;
        },0);
        return found;
    }
    internal static bool MayRaise(nint origin,nint foreground,nint frame,long elapsed)=>
        frame!=0 && elapsed<1800 && (foreground==origin || foreground==0 || foreground==frame);
    // Only a launch from TideDock requests placement. Never follow Win+I or
    // pin the user's window after it has been positioned.
    internal static async void AnchorSettings(Desk desk,int x,int barY,nint origin,bool power){
        int ticket=++placementId;
        try{
            long start=Environment.TickCount64;
            nint settings=0;
            bool restoring=false,raised=false;
            string route=power?"battery":"home";
            int moves=0;
            var goal=Panels.DesktopPanel.BatteryBounds(desk.X,desk.Top,desk.Width,barY,desk.Scale,x,1052,692);
            while(ticket==placementId && Environment.TickCount64-start<4500){
                await Task.Delay(moves>0?145:55);
                if(ticket!=placementId || GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0)return;
                nint foreground=GetForegroundWindow();
                nint h=settings==0?foreground:settings;
                if(!IsSettingsFrame(h)){
                    if(settings!=0)return;
                    if(Environment.TickCount64-start<110)continue;
                    h=UniqueSettings();
                    if(h==0)continue;
                }
                settings=h;
                long elapsed=Environment.TickCount64-start;
                if(foreground!=h && !MayRaise(origin,foreground,h,elapsed)){
                    App.Log($"native settings {route} skipped focus changed");return;
                }
                if(IsZoomed(h)||IsIconic(h)){
                    if(!restoring){restoring=true;ShowWindowAsync(h,SW_RESTORE);}
                    continue;
                }
                if(moves==0)launchedSettings=h;
                // A reused frame can stay behind the caller even when the URI
                // succeeded. Ask for focus once, never make the window topmost.
                if(foreground!=h && !raised){
                    raised=true;
                    SetForegroundWindow(h);
                }
                if(!GetWindowRect(h,out var outer)||DwmGetWindowAttribute(h,9,out RECT frame,16)!=0 ||
                   frame.Right<=frame.Left || frame.Bottom<=frame.Top)continue;
                int width=frame.Right-frame.Left,height=frame.Bottom-frame.Top;
                if(moves>0 && Math.Abs(frame.Left-goal.X)<=2 && Math.Abs(frame.Bottom-goal.Y-goal.Height)<=2 &&
                   Math.Abs(width-goal.Width)<=2 && Math.Abs(height-goal.Height)<=2){
                    DwmGetWindowAttribute(h,20,out int night,4);
                    DwmGetWindowAttribute(h,SystemBackdrop,out int material,4);
                    var center=WindowFromPoint(new POINT{X=frame.Left+width/2,Y=frame.Top+height/2});
                    bool exposed=center==h || GetAncestor(center,2)==h;
                    if(!exposed && foreground==origin && moves==1 && elapsed<1100){
                        // The shell may finish navigation after our first move.
                        // Request ordinary activation once, never TOPMOST.
                        SetWindowPos(h,0,0,0,0,0,0x4000|1|2);
                        moves++;continue;
                    }
                    App.Log($"native settings {route} active={GetForegroundWindow()==h} exposed={exposed} restore={restoring} raised={raised} gap={barY-frame.Bottom}px offset={frame.Left+width/2-x}px size={width}x{height} dark={night} backdrop={material}");
                    return;
                }
                if(moves>=3){App.Log($"native settings constrained gap={barY-frame.Bottom}px size={width}x{height}");return;}
                if(!Desk.List().Contains(desk) || !IsSettingsFrame(h))return;
                // Position the visible frame, not the invisible resize border.
                int dx=Math.Clamp(frame.Left-outer.Left,0,32),dy=Math.Clamp(frame.Top-outer.Top,0,32);
                int dw=dx+Math.Clamp(outer.Right-frame.Right,0,32),dh=dy+Math.Clamp(outer.Bottom-frame.Bottom,0,32);
                uint flags=SWP_NOACTIVATE|0x4000;
                if(moves!=0 || GetForegroundWindow()!=origin || !raised)flags|=SWP_NOZORDER;
                if(!SetWindowPos(h,0,goal.X-dx,goal.Y-dy,goal.Width+dw,goal.Height+dh,flags)){
                    App.Log($"native settings {route} move rejected");return;
                }
                moves++;
            }
            if(ticket==placementId)App.Log("native settings anchor timed out");
        }catch(Exception ex){App.Log("native settings position "+ex.GetType().Name);}
    }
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
    int? previousDark;
    int appliedDark;
    uint darkPid;
    void MatchSettingsTheme(){
        if(category!="Settings" || !ShellWindow(target,out var pid) ||
           DwmGetWindowAttribute(target,20,out int current,4)!=0)return;
        int wanted=dark?1:0;
        if((current!=0)==dark || previousDark.HasValue)return;
        if(DwmSetWindowAttribute(target,20,ref wanted,4)==0){
            previousDark=current;appliedDark=wanted;darkPid=pid;
        }
    }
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
    void Acrylic(bool settled=false){
        if(!ShellWindow(target,out var pid) || (category!="Settings" && GetForegroundWindow()!=target) ||
            DwmGetWindowAttribute(target,SystemBackdrop,out int current,4)!=0 || current is <0 or >4 || current==Transient)return;
        // Yield if another theme changed the attribute during the lease.
        if(previousBackdrop.HasValue && !(settled && pid==backdropPid && current==previousBackdrop))return;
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
        if(previousDark is int old && ShellWindow(target,out uint currentPid) && currentPid==darkPid &&
            DwmGetWindowAttribute(target,20,out int mode,4)==0 && (mode!=0)==(appliedDark!=0))
            DwmSetWindowAttribute(target,20,ref old,4);
        previousDark=null;
        pending=null;shown=[];regions.Dispose();last=default;due=0;
    }
    static bool ThemeValue(string key,int expected)=>Equals(Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",key,1),expected);
    internal static string ThemeKey(string kind)=>kind is "Start" or "Notifications" or "Settings"
        ?"SystemUsesLightTheme":"AppsUseLightTheme";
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
            bool current=ThemeValue(ThemeKey(category),0);
            bool allow=ThemeValue("EnableTransparency",1) && (ShellThemes.Current.Blocked&ShellThemes.Bit(category))==0;
            if(current!=dark || !allow)Clear();
            dark=current;enabled=allow;nextTheme=now+1250;
            profile=ShellThemes.Current.Get(category,dark);
            if(profile.Flag is 2 or 4)profile=profile with{Tint=ShellRules.ThemeTint(profile.Tint,dark)};
        }
        if(!enabled || SystemParameters.HighContrast || !IsWindowVisible(h) || IsIconic(h) || (category!="Settings" && GetForegroundWindow()!=h) ||
           DwmGetWindowAttribute(h,14,out int cloak,4)!=0 || cloak!=0 ||
           DwmGetWindowAttribute(h,9,out RECT r,16)!=0){
            Clear();return;
        }
        // Native Settings owns every control and hit target. Never layer a
        // separate window over it or enumerate its XAML controls.
        if(profile.Flag is 1 or 8){
            // The native frame can reset its initial attribute while XAML
            // finishes loading. Recheck once, not on every desktop pulse.
            if(now>=due){
                bool settled=due!=0;
                MatchSettingsTheme();Acrylic(settled);
                due=profile.Flag==8 && !settled?now+850:long.MaxValue;
            }
            return;
        }
        double dpi=Math.Clamp(GetDpiForWindow(h)/96d,1,4);
        if(!r.Equals(last) || scale!=dpi){
            bool moved=last.Right>last.Left;
            Clear();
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
            due=now+(retryEmpty && parts.Length==0?80:1250);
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
        Clear();target=0;category="";previousMask=0;nextTheme=0;enabled=false;lastFocus=0;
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
