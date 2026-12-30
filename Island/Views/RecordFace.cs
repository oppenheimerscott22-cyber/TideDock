using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Media.Imaging;
using AI_Island.Services;
using System.Runtime.InteropServices;

namespace AI_Island.Views;

// WPF version of the five cuts of the wallpaper's 1254-unit pressing.
// Only the rotor is animated during playback. Idle pieces use frozen geometry.
internal sealed class RecordFace : Grid {
    readonly Grid rotor=new(){Width=40,Height=40,RenderTransformOrigin=new(.5,.5)};
    const double RestAngle=142; // same orientation as the original desktop reference
    readonly RotateTransform turn=new(RestAngle);
    readonly List<(TranslateTransform Move,double X,double Y)> chips=[];
    readonly ImageBrush sleeve=new(){Stretch=Stretch.UniformToFill};
    readonly Ellipse label=new(){Width=12.3,Height=12.3,Stroke=Brushes.Black,StrokeThickness=.7};
    static readonly Brush paper=Brushes.Gainsboro;
    readonly Border pressing=new(){Visibility=Visibility.Hidden};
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
    // One immutable source, shared by all cut pieces. The source includes the
    // label, cracks and loose chips; do not paint a second label over it at rest.
    static readonly BitmapImage original=LoadPressing();
    static BitmapImage LoadPressing(){
        using var stream=typeof(RecordFace).Assembly.GetManifestResourceStream("Tide.OriginalPressing.png")
            ??throw new InvalidOperationException("Missing vinyl art");
        var image=new BitmapImage();
        image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=stream;image.EndInit();image.Freeze();
        return image;
    }
    static readonly ImageBrush shard=OriginalBrush();
    static readonly ImageBrush blankLabel=OriginalBrush(true);
    static ImageBrush OriginalBrush(bool labelOnly=false){
        var b=new ImageBrush(original){Stretch=Stretch.Fill};
        if(labelOnly)b.Viewbox=new Rect(.342,.352,.289,.289);
        b.Freeze();return b;
    }
    static Brush Joined(){
        // Pair two intact arcs from the original, about the spindle, to close
        // the gaps. Retain the actual grooves rather than a replacement gradient.
        var g=new DrawingGroup();
        using(var d=g.Open()){
            var middle=new Point(20,20);
            d.DrawEllipse(Brushes.Black,null,middle,19.4,19.4);
            d.PushClip(new EllipseGeometry(middle,19.6,19.6));
            foreach(double side in new[]{1d,-1d}){
                d.PushTransform(new ScaleTransform(side,1,20,20));
                d.PushClip(new RectangleGeometry(new Rect(0,0,20.05,40)));
                d.PushTransform(new RotateTransform(-19,20,20));
                d.DrawImage(original,new Rect(-.12,-.55,41.3,41.3));
                d.Pop();d.Pop();d.Pop();
            }
            d.Pop();
            d.DrawEllipse(null,new Pen(new SolidColorBrush(Color.FromArgb(136,177,180,188)),.28),middle,19.6,19.6);
        }
        var b=new DrawingBrush(g);b.Freeze();return b;
    }
    static readonly Brush wax=Joined();
    internal RecordFace(){
        Width=Height=40;Background=Brushes.Transparent;
        IsHitTestVisible=false;
        rotor.RenderTransform=turn;Children.Add(rotor);
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        plate.Background=wax;
        // Cache just the assembled disc. Rotation does not resample the 1254px
        // source on every display refresh; changing the cover invalidates it.
        plate.CacheMode=new BitmapCache(4);
        for(int i=0;i<cuts.Length;i++){
            var clip=Geometry.Parse("M"+cuts[i]+" Z").Clone();
            clip.Transform=new ScaleTransform(40d/1254,40d/1254);clip.Freeze();
            var move=new TranslateTransform();
            chips.Add((move,offsets[i].X,offsets[i].Y));
            fragments.Children.Add(new Border{Background=shard,Clip=clip,RenderTransform=move});
        }
        pressing.Background=shard;
        fragments.RenderTransform=pressing.RenderTransform=new TranslateTransform(.51,.096);
        rotor.Children.Add(pressing);
        rotor.Children.Add(fragments);
        rotor.Children.Add(plate);
        plate.Children.Add(label);
        plate.Children.Add(new Ellipse{Width=1.55,Height=1.55,Fill=Brushes.Black,Stroke=Brushes.White,StrokeThickness=.16});
        IsVisibleChanged+=(_,_)=>Spin();
        Children.Add(dust);
        RenderTransform=size;RenderTransformOrigin=new(.5,.5);
        fragments.Visibility=Visibility.Hidden;
        Opacity=0;
    }
    internal void RefreshRate(){
        int next=ReadRate();
        if(Rate==next)return;
        Rate=next; // Display telemetry only; do not restart a running rotation.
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
        // Follow the compositor directly. A second clock quantised to the
        // nominal refresh rate repeats angles when presentation jitter crosses
        // the boundary, even on a display running at that same rate.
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
        label.Fill=song.Cover==null?blankLabel:sleeve;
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
        pressing.Visibility=Visibility.Hidden;
        fragments.Visibility=Visibility.Visible;
        if(song.Playing){
            Spread(0,ms);
            Ease(plate,OpacityProperty,1,ms,()=>fragments.Visibility=Visibility.Hidden);
        }else{
            Spin();
            // Stop at the supplied orientation via the shorter arc. The complete
            // uncut PNG replaces moving clips at rest to avoid subpixel seams.
            double angle=turn.Angle;
            turn.BeginAnimation(RotateTransform.AngleProperty,null);
            turn.Angle=angle;
            Ease(turn,RotateTransform.AngleProperty,angle+Math.IEEERemainder(RestAngle-angle,360),ms);
            Ease(plate,OpacityProperty,0,ms/2);
            Spread(.88,ms/3);
            Ease(fragments,OpacityProperty,1,ms/3,()=>{
                Spread(0,ms*2/3);
                Ease(fragments,OpacityProperty,1,ms*2/3,()=>{
                    pressing.Visibility=Visibility.Visible;
                    fragments.Visibility=Visibility.Hidden;
                });
            });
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
        pressing.Visibility=Visibility.Hidden;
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
        pressing.Visibility=Visibility.Hidden;
        turn.BeginAnimation(RotateTransform.AngleProperty,null);turn.Angle=RestAngle;
        sleeve.ImageSource=null;label.Fill=paper;
    }
}
