using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using AI_Island.Native;
using AI_Island.Services;
using Drawing=System.Drawing;

namespace AI_Island.Views;

// One local, low-resolution glass layer per open page. The separate foreground
// retains native DPI, input, scrolling, and the original card's entrance motion.
internal sealed class PopupGlass
{
    readonly Window window;
    readonly InkTheme.Palette palette;
    readonly ImageBrush frame=new(){Stretch=Stretch.Fill};
    readonly SolidColorBrush veil=new();
    readonly GlassCadence timer;
    Drawing.Bitmap? thumbnail;
    bool closed,reading,excluded;
    bool? lightText;
    int placement;
    readonly byte[] sample=new byte[Columns*Rows*4],pixels=new byte[Columns*Rows*4];
    byte[]? previous;
    WriteableBitmap? bitmap;
    nint handle;

    internal static void Attach(Window window,Border shell){
        var surface=new PopupGlass(window,shell);
        window.Resources[typeof(PopupGlass)]=surface;
    }
    internal void Accent(string key,Color onDark,Color onLight)=>palette.Accent(key,onDark,onLight);

    internal static void Detached(MsgPopupWindow popup){
        if(!popup.Resources.Contains(typeof(PopupGlass)))
            popup.Resources[typeof(PopupGlass)]=new PopupGlass(popup);
    }

    PopupGlass(Window owner,Border shell):this(owner){
        var field=shell.Child;
        shell.Child=null;
        var body=new Border{Padding=shell.Padding,BorderThickness=shell.BorderThickness,Child=field};
        shell.BorderThickness=shell.Padding=default;
        shell.Background=Brushes.Transparent;
        shell.BorderBrush=null;
        shell.Effect=null;
        // Keep every drawing effect off the text, including the header/buttons.
        var material=new Grid{IsHitTestVisible=false};
        material.Children.Add(new Border{Background=frame,Opacity=.92,Effect=new BlurEffect{Radius=16}});
        material.Children.Add(new Border{Background=IslandGlass.Sheen,Opacity=.55});
        material.Children.Add(new Border{Background=veil});
        var rim=new Border{CornerRadius=shell.CornerRadius,IsHitTestVisible=false,
            BorderBrush=IslandGlass.Rim,BorderThickness=new Thickness(1,1,1,0)};
        shell.Child=new Grid{Children={material,rim,body}};
        shell.SizeChanged+=(_,e)=>{
            double r=shell.CornerRadius.TopLeft;
            shell.Clip=new RectangleGeometry(new Rect(e.NewSize),r,r);
        };
        var island=Application.Current?.Windows.OfType<IslandWindow>().FirstOrDefault();
        frame.ImageSource=island?.BlurImage.Source;
        bool initial=island?.TxtTime.Foreground is not SolidColorBrush ink || ink.Color.R>128;
        if(frame.ImageSource==null)Seed(initial);
        Tone(initial);
        lightText=null; // The first *local* sample has no hysteresis history.
        owner.SetResourceReference(Control.ForegroundProperty,InkTheme.KeyText);
        owner.Resources["TipMaterial"]=new VisualBrush(material){AutoLayoutContent=false,Stretch=Stretch.Fill};
    }

    PopupGlass(Window owner){
        window=owner;
        palette=new(owner);
        handle=new WindowInteropHelper(owner).Handle;
        owner.SourceInitialized+=(_,_)=>{
            handle=new WindowInteropHelper(owner).Handle;
            // Preserve the existing recording policy. Do not disable captures
            // for usage, pricing or picker windows that were shareable before.
            if(owner is CourseWindow or PerfPanelWindow or ScheduleWindow or PopupPageWindow or ResetCalendarWindow)
                excluded=Win32.SetWindowDisplayAffinity(handle,17u);
        };
        // A location-only change can use the previous frame for one tick.
        // Rejecting every in-flight read would freeze glass during long drags.
        owner.SizeChanged+=Moved;
        owner.DpiChanged+=Moved;
        owner.IsVisibleChanged+=(_,_)=>++placement;
        owner.StateChanged+=(_,_)=>++placement;
        owner.Closed+=(_,_)=>{
            closed=true;previous=null;bitmap=null;frame.ImageSource=null;
            if(!reading)thumbnail?.Dispose();
        };
        timer=new GlassCadence(owner,Refresh);
        timer.Start();
    }

