using System.Windows;
using System.Windows.Media;

namespace TideDock.Views;

// One timeline for all monitors. Time is in ms and geometry is in device-independent
// pixels. The dock keeps its actual hit coordinates and work area throughout.
internal static class DockArrival {
    internal const double Duration=760;
    internal static bool Allowed(bool motion,bool systemMotion,bool highContrast)=>
        motion && systemMotion && !highContrast;
    static double Unit(double t)=>Math.Clamp(t,0,1);
    static double Ease(double t){
        t=Unit(t);
        return t*t*(3-2*t);
    }
    internal static Rect Shell(double ms,double width,double height){
        if(ms>=480)return new Rect(0,0,width,height);
        double reach=Ease((ms-25)/455);
        double seed=Math.Min(width,Math.Max(56,Math.Min(94,width*.075)));
        double w=seed+(width-seed)*reach;
        // A short bead at the bottom lifts, stretches, then relaxes by 2 DIP.
        double h=Math.Min(height,14+(height-14)*(1-Math.Pow(1-Unit(ms/280),3)));
        h-=2.0*Ease((ms-254)/90)*(1-Ease((ms-344)/136));
        h=Math.Min(w,h);
        return new Rect((width-w)/2,(height-h)*.86,w,h);
    }
    internal static (double Opacity,double Scale,double Offset) Icon(double ms,double fraction){
        double t=Unit((ms-165-235*Math.Abs(Math.Clamp(fraction,-1,1)))/320);
        if(t>=1)return (1,1,0);
        double rise=1-Math.Pow(1-t,3);
        double bounce=Ease(t/.59)*(1-Ease((t-.59)/.41));
        return (Ease(t/.49),.78+.22*rise+.048*bounce,9*(1-rise)-2.35*bounce);
    }
    internal static double Tray(double ms)=>Ease((ms-480)/(Duration-480));

    // Slot drawing has several early continues. Pop its transform and opacity even
    // for the Start glyph and apps without indicators. No scope allocation at rest.
    internal readonly ref struct Slot {
        readonly DrawingContext? context;
        internal Slot(DrawingContext dc,double x,double y,double scale,double dy,double opacity){
            context=dc;
            dc.PushOpacity(opacity);
            dc.PushTransform(new MatrixTransform(scale,0,0,scale,x*(1-scale),y*(1-scale)+dy));
        }
        public void Dispose(){
            if(context==null)return;
            context.Pop();context.Pop();
        }
    }
}
