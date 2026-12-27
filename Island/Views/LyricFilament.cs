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
    internal bool Returning {get;private set;}
    internal bool Moving=>Returning?Age>0:Age<1.65 || Held || Angle!=0 || Stretch!=0 || Tilt!=0;
    internal static double Unit(double v)=>Math.Clamp(v,0,1);
    internal static double Ease(double v){v=Unit(v);return v*v*(3-2*v);}
    internal void Start(bool animated){
        Held=Returning=false;Age=animated?0:2;
        Angle=Tilt=Stretch=spin=speed=turn=0;
    }
    // Run the same glass, wrap, chain and liquid keyframes in reverse. Start
    // from the current frame even if playback ends halfway through the drop.
    internal void Recall(){
        Held=false;Returning=true;Age=Math.Min(Age,1.60);
    }
    internal void Resume()=>Returning=false;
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
        if(!Returning && Age<.80 && Age+dt>=.80){speed=124;spin=.73;}
        Age=Returning?Math.Max(0,Age-dt*2):Age+dt;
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

    // Both pendants share the exact reveal and rewind. Only the mount and the
    // metal finish differ; the glyph layer snaps at rest, never mid-swing.
    internal (Point Hinge,double ScaleX,double ScaleY,double Lean,double Opacity,bool Interactive)
        Pose(Point mount,double x,int direction,double fit,DpiScale dpi){
        double t=Age,shift=Ease((t-.39)/.45);
        Point hinge=new(mount.X+(x-mount.X)*shift,mount.Y+direction*Tip().Y);
        double k=Ease((t-.765)/.445);
        double rebound=.055*Math.Sin(k*Math.PI*1.22)*Math.Sin(k*Math.PI);
        double sx=fit*(.068+.932*k+rebound);
        double sy=fit*(.32+.68*Ease((t-.77)/.305)+.09*Math.Sin(k*Math.PI));
        if(!Moving && t>1.5){
            hinge=new(Math.Round(hinge.X*dpi.DpiScaleX)/dpi.DpiScaleX,
                      Math.Round(hinge.Y*dpi.DpiScaleY)/dpi.DpiScaleY);
            sx=sy=fit;
        }
        return (hinge,sx,sy,Tilt*180/Math.PI*direction,Ease((t-.765)/.145),!Returning && t>=1.15);
    }
    internal (double X,double Y) Tip(){
        double r=Length+Stretch;
        return (Math.Sin(Angle)*r,Math.Cos(Angle)*r);
    }
}

