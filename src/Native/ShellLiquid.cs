using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using TideDock.Views;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// A native XAML background can be fully opaque even without a DWM backdrop.
// The native mix is restricted to verified Explorer and Settings frames.
// No bitmap, foreground overlay, simulated controls or changes to input routing.
internal sealed class ShellLiquid:IDisposable {
    const int ExStyle=-20,Layered=0x80000;
    const uint Alpha=2;
    const string Tag="TideDock.ShellLiquid";
    [DllImport("user32.dll")]static extern int GetWindowRgnBox(nint h,out RECT box);
    [DllImport("user32.dll")]static extern nint GetWindow(nint h,int cmd);
    [DllImport("user32.dll")]static extern bool GetWindowDisplayAffinity(nint h,out uint value);
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]static extern nint SetWindowLongPtrW(nint h,int key,nint value);
    [DllImport("user32.dll")]static extern bool GetLayeredWindowAttributes(nint h,out uint key,out byte amount,out uint mode);
    [DllImport("user32.dll")]static extern bool SetLayeredWindowAttributes(nint h,uint key,byte amount,uint mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint GetPropW(nint h,string key);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool SetPropW(nint h,string key,nint value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint RemovePropW(nint h,string key);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint h,int k,out RECT rect,int size);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint h,int k,out int value,int size);
    readonly DispatcherTimer watch=new(DispatcherPriority.Render);
    readonly ShellBackdrop backdrop=new();
    GlassPane? plate;
    nint window,stamp,yielded;
    uint pid;
    byte alpha;
    bool quick,night;
    long nextZCheck;
    long settleUntil;
    bool retried;
    internal bool Attached=>window!=0 && watch.IsEnabled;
    double dpi;
    RECT last;
    bool tracking;
    long followUntil,lastFollow;
    internal ShellLiquid(){
        watch.Tick+=(_,_)=>{
            // HWNDs can move when WPF is occluded. Keep a low-rate fallback,
            // without running a second animation beside the compositor.
            if(!tracking || Environment.TickCount64-lastFollow>=45)Follow();
        };
    }
    void Track(bool enable){
        if(tracking==enable)return;
        tracking=enable;
        if(enable)CompositionTarget.Rendering+=FollowFrame;
        else CompositionTarget.Rendering-=FollowFrame;
    }
    void FollowFrame(object? sender,EventArgs args){
        if(tracking)Follow();
    }

    // ControlCenterWindow extends to the top of the screen. Its region, not
    // its HWND or the desktop, is the card including the native drop shadow.
    internal static RECT QuickSurface(RECT host,RECT region,double scale){
        int w=region.Right-region.Left,h=region.Bottom-region.Top;
        if(scale<1 || scale>4 || region.Top<0 || region.Left<0 || h>=host.Bottom-host.Top ||
           region.Right>host.Right-host.Left || region.Bottom>host.Bottom-host.Top ||
           w<250*scale || w>620*scale || h<120*scale || h>920*scale)return default;
        int side=(int)Math.Round(12*scale),top=(int)Math.Round(8*scale);
        return new RECT{Left=host.Left+region.Left+side,Right=host.Left+region.Right-side,
                        Top=host.Top+region.Top+top,Bottom=host.Top+region.Bottom-side};
    }
    bool Bounds(out RECT frame){
        frame=default;
        if(!IsWindowVisible(window) || IsIconic(window) || SystemParameters.HighContrast ||
           GetWindowThreadProcessId(window,out uint owner)==0 || owner!=pid ||
           DwmGetWindowAttribute(window,14,out int cloak,4)!=0 || cloak!=0)return false;
        if(quick){
            if(GetForegroundWindow()!=window || !GetWindowRect(window,out var host) ||
               GetWindowRgnBox(window,out var region)!=2)return false;
            frame=QuickSurface(host,region,dpi);
        }else if(DwmGetWindowAttribute(window,9,out frame,16)!=0)return false;
        int w=frame.Right-frame.Left,h=frame.Bottom-frame.Top;
        return w>100 && h>70 && frame.Left>-16000 && frame.Top>-16000 && w*(long)h<=10000000;
    }
    bool Place(RECT frame){
        if(plate==null || !plate.Place(window,frame.Left,frame.Top,frame.Right-frame.Left,frame.Bottom-frame.Top,dpi,dpi*8))return false;
        last=frame;return true;
    }
    bool Ours()=>window!=0 && GetWindowThreadProcessId(window,out uint owner)!=0 &&
        owner==pid && GetPropW(window,Tag)==stamp;
    bool SameMix()=>GetLayeredWindowAttributes(window,out _,out byte a,out uint mode) && mode==Alpha && a==alpha;

    // Native XAML paints its own cards, even with DWMSBT_NONE. Use the
    // capsule's single neutral wash in both themes, not another milky fill.
    internal static (byte Ink,uint Tint) Mix(bool quick,bool dark)=>
        ((byte)((quick?182:186)+(dark?4:0)),Panels.CapsuleGlass.TintArgb);
    internal bool Attach(nint h,bool isQuick,bool dark){
        if(h==yielded)return false;
        if(window==h && window!=0 && night==dark)return true;
        Dispose();
        if(h==0 || GetWindowThreadProcessId(h,out pid)==0 || GetPropW(h,Tag)!=0 ||
           (GetWindowDisplayAffinity(h,out uint protect) && protect!=0))return false;
        var style=GetWindowLongPtrW(h,ExStyle);
        if((style&Layered)!=0)return false;
        window=h;quick=isQuick;night=dark;dpi=Math.Clamp(GetDpiForWindow(h)/96d,1,4);
        var mix=Mix(isQuick,dark);
        alpha=mix.Ink;
        stamp=((nint)Environment.ProcessId<<8)|alpha;
        bool started=false;
        try{
            if(!Bounds(out var box))return false;
            plate=new GlassPane(topmost:false,tint:mix.Tint,liquid:true);
            // Build the replacement while the native brush is still intact.
            // The visible switch only happens when the entire plate is ready.
            if(!plate.Prepare(box.Left,box.Top,box.Right-box.Left,box.Bottom-box.Top,dpi,dpi*8) ||
               !Bounds(out box) || !backdrop.Acquire(h))return false;
            if(!Place(box) || GetWindowLongPtrW(h,ExStyle)!=style || !SetPropW(h,Tag,stamp))return false;
            // A previous extended style of 0 is valid during first show.
            if(SetWindowLongPtrW(h,ExStyle,style|Layered)==0 && Marshal.GetLastPInvokeError()!=0)return false;
            if(!SetLayeredWindowAttributes(h,0,alpha,Alpha)){
                if(Ours() && GetWindowLongPtrW(h,ExStyle)==(style|Layered))SetWindowLongPtrW(h,ExStyle,style);
                return false;
            }
            if(!SameMix() || !backdrop.Intact)return false;
            settleUntil=Environment.TickCount64+1900;
            nextZCheck=0;retried=false;
            watch.Interval=TimeSpan.FromMilliseconds(quick?32:65);
            followUntil=Environment.TickCount64+350;
            watch.Start();Track(true);
            started=true;
            return true;
        }finally{if(!started)Dispose();}
    }
    void Follow(){
        if(!Ours() || !SameMix() || !Bounds(out var frame) || plate==null ||
           GetDpiForWindow(window)!=Math.Round(dpi*96)){Dispose();return;}
        bool moved=frame.Left!=last.Left || frame.Top!=last.Top ||
                   frame.Right!=last.Right || frame.Bottom!=last.Bottom;
        long now=lastFollow=Environment.TickCount64;
        if(now>=nextZCheck && !backdrop.Intact){
            if(retried || now>settleUntil || !backdrop.RecoverLaunch()){
                var previous=window;Dispose();yielded=previous;return;
            }
            retried=true;
        }
        if(moved || now>=nextZCheck && GetWindow(window,2)!=plate.Handle){
            if(!Place(frame)){Dispose();return;}
        }
        if(now>=nextZCheck)nextZCheck=now+220;
        if(moved || GetAsyncKeyState(1)<0)followUntil=now+200;
        Track(now<followUntil);
    }
    public void Dispose(){
        Track(false);
        watch.Stop();
        yielded=0;
        if(Ours()){
            if(SameMix()){
                var style=GetWindowLongPtrW(window,ExStyle);
                if((style&Layered)!=0){
                    SetLayeredWindowAttributes(window,0,255,Alpha);
                    SetWindowLongPtrW(window,ExStyle,style&~Layered);
                }
            }
            RemovePropW(window,Tag);
        }
        window=0;plate?.Dispose();plate=null;
        backdrop.Dispose();
    }
}
