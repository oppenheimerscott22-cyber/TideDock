using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TideDock.Services;

namespace TideDock.Views;
internal sealed partial class TideBar {
    static readonly Pen arcPen=Frozen(new Pen(Brushes.DeepSkyBlue,2.25){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round});
    static readonly Brush countFill=Frozen(new SolidColorBrush(Color.FromRgb(192,29,55)));
    static readonly Typeface countFont=new("Segoe UI Semibold");
    internal bool GoToApp(string key){
        var match=Array.Find(apps,a=>a.Windows.Length>0 && App.Belongs(a,key));
        if(match==null || disposed)return false;
        Switch(match.Windows[0],false);return true;
    }
    internal static void DrawNotice(DrawingContext dc,DockApp app,double x,double y,double size,double pitch,double scale){
        if(app.Progress is double value && value>0 && value<1 && size>13){
            double r=Math.Min(pitch*.48,size*.5+2);
            double a=2*Math.PI*value;
            var center=new Point(x+size/2,y+size/2);
            var arc=new StreamGeometry();
            using(var c=arc.Open()){
                c.BeginFigure(new Point(center.X,center.Y-r),false,false);
                c.ArcTo(new Point(center.X+r*Math.Sin(a),center.Y-r*Math.Cos(a)),new Size(r,r),0,
                    value>.5,SweepDirection.Clockwise,true,false);
            }
            arc.Freeze();dc.DrawGeometry(null,arcPen,arc);
        }
        int n=App.Badge(app);
        if(n<1 || size<10)return;
        double h=Math.Clamp(size*.48,11,16);
        string label=n>99?"99+":n.ToString(CultureInfo.InvariantCulture);
        var text=new FormattedText(label,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,countFont,h*.69,Brushes.White,scale);
        double w=Math.Max(h,text.Width+6);
        double left=Math.Round((x+size-w*.72)*scale)/scale,top=Math.Round(Math.Max(1,y-h*.35)*scale)/scale;
        if(w>pitch-2){dc.DrawEllipse(countFill,null,new Point(x+size-2,y+3),4,4);return;}
        dc.DrawRoundedRectangle(countFill,null,new Rect(left,top,w,h),h/2,h/2);
        dc.DrawText(text,new Point(left+(w-text.Width)*.5,top+(h-text.Height)*.5));
    }
}
