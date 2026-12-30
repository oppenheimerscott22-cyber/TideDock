using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TideDock.Views;
using Shape=System.Windows.Shapes.Path;

namespace TideDock.Space;

// Geometry is in logical units; the UI, native glass mask and hit tests share it.
internal static class OrbitPlan {
    internal const double C=486,Core=54,Span=116,EndRound=16,GripRound=11,FanRound=21;
    internal enum Side {Free,Left,Top,Right,Bottom}
    internal static double Axis(Side s)=>s switch{Side.Top=>90,Side.Right=>180,Side.Bottom=>270,_=>0};
    internal static int Capacity(Side s)=>s==Side.Free?10:5;
    internal static int Pages(int n)=>Math.Max(1,(n+9)/10);
    internal static int PageSize(int n)=>Math.Max(1,(n+Pages(n)-1)/Pages(n));
    internal static SpaceItem[] Bank(SpaceItem[] folders,int page)=>
        folders.Skip(page*PageSize(folders.Length)).Take(PageSize(folders.Length)).ToArray();
    // The angular viewport may change, but the radius belongs to the entire
    // collection, never the subset that fits in the visible half.
    internal static double Radius(int n)=>216+Math.Min(n,10)*6;
    internal static double Hole(double r)=>r*.56;
    internal static Geometry Annulus(double radius,Side side){
        if(side!=Side.Free)return Outline(Band(Hole(radius),radius,Axis(side),180,EndRound));
        var g=new CombinedGeometry(GeometryCombineMode.Exclude,
            new EllipseGeometry(new(C,C),radius,radius),
            new EllipseGeometry(new(C,C),Hole(radius),Hole(radius)));
        g.Freeze();return g;
    }
    internal static double Sweep(Side s)=>s==Side.Free?360:180;
    internal static double Mid(int i,int n,Side s=Side.Free)=>s==Side.Free?-90+360.0*i/Math.Max(1,n):
        Axis(s)-90+180*(i+.5)/Math.Max(1,n);
    internal static double FanAngle(int i,int n,Side s)=>s==Side.Free?Mid(i,n):
        Math.Clamp(Mid(i,n,s),Axis(s)-30,Axis(s)+30);
    internal static Point PointAt(double radius,double degrees){
        double a=Math.PI*degrees/180;
        return new(C+Math.Cos(a)*radius,C+Math.Sin(a)*radius);
    }
    // One contour for ink, hit-testing, live glass and the inset refraction.
    // Trim both circular and radial edges before rounding the four joins.
    internal static Point[] Band(double inner,double outer,double center,double width,double corner=12,double inset=0){
        int count=Math.Max(8,(int)Math.Ceiling(width/1.5));
        var points=new List<Point>(2*count+40);
        bool closed=width>=360;
        var rounding=closed?0:Math.Min(corner,Math.Min((outer-inner)*.42,
            (inner>0?inner:outer)*width*Math.PI/180*.38));
        void Arc(double r,bool inside){
            double sign=inside?-1:1;
            double trim=closed?0:Math.Asin(Math.Min(1,inset/r))*180/Math.PI;
            double pad=rounding/r*180/Math.PI;
            double a=center-sign*(width*.5-trim),b=center+sign*(width*.5-trim);
            double first=a+sign*pad,span=b-a-sign*2*pad;
            Point SidePoint(double at){
                var p=PointAt(r,at);
                double line=(at<center?center-width*.5:center+width*.5)*Math.PI/180;
                return new(p.X-sign*rounding*Math.Cos(line),p.Y-sign*rounding*Math.Sin(line));
            }
            void Bend(Point from,Point via,Point to){
                for(int i=0;i<=8;i++){
                    double t=i/8d,s=1-t;
                    points.Add(new(s*s*from.X+2*s*t*via.X+t*t*to.X,s*s*from.Y+2*s*t*via.Y+t*t*to.Y));
                }
            }
            if(!closed)Bend(SidePoint(a),PointAt(r,a),PointAt(r,first));
            for(int i=closed?0:1;i<=(closed?count:count-1);i++)points.Add(PointAt(r,first+span*i/count));
            if(!closed)Bend(PointAt(r,first+span),PointAt(r,b),SidePoint(b));
        }
        Arc(outer,false);
        if(inner>0)Arc(inner,true);
        return points.ToArray();
    }
    internal static StreamGeometry Outline(Point[] points){
        StreamGeometry geom=new();
        using(var c=geom.Open()){
            c.BeginFigure(points[0],true,true);
            for(int i=1;i<points.Length;i++)c.LineTo(points[i],true,true);
        }
        geom.Freeze();return geom;
    }
    internal static void Center(FrameworkElement element,Point pos){
        Canvas.SetLeft(element,pos.X-element.Width/2);
        Canvas.SetTop(element,pos.Y-element.Height/2);
    }
    // Keep icons upright. Bounding the tile diagonal rather than just the
    // width protects all orientations, including oblique fans near a corner.
    internal readonly record struct FanGrid(SpaceLook Look,int Visible,bool Paged){
        int First=>Math.Min(Visible,Look.ItemsPerFan/2-1);
        int Outer=>Paged?Look.ItemsPerFan/2+1:Visible-First;
        static double Step(int n)=>96d/Math.Max(4,n-1);
        internal double Height=>Look.IconSize+Math.Ceiling(Look.Scale(11.5)*1.45)+3;
        internal double Width=>Math.Min(Look.ColumnWidth,Math.Floor(Math.Sqrt(78*78-Height*Height)));
        internal Point FileAt(int index,double radius,double angle){
            bool inner=index<First;
            int n=inner?First:Outer;
            double offset=(inner?index:index-First)-(n-1)*.5;
            return PointAt(radius+(inner?43:126),angle+Step(n)*offset);
        }
        // Controls live in the gaps of the outer row: no button covers the
        // last shortcut even at maximum density, icon size or text scale.
        internal Point NavAt(int i,double radius,double angle){
            double gap=Outer%2==0?0:.5;
            return PointAt(radius+175,angle+Step(Outer)*(Paged?i-2+gap:gap));
        }
    }
}

