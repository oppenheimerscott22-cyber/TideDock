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
    internal readonly Dictionary<int,string> nav=[];
    public StyleBook(){
        using var stream=typeof(StyleBook).Assembly.GetManifestResourceStream("TideDock.Panels.Style")!;
        using var doc=JsonDocument.Parse(stream);
        foreach(var item in doc.RootElement.EnumerateObject()){
            sheets[item.Name]=new(item.Value);
            if(item.Name=="Settings")foreach(var rule in item.Value.GetProperty("Controls").EnumerateArray()){
                var path=rule.GetProperty("Selector").GetString()!;
                var m=Regex.Match(path,@"SettingsNavigationViewItem\[(\d+)\].*PointerStates.*#Icon$");
                if(m.Success)nav[int.Parse(m.Groups[1].Value)]=path;
            }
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
    internal readonly record struct Spec(float Blur,uint Tint,double Radius);
    internal Spec Frost(double radius)=>Glass("Start","Border#AcrylicBorder") with {Radius=radius};
    internal Spec Glass(string sheet,string id){
        var d=Get(sheet,id);
        return new(IslandFinish.Blur,0,Number(d["CornerRadius"]));
    }
}

// The only HWNDs changed by this renderer are the preview's own backplates.
internal sealed class Material(FrameworkElement target,StyleBook.Spec spec):IDisposable {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(nint h);
    [DllImport("user32.dll")]static extern bool ShowWindow(nint h,int mode);
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int ht,uint flags);
    [DllImport("TideGlass.dll")]static extern int GlassShell(nint h,int w,int height,float scale,float blur,out nint p);
    [DllImport("TideGlass.dll")]static extern int GlassFrame(nint p,int w,int h,float scale,float radius);
    [DllImport("TideGlass.dll")]static extern int GlassTint(nint p,uint argb);
    [DllImport("TideGlass.dll")]static extern void GlassClose(nint p);
    nint hwnd,glass;
    bool failed;
    public bool Live=>hwnd!=0&&!failed;
    public void Hide(){if(hwnd!=0)ShowWindow(hwnd,0);}
    public void Move(nint front,bool dark){
        if(failed||front==0||!target.IsVisible||target.ActualWidth<5||target.ActualHeight<5){Hide();return;}
        try{
            Point a=target.PointToScreen(new Point()),b=target.PointToScreen(new Point(target.ActualWidth,target.ActualHeight));
            int x=(int)Math.Round(a.X),y=(int)Math.Round(a.Y),w=(int)Math.Round(b.X)-x,h=(int)Math.Round(b.Y)-y;
            float scale=(float)VisualTreeHelper.GetDpi(target).DpiScaleX;
            if(hwnd==0){
                hwnd=CreateWindowExW(0x082000A0,"STATIC","TideDock · Preview",0x80000000,x,y,w,h,0,0,0,0);
                if(hwnd==0)throw new InvalidOperationException();
                Marshal.ThrowExceptionForHR(GlassShell(hwnd,w,h,scale,spec.Blur*scale,out glass));
                Marshal.ThrowExceptionForHR(GlassTint(glass,spec.Tint));
            }
            if(glass!=0)Marshal.ThrowExceptionForHR(GlassFrame(glass,w,h,scale,(float)spec.Radius*scale));
            if(!SetWindowPos(hwnd,front,x,y,w,h,0x250))throw new InvalidOperationException();
        }catch{
            Dispose();failed=true;
            if(target is System.Windows.Controls.Border panel)panel.Background=dark?new SolidColorBrush(Color.FromRgb(30,32,36)):Brushes.White;
        }
    }
    public void Dispose(){
        if(glass!=0){GlassClose(glass);glass=0;}
        if(hwnd!=0)DestroyWindow(hwnd);
        hwnd=0;
    }
}
