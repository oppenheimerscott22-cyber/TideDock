using System.Windows;
using System.Windows.Media;

namespace AI_Island.Views;

// The eyelet is the pivot, not the centre of the text. Physics uses seconds and DIP.
internal sealed class LyricMotion {
    internal const double Length=76;
    internal double Age {get;private set;}
    internal double Angle {get;private set;}
    internal double Tilt {get;private set;}
    internal double Stretch {get;private set;}
    double spin,speed,turn;
    internal bool Held {get;private set;}
    internal bool Moving=>Age<1.65 || Held || Angle!=0 || Stretch!=0 || Tilt!=0;
    internal static double Unit(double v)=>Math.Clamp(v,0,1);
    internal static double Ease(double v){v=Unit(v);return v*v*(3-2*v);}
    internal void Start(bool animated){
        Held=false;Age=animated?0:2;
        Angle=Tilt=Stretch=spin=speed=turn=0;
    }
    internal void Grab(){
        Held=true;Age=Math.Max(1.65,Age);speed=spin=turn=0;
    }
    internal void Pull(double x,double y,double elapsed){
        if(!Held)return;
        double a=Math.Clamp(Math.Atan2(x,Math.Max(18,y)),-1.02,1.02);
        double extension=Math.Clamp(Math.Sqrt(x*x+y*y)-Length,-23,47);
        double dt=Math.Clamp(elapsed,.009,.075);
        spin=Math.Clamp(.45*spin+.55*(a-Angle)/dt,-3.2,3.2);
        speed=Math.Clamp(.4*speed+.6*(extension-Stretch)/dt,-150,150);
        Angle=a;Stretch=extension;Tilt=-a*.26;
    }
    internal void Release(){Held=false;}
    internal void Nudge(double delta){
        if(!Held && Age>1.1 && Math.Abs(delta)>.1)
            spin=Math.Clamp(spin+Math.Clamp(delta*.009,-.48,.48),-2.2,2.2);
    }
    internal void Advance(double seconds){
        if(Held)return;
        double dt=Math.Clamp(seconds,0,.10);
        if(Age<.80 && Age+dt>=.80){speed=124;spin=.73;}
        Age+=dt;
        if(Age<.80)return;
        while(dt>0){
            double h=Math.Min(dt,1d/140);dt-=h;
            // A damped pendulum and a much stiffer radial spring, integrated in substeps.
            spin-=h*(27*Math.Sin(Angle)+3.8*spin);
            speed-=h*(127*Stretch+12*speed);
            turn-=h*(62*(Tilt+Angle*.27)+7.5*turn);
            Angle=Math.Clamp(Angle+h*spin,-1.08,1.08);
            Stretch=Math.Clamp(Stretch+h*speed,-24,48);
            Tilt=Math.Clamp(Tilt+h*turn,-.27,.27);
        }
        if(Age>1.6 && Math.Abs(Angle)+Math.Abs(spin)<.002 && Math.Abs(Stretch)+Math.Abs(speed)<.045 &&
            Math.Abs(Tilt)+Math.Abs(turn)<.002)Angle=Tilt=Stretch=spin=speed=turn=0;
    }
    internal (double X,double Y) Tip(){
        double r=Length+Stretch;
        return (Math.Sin(Angle)*r,Math.Cos(Angle)*r);
    }
}

