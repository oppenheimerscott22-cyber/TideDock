using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Text.Json;
using System.Text.RegularExpressions;
using TideDock.Native;
using TideDock.Views;

namespace TideDock.Panels;

internal sealed class StyleBook {
    readonly Dictionary<string,ShellRules> sheets=[];
    public StyleBook(){
        using var stream=typeof(StyleBook).Assembly.GetManifestResourceStream("TideDock.Panels.Style")!;
        using var doc=JsonDocument.Parse(stream);
        foreach(var item in doc.RootElement.EnumerateObject()){
            if(item.Name!="Settings")sheets[item.Name]=new(item.Value);
        }
    }
    internal Dictionary<string,string> Get(string sheet,string path,string state="Normal",bool dark=true,IReadOnlyDictionary<string,string>? vars=null)=>
        sheets[sheet].Resolve(path,state,dark,vars);
    internal static string Attr(string value,string key,string fallback=""){
        var m=Regex.Match(value,Regex.Escape(key)+"=\"([^\"]+)\"");
        return m.Success?m.Groups[1].Value:fallback;
    }
    internal static uint Hex(string val)=>Convert.ToUInt32(val.TrimStart('#'),16);
    internal static double Number(string val)=>double.Parse(val,System.Globalization.CultureInfo.InvariantCulture);
    internal static string Data(string markup)=>Attr(markup,"Data");
    internal readonly record struct Spec(float Blur,uint Tint,double Radius,bool Acrylic=false);
    internal Spec ExplorerGlass()=>new(25,0x3A232323u,8,true);
    internal Spec Frost(double radius)=>new(25,0x3A232323u,radius);
    internal Spec Glass(string sheet,string id){
        var d=Get(sheet,id);
        // Use the embedded theme's neutral brush, not the dock's reflective finish.
        string brush=d.GetValueOrDefault("Background","");
        double blur=Number(Attr(brush,"BlurAmount","25"));
        uint tint=Hex(Attr(brush,"TintColor","#25323232"));
        return new((float)Math.Clamp(blur,1,60),tint,Number(d["CornerRadius"]));
    }
}

// The bar and panel backplates use the same GlassCreate shader, neutral
// wash and edge stops. Keep the panel geometry independent of the bar.
public static class CapsuleGlass {
    // A DynamicResource resolved inside a WPF template can be frozen by
    // StyleHelper. Never give it the mutable brush used by the text itself.
    public static SolidColorBrush RailInk(SolidColorBrush ink){
        if(ink.IsFrozen)return ink;
        var rail=new SolidColorBrush(ink.Color);
        System.Windows.Data.BindingOperations.SetBinding(rail,SolidColorBrush.ColorProperty,
            new System.Windows.Data.Binding(nameof(SolidColorBrush.Color)){
                Source=ink,Mode=System.Windows.Data.BindingMode.OneWay
            });
        return rail;
    }
    public const uint TintArgb=0x14090909u;
    public const int BackdropAttribute=38,NoBackdrop=1;
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint window,int key,ref int value,int size);
    // Use only on TideDock-owned windows. HostBackdropBrush (attribute 17)
    // remains enabled; DWM must not provide a second background of its own.
    public static void ClearSystemBackdrop(nint handle){
        int value=NoBackdrop;
        DwmSetWindowAttribute(handle,BackdropAttribute,ref value,sizeof(int));
    }
    public static readonly SolidColorBrush Wash;
    public static readonly LinearGradientBrush Rim;
    static CapsuleGlass(){
        uint c=TintArgb;
        Wash=new(Color.FromArgb((byte)(c>>24),(byte)(c>>16),(byte)(c>>8),(byte)c));
        Wash.Freeze();
        Rim=new(){StartPoint=new(0,0),EndPoint=new(0,1)};
        foreach(var (v,t,a) in new[]{(224,0d,105),(112,.1,112),(80,.25,112),(41,.5,112),(80,.75,112),(112,.9,112),(208,1d,101)})
            Rim.GradientStops.Add(new(Color.FromArgb((byte)a,(byte)v,(byte)v,(byte)v),t));
        Rim.Freeze();
    }
}