    void Seed(bool white){
        byte b=white?(byte)0:(byte)255;
        frame.ImageSource=BitmapSource.Create(1,1,96,96,PixelFormats.Bgr32,null,new byte[]{b,b,b,255},4);
    }
    void Moved(object? sender,EventArgs e){++placement;timer.Wake();}
    void Tone(bool white){
        if(lightText==white)return;
        lightText=white;
        veil.Color=IslandGlass.Veil(white);
        if(window is MsgPopupWindow popup){
            popup.ReadVeil.Fill=veil;
            popup.Foreground=new SolidColorBrush(IslandGlass.Ink(white));
        }else palette.Apply(white);
    }
    async void Refresh(){
        if(closed || reading || !window.IsVisible || window.WindowState==WindowState.Minimized ||
           handle==0 || !Win32.GetWindowRect(handle,out var rect))return;
        if(window is MsgPopupWindow popup && popup.Card.IsLoaded){
            // The HWND includes empty room for the swing. Sample the card
            // itself, not the capsule or the lyric window above it.
            var bounds=popup.Card.TransformToAncestor(window).TransformBounds(new Rect(popup.Card.RenderSize));
            var lo=window.PointToScreen(bounds.TopLeft);
            var hi=window.PointToScreen(bounds.BottomRight);
            rect.Left=(int)Math.Floor(lo.X);rect.Top=(int)Math.Floor(lo.Y);
            rect.Right=(int)Math.Ceiling(hi.X);rect.Bottom=(int)Math.Ceiling(hi.Y);
        }
        int w=rect.Right-rect.Left,h=rect.Bottom-rect.Top;
        if(w<8 || h<8)return;
        int ticket=placement;
        reading=true;
        try{
            var data=await Task.Run(()=>Read(rect.Left,rect.Top,w,h,excluded,sample));
            if(closed || ticket!=placement || !window.IsVisible)return;
            if(data==null){timer.BackOff();return;}
            Paint(data);
        }catch(Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException){
            // Keep the last frame on a display transition or unavailable DC.
            timer.BackOff();
        }finally{reading=false;if(closed)thumbnail?.Dispose();}
    }

    // Equal-size thumbnails avoid full-window bitmaps, including on a UHD monitor.
    const int Columns=96,Rows=72;
    void Paint(byte[] data){
        if(previous!=null && previous.AsSpan().SequenceEqual(data))return;
        timer.Wake();
        int red=0,green=0,blue=0;
        for(int i=0;i<data.Length;i+=4){blue+=data[i];green+=data[i+1];red+=data[i+2];}
        const int count=Rows*Columns;
        int rgb=(red/count<<16)|(green/count<<8)|blue/count;
        bool white=IslandGlass.WhiteText(rgb,lightText);
        // A large page can straddle a light and a dark window. Compress the
        // opposite extreme only, rather than adding an opaque second sheet.
        data.CopyTo(pixels,0);
        for(int i=0;i<pixels.Length;i+=4){
            int y=(19*pixels[i]+183*pixels[i+1]+54*pixels[i+2])>>8;
            if(white && y>106){
                for(int c=i;c<i+3;c++)pixels[c]=(byte)(pixels[c]*106/y);
            }else if(!white && y<146){
                for(int c=i;c<i+3;c++)pixels[c]=(byte)(255-(255-pixels[c])*109/(255-y));
            }
        }
        if(bitmap==null){
            bitmap=new WriteableBitmap(Columns,Rows,96,96,PixelFormats.Bgr32,null);
            frame.ImageSource=bitmap;
            if(window is MsgPopupWindow popup)popup.Backdrop.Source=bitmap;
        }
        bitmap.WritePixels(new Int32Rect(0,0,Columns,Rows),pixels,Columns*4,0);
        Tone(white);
        previous??=new byte[data.Length];
        data.CopyTo(previous,0);
    }

    [DllImport("user32.dll")]static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32.dll")]static extern int SetStretchBltMode(nint dc,int mode);
    [DllImport("gdi32.dll")]static extern bool StretchBlt(nint dst,int x,int y,int w,int h,
        nint src,int sx,int sy,int sw,int sh,uint op);

    byte[]? Read(int x,int y,int width,int height,bool excluded,byte[] data){
        nint screen=GetDC(0);
        if(screen==0)return null;
        try{
            var image=thumbnail??=new Drawing.Bitmap(Columns,Rows,Drawing.Imaging.PixelFormat.Format32bppRgb);
            using(var g=Drawing.Graphics.FromImage(image)){
                nint dc=g.GetHdc();
                try{
                    SetStretchBltMode(dc,4);
                    if(excluded){
                        if(!StretchBlt(dc,0,0,Columns,Rows,screen,x,y,width,height,0x00cc0020))return null;
                    }else{
                        // As on the capsule, use exposed strips rather than
                        // recursively sampling our own type and controls.
                        int top=Win32.GetSystemMetrics(77),bottom=top+Win32.GetSystemMetrics(79);
                        int above=y>=top+10?y-10:y+height+2;
                        int below=y+height+10<=bottom?y+height+2:above;
                        if(above+8>bottom || !StretchBlt(dc,0,0,Columns,1,screen,x,above,width,8,0x00cc0020) ||
                            !StretchBlt(dc,0,Rows-1,Columns,1,screen,x,below,width,8,0x00cc0020))return null;
                    }
                }finally{g.ReleaseHdc(dc);}
            }
            var bits=image.LockBits(new Drawing.Rectangle(0,0,Columns,Rows),
                Drawing.Imaging.ImageLockMode.ReadOnly,Drawing.Imaging.PixelFormat.Format32bppRgb);
            try{Marshal.Copy(bits.Scan0,data,0,data.Length);}finally{image.UnlockBits(bits);}
            if(!excluded){
                const int stride=Columns*4;
                for(int j=1;j<Rows-1;j++)for(int i=0;i<stride;i++)
                    data[j*stride+i]=(byte)((data[i]*(Rows-1-j)+data[(Rows-1)*stride+i]*j)/(Rows-1));
            }
            return data;
        }finally{ReleaseDC(0,screen);}
    }
}
