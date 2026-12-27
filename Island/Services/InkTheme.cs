using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AI_Island.Native;

namespace AI_Island.Services;

/// <summary>
/// 文字随背景反色（通用版）。
///
/// 岛(IslandWindow)自带一套等价实现——它按 100ms 的频率抓屏做磨砂，顺手把底色也算出来。
/// 但 性能监控面板 / 弹窗页 是普通的半透明白卡片，没有抓屏层，
/// 所以这里独立实现一份：抓「窗口背后那块屏幕」的平均色 → 叠上卡片玻璃罩的提亮 →
/// 算出与底色对比度足够的字色，写进<see cref="Window"/>自己的资源字典
/// （InkText / InkDim / InkFaint / InkHalo），XAML 里用 {DynamicResource} 取用。
///
/// 用「写到窗口级资源」而不是直接改控件，是为了让 DynamicResource 自动刷新所有文字，
/// 且每个窗口各算各的底色（面板在右边、弹窗在中间，背后颜色可能不一样），互不干扰。
/// </summary>
public static class InkTheme
{
    /// <summary>资源键：主文字 / 次要文字 / 最弱文字 / 反向描边色。</summary>
    public const string KeyText = "InkText";
    public const string KeyDim = "InkDim";
    public const string KeyFaint = "InkFaint";
    public const string KeyHalo = "InkHalo";

    /// <summary>卡片 #6EFFFFFF 这层白雾对底色的提亮比例（0x6E/255 ≈ 0.43）。
    /// 取色时先把这层白算进去，否则在浅色壁纸上会误判成"亮底"而选深字，深色桌面下又反过来。</summary>
    public const double CardVeil = 0.72;

    #region 对外入口

    /// <summary>
    /// 采样窗口背后的底色并刷新该窗口的文字配色。
    /// 返回 false 表示没取到（窗口还没句柄 / 截屏失败），此时保留原配色，不闪。
    /// ★ 底色变化很小（抖动）时直接跳过，免得每 2 秒重刷一次资源造成文字轻微闪烁。
    /// </summary>
    public static bool Apply(Window win, double veil = CardVeil)
    {
        try
        {
            System.Windows.Media.Color? raw = SampleBehind(win);
            if (!raw.HasValue)
            {
                return false;
            }
            System.Windows.Media.Color c = raw.Value;
            int key = (c.R << 16) | (c.G << 8) | c.B;
            if (_lastBg.TryGetValue(win, out int[]? boxed) && boxed != null && boxed.Length > 0)
            {
                int prev = boxed[0];
                int dr = Math.Abs(((prev >> 16) & 0xFF) - c.R);
                int dg = Math.Abs(((prev >> 8) & 0xFF) - c.G);
                int db = Math.Abs((prev & 0xFF) - c.B);
                if (dr + dg + db < 16)
                {
                    return true;
                }
            }
            _lastBg.Remove(win);
            _lastBg.Add(win, new int[1] { key });
            ApplyFrom(win, c, veil);
            return true;
        }
        catch (Exception ex)
        {
            try { App.Log("INK2 ERR: " + ex.Message); } catch { }
            return false;
        }
    }

    // 每个窗口上一次用过的底色（弱引用，窗口关了自动清）
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, int[]> _lastBg =
        new System.Runtime.CompilerServices.ConditionalWeakTable<Window, int[]>();

    /// <summary>已知底色时直接刷新（便于测试 / 复用）。</summary>
    public static void ApplyFrom(Window win, System.Windows.Media.Color rawBg, double veil = CardVeil)
    {
        System.Windows.Media.Color bg = Veil(rawBg, Math.Max(veil,CardVeil));
        System.Windows.Media.Color text = PickInk(bg, 10);
        System.Windows.Media.Color dim = PickInk(bg, 7.5);
        System.Windows.Media.Color faint = PickInk(bg, 5.5);
        System.Windows.Media.Color halo = System.Windows.Media.Color.FromRgb(
            (byte)(255 - text.R), (byte)(255 - text.G), (byte)(255 - text.B));

        win.Resources[KeyText] = Frozen(text);
        win.Resources[KeyDim] = Frozen(dim);
        win.Resources[KeyFaint] = Frozen(faint);
        win.Resources[KeyHalo] = Frozen(halo);

        try
        {
            App.Log($"INK2: {win.GetType().Name} bg={bg.R},{bg.G},{bg.B} → text={text.R},{text.G},{text.B} dim={dim.R},{dim.G},{dim.B} faint={faint.R},{faint.G},{faint.B}");
        }
        catch
        {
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

    #endregion

    #region 取色

    /// <summary>抓窗口所在屏幕矩形（物理像素）的平均色。缩到 16x10 再平均，够准又便宜。</summary>
    private static System.Windows.Media.Color? SampleBehind(Window win)
    {
        try
        {
            nint hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == 0)
            {
                return null;
            }
            if (!Win32.GetWindowRect(hwnd, out var r))
            {
                return null;
            }
            int w = r.Right - r.Left;
            int h = r.Bottom - r.Top;
            if (w < 4 || h < 4)
            {
                return null;
            }
            using var shot = new System.Drawing.Bitmap(w, h);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(shot))
            {
                g.CopyFromScreen(r.Left, r.Top, 0, 0, new System.Drawing.Size(w, h));
            }
            using var small = new System.Drawing.Bitmap(shot, 16, 10);
            long sr = 0L, sg = 0L, sb = 0L;
            int n = 0;
            for (int y = 0; y < small.Height; y++)
            {
                for (int x = 0; x < small.Width; x++)
                {
                    System.Drawing.Color px = small.GetPixel(x, y);
                    sr += px.R;
                    sg += px.G;
                    sb += px.B;
                    n++;
                }
            }
            if (n == 0)
            {
                return null;
            }
            return System.Windows.Media.Color.FromRgb((byte)(sr / n), (byte)(sg / n), (byte)(sb / n));
        }
        catch
        {
            return null;
        }
    }

    private static System.Windows.Media.Color Veil(System.Windows.Media.Color bg, double veil)
    {
        double k = Math.Max(0.0, Math.Min(1.0, veil));
        return System.Windows.Media.Color.FromRgb(
            (byte)(bg.R * (1.0 - k) + 255.0 * k),
            (byte)(bg.G * (1.0 - k) + 255.0 * k),
            (byte)(bg.B * (1.0 - k) + 255.0 * k));
    }

    /// <summary>
    /// 先取反色，再按 WCAG 对比度校验：不够清楚就往离底色最远的那端(纯黑/纯白)混，
    /// 直到对比度 ≥ target。这样"灰底反色还是灰"的情况也能救回来。
    /// </summary>
    public static System.Windows.Media.Color PickInk(System.Windows.Media.Color bg, double target)
    {
        double lb = RelLum(bg);
        System.Windows.Media.Color inv = System.Windows.Media.Color.FromRgb(
            (byte)(255 - bg.R), (byte)(255 - bg.G), (byte)(255 - bg.B));
        // 黑/白里对比度更高的那个（不是永远选黑）
        System.Windows.Media.Color far = Contrast(lb, 0.0) >= Contrast(lb, 1.0)
            ? Colors.Black : Colors.White;
        for (double t = 0.0; t <= 1.0001; t += 0.1)
        {
            System.Windows.Media.Color c = Mix(inv, far, t);
            if (Contrast(RelLum(c), lb) >= target)
            {
                return c;
            }
        }
        return far;
    }

    private static System.Windows.Media.Color Mix(System.Windows.Media.Color a, System.Windows.Media.Color b, double t)
    {
        return System.Windows.Media.Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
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

    #endregion
}
