using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using AI_Island.Native;
using AI_Island.Views;

namespace AI_Island.Services;

// Each popup owns its brushes. In-place changes also reach rows that obtained
// their brush through Res() rather than a XAML DynamicResource.
public static class InkTheme
{
    public const string KeyText = "InkText";
    public const string KeyDim = "InkDim";
    public const string KeyFaint = "InkFaint";
    public const string KeyAccent = "InkAccent";

    internal sealed class Palette(Window win)
    {
        // Bindings hold their sources weakly. Keep them alive for the window
        // lifetime, without putting a window reference on a global resource.
        readonly Dictionary<string,SolidColorBrush> sources=new();
        readonly Dictionary<string,(Color onDark,Color onLight)> accents=new();
        bool inverse;
        internal void Accent(string key,Color onDark,Color onLight){
            accents[key]=(onDark,onLight);
            Set(key,inverse?onDark:onLight);
        }
        void Set(string key,Color color){
            // WPF can freeze an unbound resource the first time a template
            // resolves it. Keep a live source for existing code-built rows.
            var property=SolidColorBrush.ColorProperty;
            if(sources.TryGetValue(key,out var source)){
                source.Color=color;
                return;
            }
            sources[key]=source=new SolidColorBrush(color);
            var bound=new SolidColorBrush(color);
            BindingOperations.SetBinding(bound,property,new Binding(nameof(SolidColorBrush.Color)){
                Source=source,Mode=BindingMode.OneWay
            });
            win.Resources[key]=bound;
        }
        internal void Apply(bool white){
            inverse=white;
            foreach(var (key,pair) in accents)Set(key,white?pair.onDark:pair.onLight);
            void Pair(string key,uint dark,uint light){
                uint v=white?dark:light;
                Set(key,Color.FromArgb((byte)(v>>24),(byte)(v>>16),(byte)(v>>8),(byte)v));
            }
            Set(KeyText,IslandGlass.Ink(white));
            Pair(KeyDim,  0xffeaf0f7,0xff18202c);
            Pair(KeyFaint,0xffdce4ef,0xff263143);
            Pair(KeyAccent,0xffacdfff,0xff003d79);
            Pair("InkPositive",0xff92efbb,0xff005932);
            Pair("InkWarn",0xffffbdab,0xff8c230b);
            Pair("PaneFill",0x19ffffff,0x10091224);
            Pair("FieldFill",0x43080c15,0x85ffffff);
            Pair("Separator",0x46ffffff,0x4036415a);
            Pair("DataPurple",0xffd6caff,0xff412184);
            Pair("DataOrange",0xffffd194,0xff6c310d);
            Pair("DataGreen",0xff89f4e3,0xff004438);
        }
    }

    /// <summary>
    /// 取该窗口当前算好的反色文字刷：先在窗口这一层找，再往上找到应用级，都没有就用 <paramref name="fallback"/>。
    /// 代码里动态拼出来的 TextBlock 用这个；XAML 里的控件直接写 {DynamicResource InkText} 就会自动跟着变。
    /// </summary>
    public static SolidColorBrush Res(FrameworkElement? host, string key, System.Windows.Media.Color fallback)
    {
        try
        {
            if (host != null && host.TryFindResource(key) is SolidColorBrush found)
            {
                return found;
            }
        }
        catch
        {
        }
        return Frozen(fallback);
    }

    /// <summary>给窗口挂上"采样前先把自己排除出捕获"，否则截到的是自己的卡片。</summary>
    public static void ExcludeSelfFromCapture(Window win)
    {
        try
        {
            nint hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd != 0)
            {
                Win32.ExcludeFromCapture(hwnd);
            }
        }
        catch
        {
        }
    }

    /// <summary>sRGB 相对亮度 0..1</summary>
    public static double RelLum(System.Windows.Media.Color c)
    {
        return 0.2126 * Lin(c.R / 255.0) + 0.7152 * Lin(c.G / 255.0) + 0.0722 * Lin(c.B / 255.0);
    }

    private static double Lin(double v)
    {
        return (v <= 0.03928) ? (v / 12.92) : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    /// <summary>WCAG 对比度 1..21</summary>
    public static double Contrast(double l1, double l2)
    {
        double hi = Math.Max(l1, l2);
        double lo = Math.Min(l1, l2);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static SolidColorBrush Frozen(System.Windows.Media.Color c)
    {
        SolidColorBrush b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

}
