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
    int? prior;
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
    internal bool Eligible(string path)=>!deny.Contains(Path.GetFileName(path)) && !deny.Contains(path)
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
        return b.Left<=r.Left && b.Top<=r.Top && b.Right>=r.Right && b.Bottom>=r.Bottom;
    }
    static uint Tint(nint h){
        bool dark=DwmGetWindowAttribute(h,20,out int value,4)==0 && value!=0;
        return dark?0xA01A1B20u:0xA0F4F5F8u;
    }
    void Place(nint h,RECT b){
        uint next=GetDpiForWindow(h);
        if(passive==null || next!=dpi){
            passive?.Dispose();
            dpi=next;
            passive=new GlassPane(IslandFinish.Blur*Math.Clamp(dpi/96f,1,4),topmost:false,tint:shade,shell:true);
        }else if(last.Equals(b))return;
        double s=Math.Clamp(dpi/96d,1,4);
        int inset=(int)Math.Ceiling(4*s),height=b.Bottom-b.Top;
        if(!passive.Place(h,b.Left+inset,b.Top+inset,b.Right-b.Left-inset*2,
            Mode==Route.Surface?height-inset*2:Math.Min((int)(44*s),height/4),s,6*s)){
            passive.Dispose();passive=null;Mode=Route.None;
        }
        last=b;
    }
    public void Tick(nint h,long now){
        if(!Active)return;
        if(current!=h)Dispose();
        if(h==0)return;
        if(current==h && Mode==Route.None && now<check)return;
        if(GetForegroundWindow()!=h || !Bounds(h,out RECT b)){
            Dispose();return;
        }
        if(current==h && (pid!=0 && (GetWindowThreadProcessId(h,out uint id)==0 || pid!=id) ||
            styleKey!=StyleKey(h)))Dispose();
        if(!last.Equals(b) && Full(h,b)){Dispose();return;}
        if(current==h && now<check){
            if(passive!=null)Place(h,b);else last=b;
            return;
        }
        if(SystemParameters.HighContrast || !Equals(Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),1)){
            Dispose();return;
        }
        current=h;check=now+1650;styleKey=StyleKey(h);
        int old=DwmGetWindowAttribute(h,Backdrop,out int v,4)==0?v:-1;
        if(Mode is Route.Native or Route.Existing){
            // Let an application take its own material back without fighting it.
            if(old!=Acrylic){prior=null;Mode=Route.None;check=long.MaxValue;}
            last=b;return;
        }
        if(passive!=null){
            if(old==Acrylic){Dispose();return;}
            uint color=Tint(h);
            if(color!=shade){passive.Dispose();passive=null;shade=color;}
            Place(h,b);return;
        }
        if(Identify(h) is not string path || !Eligible(path)){check=long.MaxValue;return;}
        if(GetWindowThreadProcessId(h,out pid)==0 || GetForegroundWindow()!=h){Dispose();return;}
        var cls=DockLayout.Class(h);
        Mode=Choose(cls,GetWindowLongPtrW(h,-16),GetWindowLongPtrW(h,-20),old,!Applies(path));
        last=b;
        if(Mode==Route.None){check=long.MaxValue;return;}
        if(Mode==Route.Existing)return;
        if(Mode==Route.Native){
            int val=Acrylic;
            if(DwmSetWindowAttribute(h,Backdrop,ref val,4)==0){
                prior=old;return;
            }
            Mode=Choose(cls,GetWindowLongPtrW(h,-16),GetWindowLongPtrW(h,-20),-1,false);
            if(Mode is not (Route.Title or Route.Surface))return;
        }
        shade=Tint(h);
        Place(h,b);
    }
    public void Dispose(){
        if(prior is int old && GetWindowThreadProcessId(current,out uint id)!=0 && pid==id &&
           DwmGetWindowAttribute(current,Backdrop,out int val,4)==0 && val==Acrylic)
            DwmSetWindowAttribute(current,Backdrop,ref old,4);
        passive?.Dispose();passive=null;last=default;
        current=0;prior=null;check=0;Mode=Route.None;pid=0;styleKey=0;
    }
}
