using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static TideDock.Space.OrbitPlan;

namespace TideDock.Space;

internal sealed partial class FolderOrbit {
    [DllImport("TideGlass.dll")]static extern int GlassOrbitSlide(nint glass,byte[] data,int bytes,
        int w,int h,float[] angles,int count,float radius,int duration,int power,uint top,uint bottom);
    [DllImport("TideGlass.dll")]static extern int GlassOrbitStop(nint glass,[MarshalAs(UnmanagedType.I1)]bool release);
    readonly DispatcherTimer gpuEnd=new(DispatcherPriority.Render);
    readonly Dictionary<(string Title,int W,int H,Color Ink),byte[]> glyphs=new();
    byte[] strips=[];
    readonly float[] turns=new float[30];
    bool gpuActive;
    bool edgeTurn;
    long gpuLast,tryAfter;
    Brush? savedCoat;
    internal int CompositorTurns{get;private set;}
    internal int CompositorError{get;private set;}
    static uint Argb(Color c)=>(uint)c.A<<24|(uint)c.R<<16|(uint)c.G<<8|c.B;
    byte[] Glyph(SpaceItem folder,int w,int h){
        var key=(folder.Title,w,h,ink.Color);
        if(glyphs.TryGetValue(key,out var saved))return saved;
        // Render the actual template once per distinct visible name. The live
        // labels may already have transforms/animation clocks, so use a detached copy.
        var temp=new Slice(new Canvas(),folder,dock==Side.Free?bank.Length:bank.Length*2,ink,host.Model.Look).Label;
        temp.Measure(new Size(temp.Width,temp.Height));temp.Arrange(new Rect(0,0,temp.Width,temp.Height));
        temp.UpdateLayout();
        var target=new RenderTargetBitmap(w,h,size*96,size*96,PixelFormats.Pbgra32);
        target.Render(temp);
        var pixels=new byte[4*w*h];
        target.CopyPixels(pixels,4*w,0);
        if(pixels.AsSpan().IndexOfAnyExcept((byte)0)<0)throw new InvalidOperationException("Empty orbit label");
        if(glyphs.Count>=18)glyphs.Clear();
        glyphs[key]=pixels;return pixels;
    }
    bool BeginGpu(Dictionary<SpaceItem,(double Center,double Width)> previous,int direction){
        if(disc.Surface==0||SystemParameters.HighContrast||Environment.TickCount64<tryAfter)return false;
        int w=(int)Math.Ceiling(shapes[0].Label.Width*size),h=(int)Math.Ceiling(shapes[0].Label.Height*size);
        if(w<1||w>1024||h<1||h>768||bank.Length>10)return false;
        uint top,bottom;
        if(face.Fill is SolidColorBrush solid)top=bottom=Argb(solid.Color);
        else if(face.Fill is LinearGradientBrush gradient&&gradient.GradientStops.Count==2){
            top=Argb(gradient.GradientStops[0].Color);bottom=Argb(gradient.GradientStops[1].Color);
        }else return false; // No approximation of more complex custom washes.
        int stride=w*h*4;
        if(stride*bank.Length>4*1024*1024)return false;
        try{
            if(strips.Length!=stride*bank.Length)strips=new byte[stride*bank.Length];
            for(int i=0;i<bank.Length;i++){
                var theta=Mid(i,bank.Length,dock);
                bool reused=previous.TryGetValue(bank[i],out var old);
                turns[i*3]=(float)theta;
                double arc=reused?Math.IEEERemainder(old.Center-theta,360):direction*Sweep(dock)/bank.Length*.65;
                // A right/bottom snap can otherwise send neighbouring titles in
                // opposite directions across half the ring. Keep a local arc.
                double limit=direction==0?Sweep(dock)/bank.Length*.4:180;
                turns[i*3+1]=(float)Math.Clamp(arc,-limit,limit);
                turns[i*3+2]=reused&&Math.Abs(arc)<=limit?0:1;
                Glyph(bank[i],w,h).CopyTo(strips,stride*i);
            }
            int hr=GlassOrbitSlide(disc.Surface,strips,strips.Length,w,h,turns,bank.Length,
                (float)((Hole(radius)+radius)*.5*size),host.Model.Look.Duration,(int)host.Model.Look.Power,top,bottom);
            if(hr<0)Marshal.ThrowExceptionForHR(hr);
        }catch(Exception ex)when(ex is ExternalException or InvalidOperationException or ArgumentException or EntryPointNotFoundException or DllNotFoundException or NotSupportedException or UnauthorizedAccessException){
            CompositorError=ex.HResult;tryAfter=Environment.TickCount64+30000;
            strips=[];glyphs.Clear();return false;
        }
        // Only the pigment and labels move into the existing glass window.
        // WPF keeps the exact hit shapes, bevels, handle and keyboard behaviour.
        savedCoat=face.Fill;face.Fill=hub.Background=idle;
        edgeTurn=direction==0;CompositorTurns++;gpuActive=true;return true;
    }
    void EndGpu(){
        gpuEnd.Stop();gpuActive=false;gpuLast=Environment.TickCount64;
        if(disc.Surface!=0)GlassOrbitStop(disc.Surface,false);
        face.Fill=hub.Background=savedCoat;savedCoat=null;
        foreach(var slice in shapes)slice.Label.Opacity=1;
        if(edgeTurn&&!dead&&!Moving)Tone();
    }
    void ReleaseAtlas(){
        if(gpuLast!=0&&disc.Surface!=0)GlassOrbitStop(disc.Surface,true);
        gpuLast=0;glyphs.Clear();strips=[];
    }
}
