using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using TideDock.Services;
using TideDock.Views;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// The global mode and the allow-list share a reversible background, never window alpha.
internal sealed class AppFrost:IDisposable {
    const int Backdrop=38,Acrylic=3;
    [DllImport("user32.dll")]static extern nint GetWindow(nint h,int cmd);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint h,int key,out int value,int size);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint h,int key,out RECT value,int size);
    static readonly HashSet<string> Excluded=new(StringComparer.OrdinalIgnoreCase){
        "explorer","SystemSettings","ApplicationFrameHost","ShellHost","ShellExperienceHost","StartMenuExperienceHost",
        "TideDock","TideDock.Settings","AI-Island","LockApp"
    };
    static bool DocumentHost(string name,string path)=>
        name.ToLowerInvariant() is "wps" or "wpspdf" or "wpscloudsvr" or "wpscenter" or "ksolaunch" or
            "et" or "wpp" or "winword" or "excel" or "powerpnt" or "onenote" or "outlook" or "visio" or "mspub" ||
        path.Contains(@"\Kingsoft\WPS Office\",StringComparison.OrdinalIgnoreCase) ||
        path.Contains(@"\office6\",StringComparison.OrdinalIgnoreCase) ||
        path.Contains(@"\Microsoft Office\",StringComparison.OrdinalIgnoreCase);
    internal static bool ProtectedDialog(uint id){
        try{
            using var app=Process.GetProcessById((int)id);
            return app.MainModule?.FileName is not string path || DocumentHost(app.ProcessName,path);
        }catch{return true;}
    }
    GlassPane? passive;
    RECT last;
    nint current;
    uint pid;
    readonly record struct Lease(uint Pid,uint Thread,string Class,int Before,bool Accent=false);
    readonly Dictionary<nint,Lease> native=new();
    readonly HashSet<nint> yielded=new();
    internal int Count=>native.Count;
    internal int ClassicCount=>native.Values.Count(x=>x.Accent);
    bool liquid=true;
    internal bool LiquidGlass {
        set{if(value==liquid)return;Dispose();liquid=value;}
    }
    long check;
    HashSet<string> paths=new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> deny=new(StringComparer.OrdinalIgnoreCase);
    bool global;
    public bool Active=>global || paths.Count!=0;
    internal static string? Identify(nint h){
        try{
            if(h==0 || !IsWindowVisible(h) || GetWindowThreadProcessId(h,out uint id)==0 || id==Environment.ProcessId ||
               GetWindow(h,4)!=0 || !Candidate(GetWindowLongPtrW(h,-16),GetWindowLongPtrW(h,-20)) ||
               DockLayout.Class(h) is "#32770" or "#32768" or "ConsoleWindowClass" or "Windows.UI.Core.CoreWindow" or "CabinetWClass")return null;
            using var app=Process.GetProcessById((int)id);
            if(Excluded.Contains(app.ProcessName))return null;
            var path=app.MainModule?.FileName;
            return !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)?path:null;
        }catch{return null;}
    }
    public void Configure(IEnumerable<string> selected)=>SetPolicy(false,selected,[]);
    public void SetPolicy(bool all,IEnumerable<string> selected,IEnumerable<string> exceptions){
        var next=new HashSet<string>(selected,StringComparer.OrdinalIgnoreCase);
        var excluded=new HashSet<string>(exceptions,StringComparer.OrdinalIgnoreCase);
        if(global==all && paths.SetEquals(next) && deny.SetEquals(excluded))return;
        Dispose();global=all;paths=next;deny=excluded;
    }
    internal bool Eligible(string path)=>(liquid||!Path.GetFileName(path).Equals("Notepad.exe",StringComparison.OrdinalIgnoreCase))
        && !deny.Contains(Path.GetFileName(path)) && !deny.Contains(path)
        && (global || paths.Contains(path));
    internal bool Applies(string path)=>Eligible(path) && !DocumentHost(Path.GetFileNameWithoutExtension(path),path);
    // Classification depends on window capabilities, not the executable name.
    // A process can have a normal main window, a custom editor and modal dialogs.
    internal static bool Custom(string cls)=>
        cls.StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal) ||
        cls.StartsWith("HwndWrapper[",StringComparison.Ordinal) ||
        (cls.StartsWith("Qt",StringComparison.Ordinal) && cls.Contains("QWindow",StringComparison.Ordinal)) ||
        cls is "OrpheusBrowserHost" or "FLUTTER_RUNNER_WIN32_WINDOW" or "CefBrowserWindow" or
               "MozillaWindowClass" or "WinUIDesktopWin32WindowClass" or "SDL_app";
    internal enum Route { None, Existing, Native, Surface, Title }
    internal static Route Choose(string cls,long style,long ex,int old,bool document){
        if(!Candidate(style,ex) || cls is "ConsoleWindowClass" or "#32770" or "#32768")return Route.None;
        if(old==Acrylic)return Route.Existing;
        if(document)return Route.Title;
        bool frame=(style&0xc00000)==0xc00000;
        bool custom=Custom(cls) || !frame || (ex&0x00280000)!=0;
        if((ex&0x80000)!=0)return Route.Surface; // Preserve the app's layered alpha.
        if(old is 0 or 2 or 4)return Route.Native;
        return custom?Route.Surface:Route.Title;
    }
    static bool Candidate(long style,long ex)=>
        (ex&(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|0x20|8))==0 && (style&0x40000000)==0 &&
        ((style&0xc40000)!=0 || (ex&WS_EX_APPWINDOW)!=0 || (style&0x80000000)==0);
    internal Route Mode {get;private set;}
    uint dpi,shade;
    long styleKey;
    static long StyleKey(nint h)=>(GetWindowLongPtrW(h,-16)&0xC0C40000L) |
        (GetWindowLongPtrW(h,-20)&0x082800A8L);
    static bool Bounds(nint h,out RECT b){
        b=default;
        return !IsIconic(h) && IsWindowVisible(h) &&
            DwmGetWindowAttribute(h,14,out int cloaked,4)==0 && cloaked==0 &&
            DwmGetWindowAttribute(h,9,out b,16)==0 && b.Right-b.Left>=160 && b.Bottom-b.Top>=100;
    }
    static bool Full(nint h,RECT b){
        var r=System.Windows.Forms.Screen.FromHandle(h).Bounds;
        return b.Left<=r.Left && b.Top<=r.Top && b.Right>=r.Right && b.Bottom>=r.Bottom && !Desk.MaximizedDesktop(h);
    }
    uint Tint(nint h){
        bool dark=DwmGetWindowAttribute(h,20,out int value,4)==0 && value!=0;
        return liquid?(dark?0x14090909u:0x38FFFFFFu):(dark?0x3A232323u:0x55FFFFFFu);
    }
    void Place(nint h,RECT b){
        uint next=GetDpiForWindow(h);
        if(passive==null || next!=dpi){
            passive?.Dispose();
            dpi=next;
            passive=new GlassPane(25,topmost:false,tint:shade,shell:true,liquid:liquid);
        }else if(last.Equals(b))return;
        double s=Math.Clamp(dpi/96d,1,4);
        int inset=(int)Math.Ceiling(4*s),height=b.Bottom-b.Top;
        if(!passive.Place(h,b.Left+inset,b.Top+inset,b.Right-b.Left-inset*2,
            Mode==Route.Surface?height-inset*2:Math.Min((int)(44*s),height/4),s,6*s)){
            passive.Dispose();passive=null;Mode=Route.None;
        }
        last=b;
    }
    static bool Allowed()=>!SystemParameters.HighContrast && Equals(Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),1);
    static bool Same(nint h,Lease item)=>GetWindowThreadProcessId(h,out uint id)==item.Thread &&
        id==item.Pid && DockLayout.Class(h)==item.Class;
    static int BackdropOf(nint h)=>DwmGetWindowAttribute(h,Backdrop,out int v,4)==0?v:-1;
    static bool DarkFrame(nint h)=>DwmGetWindowAttribute(h,20,out int dark,4)==0 && dark!=0;
    static bool Intact(nint h,Lease item)=>item.Accent?ClassicAcrylic.Owned(h):BackdropOf(h)==Acrylic;
    bool Acquire(nint h,uint owner,string cls,int before){
        if(before is not (0 or 2 or 4) || yielded.Contains(h))return false;
        uint tid=GetWindowThreadProcessId(h,out uint actual);
        if(tid==0 || actual!=owner || DockLayout.Class(h)!=cls || BackdropOf(h)!=before)return false;
        if(!liquid && before==0 && !Custom(cls) && cls is not ("CASCADIA_HOSTING_WINDOW_CLASS" or "ApplicationFrameWindow")
           && (GetWindowLongPtrW(h,-16)&0xc00000)==0xc00000 && DarkFrame(h) && ClassicAcrylic.TryApply(h)){
            native[h]=new(owner,tid,cls,before,true);
            return true;
        }
        int next=Acrylic;
        if(DwmSetWindowAttribute(h,Backdrop,ref next,4)!=0)return false;
        native[h]=new(owner,tid,cls,before);
        return true;
    }
    void Release(nint h){
        if(!native.Remove(h,out var item) || !Same(h,item))return;
        if(item.Accent){ClassicAcrylic.Restore(h);return;}
        if(BackdropOf(h)!=Acrylic)return;
        int before=item.Before;
        DwmSetWindowAttribute(h,Backdrop,ref before,4);
    }
    // Borrow the dock's existing window catalog. Never keep an extra pane
    // behind an inactive window, or reassert a material the client has removed.
    internal void Reconcile(IEnumerable<nint> windows){
        if(!global)return;
        if(!Allowed()){Dispose();return;}
        var live=windows.ToHashSet();
        yielded.IntersectWith(live);
        foreach(var h in native.Keys.ToArray()){
            if(!Same(h,native[h])){native.Remove(h);continue;}
            if(!Intact(h,native[h])){native.Remove(h);yielded.Add(h);continue;}
            if(native[h].Accent && (!DarkFrame(h)||BackdropOf(h)!=0)){Release(h);continue;}
            if(!live.Contains(h) || !Bounds(h,out var b) || Full(h,b) ||
               !Candidate(GetWindowLongPtrW(h,-16),GetWindowLongPtrW(h,-20)) ||
               (GetWindowLongPtrW(h,-20)&0x80000)!=0 || GetWindow(h,4)!=0)Release(h);
        }
        foreach(var h in live){
            if(h==current || native.ContainsKey(h) || yielded.Contains(h) ||
               !Bounds(h,out var b) || Full(h,b) || GetWindowThreadProcessId(h,out var owner)==0 ||
               Identify(h) is not string path || !Applies(path))continue;
            var cls=DockLayout.Class(h);
            int old=BackdropOf(h);
            if(Choose(cls,GetWindowLongPtrW(h,-16),GetWindowLongPtrW(h,-20),old,false)==Route.Native)
                Acquire(h,owner,cls,old);
        }
    }
    public void Tick(nint h,long now){
        if(!Active)return;
        if(h==0){ResetFocus();return;}
        if(current!=h)ResetFocus();
        if(current==h && Mode==Route.None && now<check &&
           GetWindowThreadProcessId(h,out var same)!=0 && same==pid)return;
        if(GetForegroundWindow()!=h || !Bounds(h,out RECT b)){
            ResetFocus();Release(h);return;
        }
        if(current==h && (pid!=0 && (GetWindowThreadProcessId(h,out uint id)==0 || pid!=id) ||
            styleKey!=StyleKey(h))){ResetFocus();Release(h);}
        if(!last.Equals(b) && Full(h,b)){ResetFocus();Release(h);return;}
        if(current==h && now<check){
            if(passive!=null)Place(h,b);else last=b;
            return;
        }
        if(!Allowed()){
            Dispose();return;
        }
        current=h;check=now+1650;styleKey=StyleKey(h);
        int old=DwmGetWindowAttribute(h,Backdrop,out int v,4)==0?v:-1;
        if(native.TryGetValue(h,out var lease) && lease.Accent){
            if(!Same(h,lease)){native.Remove(h);ResetFocus();return;}
            if(!Intact(h,lease)){native.Remove(h);yielded.Add(h);Mode=Route.None;return;}
            if(!DarkFrame(h)||old!=0){Release(h);ResetFocus();return;}
            pid=lease.Pid;Mode=Route.Native;last=b;return;
        }
        if(Mode is Route.Native or Route.Existing){
            // Let an application take its own material back without fighting it.
            if(old!=Acrylic){native.Remove(h);yielded.Add(h);Mode=Route.None;check=long.MaxValue;}
            last=b;return;
        }
        if(passive!=null){
            if(old==Acrylic){ResetFocus();return;}
            uint color=Tint(h);
            if(color!=shade){passive.Dispose();passive=null;shade=color;}
            Place(h,b);return;
        }
        if(yielded.Contains(h) || GetWindowThreadProcessId(h,out pid)==0 ||
            Identify(h) is not string path || !Eligible(path)){check=now+2000;return;}
        if(GetForegroundWindow()!=h){ResetFocus();return;}
        var cls=DockLayout.Class(h);
        Mode=Choose(cls,GetWindowLongPtrW(h,-16),GetWindowLongPtrW(h,-20),old,!Applies(path));
        last=b;
        if(Mode==Route.None){check=long.MaxValue;return;}
        if(Mode==Route.Existing)return;
        if(Mode==Route.Native){
            if(Acquire(h,pid,cls,old))return;
            Mode=Choose(cls,GetWindowLongPtrW(h,-16),GetWindowLongPtrW(h,-20),-1,false);
            if(Mode is not (Route.Title or Route.Surface))return;
        }
        shade=Tint(h);
        Place(h,b);
    }
    void ResetFocus(){
        if(!global){Release(current);yielded.Clear();}
        passive?.Dispose();passive=null;last=default;
        current=0;check=0;Mode=Route.None;pid=0;styleKey=0;
    }
    public void Dispose(){
        ResetFocus();
        foreach(var h in native.Keys.ToArray())Release(h);
        yielded.Clear();
    }
}
