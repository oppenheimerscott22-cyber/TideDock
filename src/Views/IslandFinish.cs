using System;
using System.Windows;
using System.Windows.Media;

namespace TideDock.Views;

// IslandWindow's 16 DIP frost, 55% three-stop reflection and one-DIP rim.
// The shell tiles retain their own contrast. Large panels get an extra veil
// behind the ink instead of sampling the desktop or changing text opacity.
internal static class IslandFinish {
    internal const float Blur=16f;
    internal const double Corner=22;
    internal static readonly Brush Rim=Edge();
    static readonly Brush TrayNight=Gleam(true,false),TrayDay=Gleam(false,false);
    static readonly Brush PageNight=Gleam(true,true),PageDay=Gleam(false,true);
    internal static Brush Fill(bool dark,bool reading)=>reading?(dark?PageNight:PageDay):(dark?TrayNight:TrayDay);
    static LinearGradientBrush Vertical()=>new(){StartPoint=new(0,0),EndPoint=new(0,1)};
    static Brush Edge(){
        var b=Vertical();
        b.GradientStops.Add(new(Color.FromArgb(102,255,255,255),0));
        b.GradientStops.Add(new(Color.FromArgb(0,255,255,255),.55));
        b.Freeze();return b;
    }
    static Brush Gleam(bool dark,bool reading){
        var b=Vertical();
        var veil=dark?Color.FromArgb(88,5,9,17):Color.FromArgb(92,255,255,255);
        void Add(double offset,byte a,byte red,byte green,byte blue){
            double cover=veil.A/255d;
            if(reading)cover=1-(1-cover)*(dark?.485:.49);
            double under=a/255d*.55*(1-cover),opacity=cover+under;
            byte Blend(byte x,byte y)=>(byte)Math.Round((x*cover+y*under)/opacity);
            b.GradientStops.Add(new(Color.FromArgb((byte)Math.Round(255*opacity),
                Blend(veil.R,red),Blend(veil.G,green),Blend(veil.B,blue)),offset));
        }
        Add(0,92,255,255,255);Add(.5,22,255,255,255);Add(1,31,155,180,216);
        b.Freeze();return b;
    }
}
