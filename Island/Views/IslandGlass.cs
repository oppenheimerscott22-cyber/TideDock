using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using AI_Island.Services;

namespace AI_Island.Views;

// The capsule, its attached notifications and movable pages share one finish.
// A detached page chooses its own polarity, never another window's text colour.
internal static class IslandGlass {
    public static LinearGradientBrush Sheen {get;}=Gradient(
        (0,Color.FromArgb(0x5c,255,255,255)),(.5,Color.FromArgb(0x16,255,255,255)),
        (1,Color.FromArgb(0x1f,155,180,216)));
    public static LinearGradientBrush Rim {get;}=Gradient(
        (0,Color.FromArgb(0x66,255,255,255)),(.55,Color.FromArgb(0,255,255,255)));
    static LinearGradientBrush Gradient(params (double offset,Color color)[] stops){
        var brush=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(0,1)};
        foreach(var (offset,color) in stops)brush.GradientStops.Add(new(color,offset));
        brush.Freeze();
        return brush;
    }
    internal static Color Ink(bool white)=>white?Colors.White:Color.FromRgb(10,13,21);
    internal static Color Veil(bool white)=>white?Color.FromArgb(88,5,9,17):Color.FromArgb(92,255,255,255);
    internal static bool WhiteText(int rgb,bool? previous){
        static byte Lit(int n)=>(byte)((n&255)*.9+255*.1);
        double lum=InkTheme.RelLum(Color.FromRgb(Lit(rgb>>16),Lit(rgb>>8),Lit(rgb)));
        // Hold the previous choice through small changes near middle grey.
        return lum<(previous switch{true=>.26,false=>.16,_=>.21});
    }

    static Binding Live(object source,string path)=>new(path){Source=source,Mode=BindingMode.OneWay};

    internal static void Link(IslandWindow host,Window window,Image backdrop,Grid sheen,
                              Rectangle veil,Border rim){
        backdrop.SetBinding(Image.SourceProperty,Live(host.BlurImage,nameof(Image.Source)));
        backdrop.SetBinding(UIElement.EffectProperty,Live(host.BlurImage,nameof(UIElement.Effect)));
        backdrop.SetBinding(UIElement.OpacityProperty,Live(host.BlurImage,nameof(UIElement.Opacity)));
        sheen.SetBinding(Panel.BackgroundProperty,Live(host.GlassSheen,nameof(Panel.Background)));
        sheen.SetBinding(UIElement.OpacityProperty,Live(host.GlassSheen,nameof(UIElement.Opacity)));
        veil.SetBinding(Shape.FillProperty,Live(host.ReadVeil,nameof(Shape.Fill)));
        rim.SetBinding(Border.BorderBrushProperty,Live(host.GlassRim,nameof(Border.BorderBrush)));
        rim.SetBinding(Border.BorderThicknessProperty,Live(host.GlassRim,nameof(Border.BorderThickness)));
        window.SetBinding(Control.ForegroundProperty,Live(host.TxtTime,nameof(TextBlock.Foreground)));
        window.SetBinding(Control.FontFamilyProperty,Live(host.TxtTime,nameof(TextBlock.FontFamily)));
    }
}
