using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AI_Island.Services;
using System.Runtime.InteropServices;

namespace AI_Island.Views;

// WPF version of the five cuts of the wallpaper's 1254-unit pressing.
// Only the rotor is animated during playback. Idle pieces use frozen geometry.
internal sealed class RecordFace : Grid {
    readonly Grid rotor=new(){Width=40,Height=40,RenderTransformOrigin=new(.5,.5)};
    readonly RotateTransform turn=new();
    readonly List<(TranslateTransform Move,double X,double Y)> chips=[];
    readonly ImageBrush sleeve=new(){Stretch=Stretch.UniformToFill};
    readonly Ellipse label=new(){Width=17,Height=17,Stroke=Brushes.Black,StrokeThickness=.7};
    static readonly Brush paper=new LinearGradientBrush(Color.FromRgb(255,224,180),Color.FromRgb(197,45,59),55);
    readonly Canvas dust=new(){Width=40,Height=40,Visibility=Visibility.Collapsed};
    readonly ScaleTransform size=new();
    enum State { Idle, Playing, Broken, Leaving }
    State phase;
    int generation;
    bool moving;
    internal int Rate {get;private set;}=ReadRate();
    [DllImport("user32.dll")] static extern nint GetDC(nint handle);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint handle,nint dc);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(nint dc,int key);
    static int ReadRate(){
        nint dc=GetDC(0);
        if(dc==0)return 120;
        try{
            int hz=GetDeviceCaps(dc,116); // VREFRESH, the island is on the primary monitor
            return hz<2?120:Math.Clamp(hz,60,360);
        }finally{ReleaseDC(0,dc);}
    }
    static readonly string[] cuts=[
        "0 0 879 0 877 76 913 137 910 169 952 227 931 254 957 291 912 358 882 412 872 430 938 485 998 520 1038 575 1021 634 917 670 888 736 852 785 832 836 824 914 765 942 712 978 681 1044 541 1127 516 1205 483 1254 0 1254",
        "879 0 1254 0 1254 60 1062 222 964 263 931 254 952 227 910 169 913 137 877 76",
        "931 254 964 263 1062 222 1254 60 1254 490 1148 535 1116 571 1038 575 998 520 938 485 872 430 882 412 912 358 957 291",
        "1038 575 1116 571 1148 535 1254 490 1254 834 1072 907 974 921 877 891 824 914 832 836 852 785 888 736 917 670 1021 634",
        "483 1254 516 1205 541 1127 681 1044 712 978 765 942 824 914 877 891 974 921 1072 907 1254 834 1254 1254"
    ];
    static readonly (double X,double Y)[] offsets=[(-1.15,0),(2.1,-2.5),(1.55,-.9),(2.4,.8),(.55,2.6)];
    readonly Grid plate=new();
    readonly Grid fragments=new();
    static Brush Wax(){
        var g=new DrawingGroup();
        using(var d=g.Open()){
            var wax=new LinearGradientBrush{StartPoint=new(.15,.07),EndPoint=new(.85,.93)};
            foreach(var (at,c) in new (double,byte)[]{(0,7),(.25,24),(.39,73),(.43,38),(.5,13),(.61,55),(.68,30),(.94,6),(1,35)})
                wax.GradientStops.Add(new(Color.FromRgb(c,c,(byte)(c+4)),at));
            d.DrawEllipse(wax,new Pen(new SolidColorBrush(Color.FromArgb(196,212,213,217)),.65),new(20,20),19.6,19.6);
            for(double r=9;r<19;r+=1.15)d.DrawEllipse(null,new Pen(new SolidColorBrush(Color.FromArgb(115,2,3,5)),.55),new(20,20),r,r);
            foreach(int angle in new[]{0,180}){
                d.PushTransform(new RotateTransform(angle,20,20));
                d.DrawGeometry(new SolidColorBrush(Color.FromArgb(40,240,244,255)),null,Geometry.Parse("M20,20 L24,1.5 A19,19 0 0 1 32,5 Z"));
                d.Pop();
            }
        }
        var b=new DrawingBrush(g);b.Freeze();return b;
    }
    static readonly Brush wax=Wax();
    internal RecordFace(){
        Width=Height=40;Background=Brushes.Transparent;
        IsHitTestVisible=false;
        rotor.RenderTransform=turn;Children.Add(rotor);
        plate.Background=wax;rotor.Children.Add(plate);
        for(int i=0;i<cuts.Length;i++){
            var clip=Geometry.Parse("M"+cuts[i]+" Z").Clone();
            clip.Transform=new ScaleTransform(40d/1254,40d/1254);clip.Freeze();
            var move=new TranslateTransform();
            chips.Add((move,offsets[i].X,offsets[i].Y));
            fragments.Children.Add(new Border{Background=wax,Clip=clip,RenderTransform=move});
        }
        rotor.Children.Add(fragments);
        rotor.Children.Add(label);
        rotor.Children.Add(new Ellipse{Width=3.2,Height=3.2,Fill=Brushes.Black,Stroke=Brushes.White,StrokeThickness=.45});
        IsVisibleChanged+=(_,_)=>Spin();
        Children.Add(dust);
        RenderTransform=size;RenderTransformOrigin=new(.5,.5);
        fragments.Visibility=Visibility.Hidden;
        Opacity=0;
    }
    internal void RefreshRate(){
        int next=ReadRate();
        if(Rate==next)return;
        Rate=next;moving=false;Spin();
    }
    void Spin(){
        bool play=IsVisible && phase==State.Playing && SystemParameters.ClientAreaAnimation;
        if(play==moving)return;
        moving=play;
        double start=turn.Angle%360;
        turn.BeginAnimation(RotateTransform.AngleProperty,null);
        turn.Angle=start;
        if(!play)return;
        var spin=new DoubleAnimation(start,start+360,TimeSpan.FromSeconds(13.6)){RepeatBehavior=RepeatBehavior.Forever};
        Timeline.SetDesiredFrameRate(spin,Rate);
        turn.BeginAnimation(RotateTransform.AngleProperty,spin);
    }
    void Ease(DependencyObject target,DependencyProperty key,double value,int ms,Action? end=null,int delay=0){
        var surface=(IAnimatable)target;
        double from=(double)target.GetValue(key);
        surface.BeginAnimation(key,null);
        target.SetValue(key,value);
        if(ms==0 || !SystemParameters.ClientAreaAnimation){end?.Invoke();return;}
        var animation=new DoubleAnimation(from,value,TimeSpan.FromMilliseconds(ms)){
            FillBehavior=FillBehavior.Stop,
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
        if(delay!=0){
            // A delayed clock must hold the old value until it starts.
            target.SetValue(key,from);
            animation.BeginTime=TimeSpan.FromMilliseconds(delay);
            animation.FillBehavior=FillBehavior.HoldEnd;
        }
        Timeline.SetDesiredFrameRate(animation,Rate);
        int stamp=generation;
        if(end!=null)animation.Completed+=(_,_)=>{if(stamp==generation)end();};
        surface.BeginAnimation(key,animation);
    }
    void Spread(double factor,int ms){
        foreach(var chip in chips){
            Ease(chip.Move,TranslateTransform.XProperty,chip.X*factor,ms);
            Ease(chip.Move,TranslateTransform.YProperty,chip.Y*factor,ms);
        }
    }
    void Scale(double factor,int ms){
        Ease(size,ScaleTransform.ScaleXProperty,factor,ms);
        Ease(size,ScaleTransform.ScaleYProperty,factor,ms);
    }
    internal void Set(MediaCard song){
        sleeve.ImageSource=song.Cover;
        label.Fill=song.Cover==null?paper:sleeve;
        var next=song.Playing?State.Playing:State.Broken;
        if(phase==next)return;
        bool first=phase==State.Idle;
        generation++;phase=next;
        dust.Children.Clear();dust.Visibility=Visibility.Collapsed;
        int ms=IsVisible && SystemParameters.ClientAreaAnimation?390:0;
        if(first){Scale(.63,0);Spread(3,0);plate.Opacity=0;}
        Ease(rotor,OpacityProperty,1,ms/2);
        Ease(this,OpacityProperty,1,ms/2);
        Scale(1,ms);
        fragments.Visibility=Visibility.Visible;
        if(song.Playing){
            Spread(0,ms);
            Ease(plate,OpacityProperty,1,ms,()=>fragments.Visibility=Visibility.Hidden);
        }else{
            Ease(plate,OpacityProperty,0,0);
            if(ms==0)Spread(1.55,0);
            else{
                foreach(var c in chips){
                    // Overshoot, then float back to a readable broken silhouette.
                    void Recoil(DependencyProperty key,double offset){
                        double start=(double)c.Move.GetValue(key);
                        c.Move.BeginAnimation(key,null);c.Move.SetValue(key,offset*1.55);
                        var keys=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                        keys.KeyFrames.Add(new LinearDoubleKeyFrame(start,KeyTime.FromTimeSpan(TimeSpan.Zero)));
                        keys.KeyFrames.Add(new EasingDoubleKeyFrame(offset*2.55,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(155)),new CubicEase{EasingMode=EasingMode.EaseOut}));
                        keys.KeyFrames.Add(new EasingDoubleKeyFrame(offset*1.55,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(480)),new SineEase{EasingMode=EasingMode.EaseInOut}));
                        Timeline.SetDesiredFrameRate(keys,Rate);
                        c.Move.BeginAnimation(key,keys);
                    }
                    Recoil(TranslateTransform.XProperty,c.X);
                    Recoil(TranslateTransform.YProperty,c.Y);
                }
            }
        }
        Spin();
    }
    // Shards and dust are live only for the last 640ms. No per-frame timer.
    internal void Dissolve(Action finished){
        if(phase==State.Leaving)return;
        if(phase==State.Idle || !IsVisible || !SystemParameters.ClientAreaAnimation){
            Reset();finished();return;
        }
        generation++;phase=State.Leaving;Spin();
        fragments.Visibility=Visibility.Visible;
        Ease(plate,OpacityProperty,0,0);
        Spread(6.5,525);
        Ease(rotor,OpacityProperty,0,420,null,80);
        dust.Visibility=Visibility.Visible;
        dust.Children.Clear();
        var random=new Random(413);
        for(int i=0;i<26;i++){
            double angle=i*2.39996,r=4+random.NextDouble()*14;
            double x=Math.Cos(angle),y=Math.Sin(angle);
            var motion=new TranslateTransform();
            double diam=1+random.NextDouble()*2.7;
            var piece=new Polygon{
                Points=new PointCollection{new(0,diam*.44),new(diam,0),new(diam*.45,diam)},
                Fill=i%7==0?paper:i%3==0?Brushes.WhiteSmoke:Brushes.Black,
                Opacity=.88,RenderTransform=motion
            };
            Canvas.SetLeft(piece,20+x*r);Canvas.SetTop(piece,20+y*r);
            dust.Children.Add(piece);
            Ease(motion,TranslateTransform.XProperty,(32-r)*x+5,610);
            Ease(motion,TranslateTransform.YProperty,(29-r)*y-5,585);
            Ease(piece,OpacityProperty,0,360,null,90+random.Next(0,185));
        }
        Ease(this,OpacityProperty,0,300,()=>{Reset();finished();},340);
    }
    internal void Reset(){
        generation++;phase=State.Idle;Spin();
        dust.Children.Clear();dust.Visibility=Visibility.Collapsed;
        Ease(this,OpacityProperty,0,0);
        Ease(rotor,OpacityProperty,1,0);
        Ease(plate,OpacityProperty,0,0);
        fragments.Visibility=Visibility.Hidden;
        sleeve.ImageSource=null;label.Fill=paper;
    }
}