internal sealed partial class FolderOrbit : Window {
    static readonly Brush Edge=CardSkin.Seal(new SolidColorBrush(Color.FromArgb(95,217,235,243)));
    static readonly Brush Sheen=CardSkin.Seal(new LinearGradientBrush(
        Color.FromArgb(52,228,249,255),Color.FromArgb(4,183,217,255),80));
    sealed class Slice {
        internal readonly Shape Wedge=new(){Stroke=Edge,StrokeThickness=.6,StrokeLineJoin=PenLineJoin.Round};
        internal readonly Border Label;
        internal readonly ScaleTransform Zoom=new();
        internal readonly SolidColorBrush Highlight=new(){Opacity=0};
        readonly RotateTransform turn=new(0,OrbitPlan.C,OrbitPlan.C);
        readonly TranslateTransform labelPosition=new();
        readonly TextBlock title;
        double lastRadius=-1,lastSpan;
        internal Slice(Canvas canvas,SpaceItem folder,int n,Brush ink,SpaceLook look){
            var body=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var symbol=CardSkin.Text("\uE8B7",n>8?23:26,ink);
            symbol.FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets");symbol.HorizontalAlignment=HorizontalAlignment.Center;
            body.Children.Add(symbol);
            title=CardSkin.Text("",14,ink);title.HorizontalAlignment=HorizontalAlignment.Center;
            Bind(folder,n);
            title.Margin=new(0,4,0,0);look.Ink(title,14,true);
            body.Children.Add(title);
            Label=new Border{Child=body,Width=n>8?84:100,Height=64,IsHitTestVisible=false};
            Wedge.RenderTransform=turn;
            Label.RenderTransformOrigin=new(.5,.5);
            Label.RenderTransform=new TransformGroup{Children={Zoom,labelPosition}};
            canvas.Children.Add(Wedge);canvas.Children.Add(Label);
        }
        internal void Bind(SpaceItem folder,int count){
            var name=folder.Title=="应用与快捷方式"?"应用":folder.Title;
            int chars=count>8?5:6;
            title.Text=name.Length>chars?name[..(chars-1)]+"…":name;
        }
        internal void Set(double angle,double span,double radius,int n,double? labelAngle=null){
            // Scrolling within a bank only rotates existing geometry and
            // translates the upright label, without remeasuring the Canvas.
            if(Math.Abs(radius-lastRadius)>.001||Math.Abs(span-lastSpan)>.001){
                lastRadius=radius;lastSpan=span;
                Wedge.Data=OrbitPlan.Outline(OrbitPlan.Band(OrbitPlan.Hole(radius)+1.5,radius-1.5,0,Math.Max(.75,span-.9)));
            }
            turn.Angle=angle;
            double at=(OrbitPlan.Hole(radius)+radius)*.5;
            var p=OrbitPlan.PointAt(at,labelAngle??angle);
            labelPosition.X=p.X-Label.Width*.5;labelPosition.Y=p.Y-Label.Height*.5;
        }
    }
    internal static FrameworkElement Preview(SpaceItem[] folders,Brush ink,Brush selected,Brush tile,SpaceLook look){
        double r=OrbitPlan.Radius(folders.Length);
        Canvas panel=new(){Width=r*2+6,Height=r*2+6};
        var layer=new Canvas{Width=2*OrbitPlan.C,Height=2*OrbitPlan.C};
        panel.Children.Add(layer);Canvas.SetLeft(layer,r+3-OrbitPlan.C);Canvas.SetTop(layer,r+3-OrbitPlan.C);
        for(int i=0;i<folders.Length;i++){
            var slice=new Slice(layer,folders[i],folders.Length,ink,look);
            slice.Wedge.Fill=i==0?selected:tile;
            slice.Set(OrbitPlan.Mid(i,folders.Length),360d/folders.Length,r,folders.Length);
        }
        var text=CardSkin.Text(folders.Length==0?"＋":folders.Length.ToString("00"),22,ink);
        text.HorizontalAlignment=HorizontalAlignment.Center;
        var core=new Border{Width=2*OrbitPlan.Core,Height=2*OrbitPlan.Core,CornerRadius=new(OrbitPlan.Core),Background=tile,Child=text};
        layer.Children.Add(core);OrbitPlan.Center(core,new(OrbitPlan.C,OrbitPlan.C));
        return panel;
    }
}
