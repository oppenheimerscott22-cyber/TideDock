using System.Runtime.InteropServices;
using TideDock.Services;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// Repaint after the shell has finished sizing a file view. Never assign opacity,
// change a process-wide theme or extend a DWM frame into document contents.
internal sealed class FileSurface:IDisposable {
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint h,int id,out RECT bounds,int size);
    HwndSource? shade;
    // Tint the light *behind* a dark file window. No overlays on the text,
    // input handling, cross-process changes to styles or changes to Office.
    void Shade(nint h){
        if(SystemParameters.HighContrast || !Equals(Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1),0))return;
        if(DwmGetWindowAttribute(h,9,out var r,16)!=0)return;
        int w=r.Right-r.Left-4,height=r.Bottom-r.Top-4;
        if(w<160 || height<100 || h!=GetForegroundWindow())return;
        shade??=new HwndSource(new HwndSourceParameters("TideDock · File contrast",w,height){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x080000A0,
            PositionX=r.Left+2,PositionY=r.Top+2,UsesPerPixelOpacity=true});
        shade.CompositionTarget.BackgroundColor=Colors.Transparent;
        var visual=new DrawingVisual();
        using(var g=visual.RenderOpen()){
            g.PushTransform(new MatrixTransform(shade.CompositionTarget.TransformFromDevice));
            double rad=GetDpiForWindow(h)/12d;
            g.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(156,13,16,21)),null,new Rect(0,0,w,height),rad,rad);
            g.Pop();
        }
        shade.RootVisual=visual;
        if(h==GetForegroundWindow() && SetWindowPos(shade.Handle,h,r.Left+2,r.Top+2,w,height,SWP_NOACTIVATE|0x40|0x200))
            App.Log("file contrast: "+DockLayout.Class(h));
    }
    public void Dispose(){shade?.Dispose();shade=null;active=0;eligible=false;due=0;}
    delegate bool Child(nint h,nint data);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(nint h,Child visit,nint data);
    [DllImport("user32.dll")]static extern bool RedrawWindow(nint h,nint area,nint region,uint flags);
    [DllImport("user32.dll")]static extern bool IsIconic(nint h);
    nint active;
    RECT previous;
    long due;
    uint owner;
    bool eligible,retry;
    static bool FileWindow(nint h){
        string cls=DockLayout.Class(h);
        if(cls!="CabinetWClass" && cls!="#32770")return false;
        bool view=false,field=false;
        EnumChildWindows(h,(child,_)=>{
            var kind=DockLayout.Class(child);
            view|=kind=="SHELLDLL_DefView";
            field|=kind=="ComboBoxEx32" || kind=="Edit" || kind=="DirectUIHWND";
            return !view || !field;
        },0);
        return view && (cls=="CabinetWClass" || field);
    }
    public void Tick(nint h,long now){
        if(h!=active){
            Dispose();
            active=h;eligible=false;retry=true;due=0;previous=default;
            if(h==0 || GetWindowThreadProcessId(h,out owner)==0)return;
            string c=DockLayout.Class(h);
            if(c is not ("CabinetWClass" or "#32770") || (c=="#32770" && AppFrost.ProtectedDialog(owner)))return;
            due=now;
        }
        if(h==0 || (!eligible && due==0))return;
        if(!GetWindowRect(h,out var rect) || !IsWindowVisible(h) || IsIconic(h)){Dispose();return;}
        if(!previous.Equals(rect)){
            if(shade!=null)ShowWindow(shade.Handle,SW_HIDE);
            bool initial=previous.Equals(default(RECT));
            previous=rect;
            if(!initial){due=now+60;return;}
        }
        if(due==0 || now<due)return;
        due=0;
        eligible=GetWindowThreadProcessId(h,out var pid)!=0 && pid==owner && h==GetForegroundWindow() && FileWindow(h);
        if(!eligible && retry){retry=false;due=now+160;}
        if(eligible){
            try{Shade(h);}catch(Exception){Dispose();}
            RedrawWindow(h,0,0,0x0001|0x0004|0x0080|0x0400);
        }
    }
}
