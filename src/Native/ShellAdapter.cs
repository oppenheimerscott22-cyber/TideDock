using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using TideDock.Services;
using TideDock.Views;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// Verified desktop frames have their own material lifetime. A temporary
// flyout changing the foreground must not reset another window's backdrop.
internal sealed partial class ShellAdapter : IDisposable {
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
    static long settingsLaunchUntil;
    internal static event Action<nint>? SettingsReady;
    internal static void SettingsOpening()=>settingsLaunchUntil=Environment.TickCount64+3600;
    nint lastFocus;
    long nextCheck,nextDiscovery,retryFrameUntil;
    // Settings has a separate lifetime. Do not drop its glass when a flyout
    // takes focus, or when the shell reuses an already visible frame.
    internal void TickSettings(nint focus,long now,bool active){
        var opened=launchedSettings;
        launchedSettings=0;
        if(!active){if(target!=0)Dispose();lastFocus=0;return;}
        // APPFRAME can own the foreground before its CoreWindow exists or
        // before DWM uncloaks it. A miss here is not a permanent negative.
        bool launching=now<settingsLaunchUntil;
        if(focus!=lastFocus && focus!=0 &&
           DockLayout.Class(focus) is "ApplicationFrameWindow" or "Windows.UI.Core.CoreWindow" or "WinUIDesktopWin32WindowClass")
            retryFrameUntil=now+3200;
        bool probing=launching || now<retryFrameUntil;
        if(opened==0 && focus==lastFocus && now<nextCheck && !probing)return;
        nint h=IsSettingsFrame(focus)?focus:opened!=0?opened:target;
        if(!IsSettingsFrame(h) || IsIconic(h))h=0;
        if(h==0 && launching && now>=nextDiscovery){
            nextDiscovery=now+180;
            h=UniqueSettings();
            if(h!=0 && IsIconic(h))h=0;
        }
        if(h!=0||target!=0)Tick(h,now,8);
        lastFocus=focus;nextCheck=now+(h==0?900:240);
        if(h!=0 && (!LiquidGlass || shellLiquid.Attached)){
            settingsLaunchUntil=retryFrameUntil=0;
        }
    }
    // Only the last verified File Explorer frame, not the file picker,
    // desktop, an Office window, or an unrelated foreground process.
    internal void TickExplorer(nint focus,long now,bool active){
        if(!active){if(target!=0)Dispose();return;}
        if(focus==lastFocus && now<nextCheck)return;
        nint h=target;
        if(focus!=0 && focus!=h && ExplorerWindow(focus,out _))h=focus;
        if(h!=0 && (!IsWindowVisible(h) || IsIconic(h) || !ExplorerWindow(h,out _)))h=0;
        if(h!=0 || target!=0)Tick(h,now,1);
        lastFocus=focus;nextCheck=now+280;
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
    internal static async void AnchorSettings(Desk desk,int x,int barY,nint origin,bool motion,nint fromCard=0){
        SettingsOpening();
        int ticket=++placementId;
        try{
            long start=Environment.TickCount64;
            nint settings=fromCard;
            bool restoring=false,raised=false;
            string route=fromCard==0?"home":"quick";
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
                // Detect the frame independently of permission to move it.
                // A focus change may cancel placement, not the material.
                if(moves==0 && !IsIconic(h) && !IsZoomed(h)){
                    launchedSettings=h;
                    SettingsReady?.Invoke(h);
                }
                long elapsed=Environment.TickCount64-start;
                if(foreground!=h && !MayRaise(origin,foreground,h,elapsed)){
                    App.Log($"native settings {route} skipped focus changed");return;
                }
                if(IsZoomed(h)||IsIconic(h)){
                    if(!restoring){restoring=true;ShowWindowAsync(h,SW_RESTORE);}
                    continue;
                }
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
                int rise=!restoring && moves==0 && (foreground==h || raised) && Panels.PanelEntrance.Enabled(motion)
                    ? Panels.PanelEntrance.Offset(desk.Scale,0):0;
                if(!SetWindowPos(h,0,goal.X-dx,goal.Y-dy+rise,goal.Width+dw,goal.Height+dh,flags)){
                    App.Log($"native settings {route} move rejected");return;
                }
                moves++;
                if(rise>0)await SlideSettings(h,goal.X-dx,goal.Y-dy,desk.Scale,ticket,origin);
            }
            if(ticket==placementId)App.Log("native settings anchor timed out");
        }catch(Exception ex){App.Log("native settings position "+ex.GetType().Name);}
    }
    string category="";
    RECT last;
    long due,nextTheme,requestedAt;
    double scale;
    bool dark,enabled,settingsInkDark;
    int previousMask;
    readonly ShellRegions regions=new();
    readonly ShellLiquid shellLiquid=new();
    bool liquidGlass;
    internal bool LiquidGlass {
        get=>liquidGlass;
        set{if(value==liquidGlass)return;Clear();liquidGlass=value;nextTheme=nextCheck=0;}
    }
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
        shellLiquid.Dispose();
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
            if(category=="Settings")settingsInkDark=ThemeValue("AppsUseLightTheme",0);
            profile=ShellThemes.Current.Get(category,dark);
            if(profile.Flag is 2 or 4)profile=profile with{Tint=ShellRules.ThemeTint(profile.Tint,dark)};
        }
        if(!enabled || SystemParameters.HighContrast || !IsWindowVisible(h) || IsIconic(h) || (category is not ("Settings" or "Explorer") && GetForegroundWindow()!=h) ||
           DwmGetWindowAttribute(h,14,out int cloak,4)!=0 || cloak!=0 ||
           DwmGetWindowAttribute(h,9,out RECT r,16)!=0){
            Clear();return;
        }
        // Dock clicks have their own controls. Leave Win+A and any system
        // device flyouts intact: no print, opacity, cutout or backdrop lease.
        if(profile.Flag==4 && DockLayout.Class(h)=="ControlCenterWindow")return;
        if(profile.Flag is 1 or 8){
            // The native frame can reset its initial attribute while XAML
            // finishes loading. Recheck once, not on every desktop pulse.
            if(now>=due){
                bool settled=due!=0;
                MatchSettingsTheme();
                if(!LiquidGlass)Acrylic(settled);
                due=profile.Flag==8 && !settled?now+850:long.MaxValue;
            }
            if(LiquidGlass && (profile.Flag==8?IsSettingsFrame(h):ExplorerWindow(h,out _))){
                if(IsZoomed(h))shellLiquid.Dispose();
                else shellLiquid.Attach(h,false,profile.Flag==8?settingsInkDark:dark);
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
        if(LiquidGlass && shown.Length!=0 && !regions.Intact){
            // Leave a newer native backdrop alone until this host changes.
            regions.Dispose();shown=[];pending=null;due=long.MaxValue;return;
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