// The only HWNDs changed by this renderer are the preview's own backplates.
internal sealed class Material(System.Windows.Controls.Border target,StyleBook.Spec spec):IDisposable {
    [DllImport("TideGlass.dll")]static extern int GlassCreate(nint h,int w,int height,float scale,out nint p);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(nint h);
    [DllImport("user32.dll")]static extern bool ShowWindow(nint h,int mode);
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int ht,uint flags);
    [DllImport("TideGlass.dll")]static extern int GlassShell(nint h,int w,int height,float scale,float blur,out nint p);
    [DllImport("TideGlass.dll")]static extern int GlassFrame(nint p,int w,int h,float scale,float radius);
    [DllImport("TideGlass.dll")]static extern int GlassTint(nint p,uint argb);
    [DllImport("TideGlass.dll")]static extern void GlassClose(nint p);
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint window,int key,ref int value,int size);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint window,int key,out int value,int size);
    [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(nint window,ref Margins area);
    [StructLayout(LayoutKind.Sequential)]struct Margins{public int Left,Right,Top,Bottom;}
    bool acrylic;
    // Translucent Explorer11 requests DWMSBT_TRANSIENTWINDOW. This is our own
    // unpainted backplate, never Explorer's HWND. Fall back to the saved accent
    // only if the compositor declines the requested material.
    bool TryAcrylic(bool dark){
        int type=3,mode=dark?1:0,rounded=2;
        var area=new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1};
        if(DwmSetWindowAttribute(hwnd,20,ref mode,4)<0 ||
           DwmExtendFrameIntoClientArea(hwnd,ref area)<0 ||
           DwmSetWindowAttribute(hwnd,38,ref type,4)<0 ||
           DwmGetWindowAttribute(hwnd,38,out int actual,4)<0 || actual!=type)return false;
        DwmSetWindowAttribute(hwnd,33,ref rounded,4);
        return true;
    }
    nint hwnd,glass;
    float previousScale;
    bool liquid,initialized;
    readonly Brush normalEdge=target.BorderBrush;
    readonly Brush liquidFill=target.Background;
    uint appliedTint;
    void Tint(bool dark){
        uint color=liquid?CapsuleGlass.TintArgb:ShellRules.ThemeTint(spec.Tint,dark);
        if(glass==0 || color==appliedTint)return;
        Marshal.ThrowExceptionForHR(GlassTint(glass,color));
        appliedTint=color;
    }
    internal void UpdateTheme(bool dark){
        if(failed){Fallback(dark);return;}
        if(!acrylic){
            try{Tint(dark);}catch{Dispose();Fallback(dark);}
            return;
        }
        int mode=dark?1:0;
        DwmSetWindowAttribute(hwnd,20,ref mode,4);
    }
    public void Finish(bool value){
        if(initialized&&liquid==value)return;
        initialized=true;
        Dispose();failed=false;liquid=value;
        target.BorderBrush=value?CapsuleGlass.Rim:spec.Radius==15?Brushes.Transparent:normalEdge;
        target.Background=value?liquidFill:Brushes.Transparent;
    }
    bool failed;
    public bool Live=>hwnd!=0&&!failed;
    public void Hide(){if(hwnd!=0)ShowWindow(hwnd,0);}
    public void Move(nint front,bool dark){
        if(failed||front==0||!target.IsVisible||target.ActualWidth<5||target.ActualHeight<5){Hide();return;}
        try{
            Point a=target.PointToScreen(new Point()),b=target.PointToScreen(new Point(target.ActualWidth,target.ActualHeight));
            int x=(int)Math.Round(a.X),y=(int)Math.Round(a.Y),w=(int)Math.Round(b.X)-x,h=(int)Math.Round(b.Y)-y;
            float scale=(float)VisualTreeHelper.GetDpi(target).DpiScaleX;
            if(hwnd!=0 && previousScale!=scale && liquid)Dispose();
            if(hwnd==0){
                hwnd=CreateWindowExW(0x082000A0,"STATIC","TideDock · Preview",0x80000000,x,y,w,h,0,0,0,0);
                if(hwnd==0)throw new InvalidOperationException();
                previousScale=scale;
                if(!liquid && spec.Acrylic){
                    acrylic=TryAcrylic(dark);
                    if(!acrylic){
                        DestroyWindow(hwnd);
                        hwnd=CreateWindowExW(0x082000A0,"STATIC","TideDock · Preview",0x80000000,x,y,w,h,0,0,0,0);
                        if(hwnd==0)throw new InvalidOperationException();
                    }
                }
                if(!acrylic){
                    CapsuleGlass.ClearSystemBackdrop(hwnd);
                    Marshal.ThrowExceptionForHR(liquid?GlassCreate(hwnd,w,h,scale,out glass):
                        GlassShell(hwnd,w,h,scale,Math.Clamp(spec.Blur,1f,60f),out glass));
                    Tint(dark);
                }
            }
            if(glass!=0)Marshal.ThrowExceptionForHR(GlassFrame(glass,w,h,scale,(float)spec.Radius*scale));
            if(!SetWindowPos(hwnd,front,x,y,w,h,0x250))throw new InvalidOperationException();
        }catch{
            Dispose();Fallback(dark);
        }
    }
    void Fallback(bool dark){
        failed=true;
        target.Background=dark?new SolidColorBrush(Color.FromRgb(30,32,36)):Brushes.White;
    }
    public void Dispose(){
        acrylic=false;appliedTint=0;
        if(glass!=0){GlassClose(glass);glass=0;}
        if(hwnd!=0)DestroyWindow(hwnd);
        hwnd=0;
    }
}