// Retained vector drawing: glass beads, tapered liquid filament and individual
// metal links. No image sequence, per-frame screenshot or idle rendering loop.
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
    // The notification gets its own warm reflections; never recolour the
    // shared silver brushes already in use by the player.
    static readonly Brush gold=Frozen(new LinearGradientBrush(new GradientStopCollection{
        Stop("#754113",0),Stop("#FFF6BE",.19),Stop("#DF9A2B",.38),
        Stop("#FFFBDD",.6),Stop("#9F5A10",.84),Stop("#FFDB73",1)
    },new Point(.08,0),new Point(.82,1)));
    static readonly Brush amber=Frozen(new RadialGradientBrush(new GradientStopCollection{
        Stop("#FFFFFEED",0),Stop("#EEFFDE85",.23),Stop("#B6D98822",.54),
        Stop("#D484460C",.75),Stop("#FEFFDE81",.95),Stop("#FFFFF7DA",1)
    }){GradientOrigin=new(.28,.18),Center=new(.49,.5),RadiusX=.55,RadiusY=.55});
    static readonly Pen goldBorder=Frozen(new Pen(Solid("#CA54310E"),2.65));
    static readonly Pen goldThread=Frozen(new Pen(gold,1.78));
    static readonly Pen goldRim=Frozen(new Pen(Solid("#AE995314"),.85));
    internal bool Gold {get;set;}
    // A pair of clasps inset just past the rounded ends of the upper plate.
    internal static double ClaspOffset(double width)=>Math.Max(width*.25,width*.5-30);
    internal Vector HalfSpan {get;set;}
    Brush Metal=>Gold?gold:metal;
    Pen BorderPen=>Gold?goldBorder:border;
    Pen ThreadPen=>Gold?goldThread:thread;
    Pen EdgePen=>Gold?goldRim:edge;
    double age,side;
    Point start,tip;
    internal void Frame(double t,Point mount,Point hinge,int sign){
        age=t;start=mount;tip=hinge;side=sign;InvalidateVisual();
    }
    void Pearl(DrawingContext g,Point p,double rx,double ry){
        if(rx<.1 || ry<.1)return;
        g.DrawEllipse(Gold?amber:water,EdgePen,p,rx,ry);
        g.DrawEllipse(shine,null,new(p.X-rx*.34,p.Y-ry*.45),rx*.20,ry*.115);
        g.DrawEllipse(shine,null,new(p.X+rx*.48,p.Y+ry*.49),rx*.085,ry*.08);
    }
    void Link(DrawingContext g,Point p,Vector v,int i,double size){
        g.PushTransform(new RotateTransform(-Math.Atan2(v.X,v.Y)*180/Math.PI,p.X,p.Y));
        double w=(i%2==0?2.65:1.32)*size,h=4.35*size;
        g.DrawEllipse(null,BorderPen,p,w,h);
        g.DrawEllipse(null,ThreadPen,p,w,h);
        g.DrawLine(spec,new(p.X-w*.92,p.Y-h*.37),new(p.X-w*.92,p.Y+h*.17));
        g.Pop();
    }
    void Segment(DrawingContext g,Point from,Point to,double ratio,int count,double size=1){
        var v=to-from;
        for(int i=0;i<count;i++){
            double u=(i+.5)/count;
            if(u>ratio)break;
            Link(g,from+v*u,v,i,size);
        }
    }
    void Liquid(DrawingContext g,Point end,double k){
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
        line.Freeze();g.DrawGeometry(Metal,EdgePen,line);
    }
    void GoldLinks(DrawingContext g,Point end){
        // Keep the same links through the normal swing. Only pay out more
        // links on a long pull, instead of stretching them into giant ovals.
        var v=new Vector(end.X,end.Y);
        double length=v.Length;
        double rest=Math.Sqrt(HalfSpan.LengthSquared+LyricMotion.Length*LyricMotion.Length);
        int count=Math.Max(2,(int)Math.Round(Math.Clamp(rest/5.5,length/7,length/4.25)));
        double scale=Math.Clamp(length/count/6.33,.66,1.1);
        double sag=Math.Clamp(Math.Min(end.Y*.13,length*.038),0,7);
        for(int i=0;i<count;i++){
            double u=(i+.5)/count;
            Point center=new(end.X*u,end.Y*u+4*sag*u*(1-u));
            Vector tangent=new(end.X,end.Y+4*sag*(1-2*u));
            Link(g,center,tangent,i,scale);
        }
    }
    void Strand(DrawingContext g,Point hinge){
        double gather=LyricMotion.Ease(age/.39);
        double fall=LyricMotion.Unit((age-.34)/.47);
        double chain=LyricMotion.Ease((age-.88)/.35);
        double wrap=LyricMotion.Ease((age-1.10)/.5);
        if(age<.52){
            for(int i=0;i<(Gold?5:8);i++){
                double t=LyricMotion.Ease((age-i*.014)/.32);
                double r=(2.6+i%3)*Math.Sin(t*Math.PI)*(Gold?.7:1);
                Pearl(g,new((i%2==0?1:-1)*(Gold?9+i*3:25+i*8)*(1-t),-3+Math.Sin(t*3+i)*2),r*1.55,r);
            }
        }
        if(chain<1){
            g.PushOpacity(1-chain);
            // Gold droplets leave the two shoulders together, meeting at
            // the very same pivot that carries the card during a drag.
            if(Gold)g.PushTransform(new RotateTransform(-Math.Atan2(hinge.X,hinge.Y)*180/Math.PI));
            Point drop=Gold?new(0,7*gather*(1-fall*fall)+(hinge-new Point()).Length*fall*fall)
                           :new(hinge.X*fall,7*gather+fall*fall*(hinge.Y+5));
            if(gather>.03)Liquid(g,drop,gather*(1-.75*fall));
            double rad=(Gold?9:13)*gather*(1-LyricMotion.Ease((age-.80)/.19));
            Pearl(g,drop,rad*(1-.15*fall),rad*(.72+.58*fall));
            if(Gold)g.Pop();
            g.Pop();
        }
        if(chain>0){
            g.PushOpacity(chain);
            if(Gold)GoldLinks(g,hinge);
            else{
                double unit=Math.Clamp((hinge-new Point()).Length/LyricMotion.Length,.78,1.47);
                Segment(g,new(0,0),hinge,1,12,unit);
            }
            g.DrawEllipse(null,BorderPen,new(),Gold?3.9:4.6,Gold?3.6:4.1);
            g.DrawEllipse(null,ThreadPen,new(),Gold?3.9:4.6,Gold?3.6:4.1);
            g.Pop();
        }
        if(Gold && wrap>0){
            // Small studs stay on the rim, clear of the clock and lyrics.
            g.DrawEllipse(Metal,EdgePen,new(0,-4.2),3.8*wrap,2.1*wrap);
        }else if(wrap>0){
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
                    g.DrawEllipse(Metal,EdgePen,new(far.X,far.Y-1),3.45,2.1);
                    g.Pop();
                }
            }
        }
    }
    protected override void OnRender(DrawingContext g){
        if(age<=0)return;
        g.PushTransform(new TranslateTransform(start.X,start.Y));
        g.PushTransform(new ScaleTransform(1,side));
        var hinge=new Point(tip.X-start.X,(tip.Y-start.Y)*side);
        if(Gold){
            var arm=new Vector(HalfSpan.X,HalfSpan.Y*side);
            g.PushTransform(new TranslateTransform(-arm.X,-arm.Y));
            Strand(g,hinge+arm);
            g.Pop();
            g.PushTransform(new TranslateTransform(arm.X,arm.Y));
            Strand(g,hinge-arm);
            g.Pop();
        }else Strand(g,hinge);
        // One shared eye on the card, drawn above both runs.
        double chain=LyricMotion.Ease((age-.88)/.35);
        if(chain>0){
            g.PushOpacity(chain);
            g.DrawEllipse(Metal,EdgePen,hinge,6.2,5.2);
            g.DrawEllipse(null,BorderPen,hinge,3.6,3.6);
            g.DrawEllipse(null,spec,hinge,3.1,3.1);
            g.Pop();
        }
        g.Pop();g.Pop();
    }
}