// Retained vector drawing: glass beads, tapered liquid filament and individual
// silver links. No image sequence, per-frame screenshot or idle rendering loop.
internal sealed class LyricFilament:FrameworkElement {
    static T Frozen<T>(T x) where T:Freezable {x.Freeze();return x;}
    static SolidColorBrush Solid(string x)=>Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(x)));
    static GradientStop Stop(string hex,double x)=>new((Color)ColorConverter.ConvertFromString(hex),x);
    static readonly Brush metal=Frozen(new LinearGradientBrush(new GradientStopCollection{
        Stop("#4D586C",0),Stop("#F8FCFF",.19),Stop("#99AEC2",.38),Stop("#FFFFFF",.6),Stop("#465269",.84),Stop("#D3E8FF",1)
    },new Point(.08,0),new Point(.82,1)));
    static readonly Brush water=Frozen(new RadialGradientBrush(new GradientStopCollection{
        Stop("#FCFFFFFF",0),Stop("#CCCAE6F8",.23),Stop("#957A98AC",.54),Stop("#B848596D",.75),Stop("#EDDEFBFF",.95),Stop("#FFFEFFFF",1)
    }){GradientOrigin=new(.28,.18),Center=new(.49,.5),RadiusX=.55,RadiusY=.55});
    static readonly Brush shine=Solid("#F7FFFFFF");
    static readonly Pen border=Frozen(new Pen(Solid("#B92B3442"),2.65));
    static readonly Pen thread=Frozen(new Pen(metal,1.78));
    static readonly Pen spec=Frozen(new Pen(shine,.76));
    static readonly Pen edge=Frozen(new Pen(Solid("#8B374457"),.85));
    double age,side;
    Point start,tip;
    internal void Frame(double t,Point mount,Point hinge,int sign){
        age=t;start=mount;tip=hinge;side=sign;InvalidateVisual();
    }
    static void Pearl(DrawingContext g,Point p,double rx,double ry){
        if(rx<.1 || ry<.1)return;
        g.DrawEllipse(water,edge,p,rx,ry);
        g.DrawEllipse(shine,null,new(p.X-rx*.34,p.Y-ry*.45),rx*.20,ry*.115);
        g.DrawEllipse(shine,null,new(p.X+rx*.48,p.Y+ry*.49),rx*.085,ry*.08);
    }
    static void Link(DrawingContext g,Point p,Vector v,int i,double size){
        g.PushTransform(new RotateTransform(-Math.Atan2(v.X,v.Y)*180/Math.PI,p.X,p.Y));
        double w=(i%2==0?2.65:1.32)*size,h=4.35*size;
        g.DrawEllipse(null,border,p,w,h);
        g.DrawEllipse(null,thread,p,w,h);
        g.DrawLine(spec,new(p.X-w*.92,p.Y-h*.37),new(p.X-w*.92,p.Y+h*.17));
        g.Pop();
    }
    static void Segment(DrawingContext g,Point from,Point to,double ratio,int count,double size=1){
        var v=to-from;
        for(int i=0;i<count;i++){
            double u=(i+.5)/count;
            if(u>ratio)break;
            Link(g,from+v*u,v,i,size);
        }
    }
    static void Liquid(DrawingContext g,Point end,double k){
        if(k<=0)return;
        double belly=2.5+6*k;
        var line=new StreamGeometry();
        using(var c=line.Open()){
            c.BeginFigure(new(-belly*1.6,0),true,true);
            c.BezierTo(new(0,2),new(end.X*.25,end.Y*.24),new(end.X*.5-.84,end.Y*.5),true,false);
            c.BezierTo(new(end.X-.7,end.Y*.82),new(end.X-belly*.35,end.Y-8),new(end.X-belly,end.Y),true,false);
            c.LineTo(new(end.X+belly,end.Y),true,false);
            c.BezierTo(new(end.X+belly*.35,end.Y-8),new(end.X+.7,end.Y*.82),new(end.X*.5+.84,end.Y*.5),true,false);
            c.BezierTo(new(end.X*.25,end.Y*.24),new(0,2),new(belly*1.6,0),true,false);
        }
        line.Freeze();g.DrawGeometry(metal,edge,line);
    }
    protected override void OnRender(DrawingContext g){
        if(age<=0)return;
        g.PushTransform(new TranslateTransform(start.X,start.Y));
        g.PushTransform(new ScaleTransform(1,side));
        var hinge=new Point(tip.X-start.X,(tip.Y-start.Y)*side);
        double gather=LyricMotion.Ease(age/.39);
        double fall=LyricMotion.Unit((age-.34)/.47);
        double chain=LyricMotion.Ease((age-.88)/.35);
        double wrap=LyricMotion.Ease((age-1.10)/.5);
        if(age<.52){
            for(int i=0;i<8;i++){
                double t=LyricMotion.Ease((age-i*.014)/.32);
                double r=(2.6+i%3)*Math.Sin(t*Math.PI);
                Pearl(g,new((i%2==0?1:-1)*(25+i*8)*(1-t),-3+Math.Sin(t*3+i)*2),r*1.55,r);
            }
        }
        if(chain<1){
            g.PushOpacity(1-chain);
            double down=7*gather+fall*fall*(hinge.Y+5);
            Point drop=new(hinge.X*fall,down);
            if(gather>.03)Liquid(g,drop,gather*(1-.75*fall));
            double rad=13*gather*(1-LyricMotion.Ease((age-.80)/.19));
            Pearl(g,drop,rad*(1-.15*fall),rad*(.72+.58*fall));
            g.Pop();
        }
        if(chain>0){
            g.PushOpacity(chain);
            // Endpoints stay fixed; the alternating links stretch slightly instead of popping.
            double unit=Math.Clamp((hinge-new Point()).Length/LyricMotion.Length,.78,1.47);
            Segment(g,new(0,0),hinge,1,12,unit);
            g.DrawEllipse(null,border,new(),4.6,4.1);
            g.DrawEllipse(null,thread,new(),4.6,4.1);
            g.DrawEllipse(metal,edge,hinge,6.2,5.2);
            g.DrawEllipse(null,border,hinge,3.6,3.6);
            g.DrawEllipse(null,spec,hinge,3.1,3.1);
            g.Pop();
        }
        if(wrap>0){
            // Two turns climb from the bail. The rear half is hidden by the capsule.
            for(int pass=0;pass<2;pass++){
                double t=LyricMotion.Unit(wrap*1.65-pass*.65);
                if(t<=0)continue;
                double dx=pass==0?4:-4;
                var near=new Point(dx*.88,-2.8);
                var far=new Point(dx*2.15,-43);
                Segment(g,near,far,t,9,.77);
                if(t>.9){
                    g.PushOpacity((t-.9)*10);
                    g.DrawEllipse(metal,edge,new(far.X,-44),3.45,2.1);
                    g.Pop();
                }
            }
        }
        g.Pop();g.Pop();
    }
}
