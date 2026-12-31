using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TideDock.Native;
using static TideDock.Space.OrbitPlan;

namespace TideDock.Space;

internal sealed partial class FolderOrbit {
    Side dock,lastDock,snap;
    (Side Edge,int Half)? clipKey;
    readonly System.Windows.Shapes.Path bridge=new();
    internal int Diameter=>2*(int)Math.Round(size*radius);
    internal int VisibleWidth=>dock is Side.Left or Side.Right?Diameter/2:Diameter;
    internal string Attached=>dock.ToString();
    internal int FirstFolder=>bankIndex;
    internal int FilePage=>pageIndex;
    internal string? OpenFolder=>active?.Id;
    int slideDirection;
    Point? swipeStart;
    int folderTicks,fileTicks;
    long folderTime,fileTime;

    // Two separate contours (annulus + centre handle) with a retraced line
    // between them. The native path has alternate fill and no stroke. This
    // leaves the space between handle and ring genuinely see-through.
    float[] Mask(int r,double inset){
        List<float> p=new(1700);
        void Loop(double a,double b,double rounding){
            int first=p.Count;
            foreach(var point in Band(a,b,Axis(dock),Sweep(dock),rounding*size-inset,inset)){
                p.Add((float)(r+point.X-C));p.Add((float)(r+point.Y-C));
            }
            p.Add(p[first]);p.Add(p[first+1]);
        }
        Loop(Hole(r)+inset,r-inset,EndRound);
        Loop(0,Core*size-inset,GripRound);
        return p.ToArray();
    }
    bool ApplyMask(int r){
        if(clipKey==(dock,r))return true;
        if(!disc.ClipFan(Mask(r,0),false,host.RingMaterial.Liquid?Mask(r,3*size):null))return false;
        clipKey=(dock,r);return true;
    }
    void HandleLayout(){
        bool half=dock!=Side.Free,vertical=dock is Side.Left or Side.Right;
        hub.Clip=half?Outline(Band(0,Core,Axis(dock),180,GripRound)
            .Select(p=>new Point(p.X-C+Core,p.Y-C+Core)).ToArray()):null;
        gripRim.Data=half?Outline(Band(0,Core,Axis(dock),180,GripRound)):null;
        face.Data=null;
        stage.Clip=half?new RectangleGeometry(new Rect(dock==Side.Left?C:0,dock==Side.Top?C:0,
            vertical?C:2*C,vertical?2*C:C)):null;
        stack.Orientation=!half||vertical?Orientation.Vertical:Orientation.Horizontal;
        stack.Margin=dock switch{
            Side.Left=>new(47,0,0,0),Side.Right=>new(0,0,47,0),
            Side.Top=>new(0,46,0,0),Side.Bottom=>new(0,0,0,46),_=>default
        };
        name.Visibility=half?Visibility.Collapsed:Visibility.Visible;
        sub.Margin=half?new(2,0,2,0):new(0,1,0,0);
        sub.MaxWidth=half?40:90;
    }
    void SwitchEdge(){
        host.Model.FullAtEdge=!host.Model.FullAtEdge;
        Fold();Settle();
    }
    void Settle(){
        if(!landOnRelease)StopMotion();
        int x=snap switch{Side.Left=>display.X,Side.Right=>display.Right-1,_=>centerX};
        int y=snap switch{Side.Top=>display.Top,Side.Bottom=>display.Bottom-1,_=>centerY};
        Place(display,x,y,false);
        host.SaveRingPoint(display,landing?landTo.X:x,landing?landTo.Y:y);
        if(!gpuActive)Tone();
        host.Save();
    }
    void Place(Desk screen,int x,int y,bool moving=false){
        bool different=screen.Scale!=display.Scale;
        display=screen;
        int pad=screen.Px(10),top=screen.Top+screen.Px(56),bottom=screen.Bottom-screen.Px(82);
        int side=Math.Max(1,(int)Math.Floor(Math.Min(screen.Width/2d-pad,(bottom-top)/2d)));
        side=Math.Min(side,(int)Math.Ceiling(C*Math.Min(screen.Width,screen.Bottom-screen.Top)*.23/Radius(5)));
        side=Math.Max(1,(int)Math.Round(side*host.Model.Look.RingScale/100d));
        if((int)Math.Round(size*C)!=side)clipKey=null;
        size=side/C;
        var distances=new[]{x-screen.X,y-screen.Top,screen.Right-1-x,screen.Bottom-1-y};
        int nearest=Array.IndexOf(distances,distances.Min());
        var proposed=(Side)(nearest+1);
        var targetRadius=Radius(signature==""?host.Model.Folders().Length:all.Length);
        // A radius-based latch used to require an entire half-ring of travel.
        // A small physical hysteresis now separates pull-out and reattachment.
        double threshold=host.Model.FullAtEdge?targetRadius*size*(proposed==snap?1.03:.87):
            screen.Px(proposed==snap?14:7);
        snap=distances[nearest]<=threshold?proposed:Side.Free;
        var nextSide=host.Model.FullAtEdge?Side.Free:snap;
        bool changed=nextSide!=dock;
        if(changed){
            StopMotion();Fold();dock=nextSide;HandleLayout();
            folderTicks=fileTicks=0;
        }
        // Only constrain the ring. The outer fan turns inwards as needed.
        int reach=(int)Math.Ceiling(Math.Max(targetRadius,(targetRadius+198)*.56)*size);
        static int Fit(int value,int lo,int hi)=>Math.Clamp(value,lo,Math.Max(lo,hi));
        int wantedX=dock switch{
            Side.Left=>screen.X,Side.Right=>screen.Right-1,
            _=>Fit(x,screen.X+reach+pad,screen.Right-reach-pad)
        };
        int wantedY=dock switch{
            Side.Top=>screen.Top,Side.Bottom=>screen.Bottom-1,
            _=>Fit(y,top+reach,bottom-reach)
        };
        if(moving&&drag&&dock==Side.Free&&!host.Model.FullAtEdge){
            centerX=Fit(x,screen.X,screen.Right-1);
            centerY=Fit(y,screen.Top,screen.Bottom-1);
        }else if(landOnRelease&&dock==Side.Free&&Motion&&(wantedX!=centerX||wantedY!=centerY)){
            BeginLanding(wantedX,wantedY);
        }else{centerX=wantedX;centerY=wantedY;}
        Position();
        if(different||signature=="")UpdateGlass();
        if(changed&&signature!=""){
            Rebuild();
        }
        if(IsVisible)Disc();
    }
    internal void AlignEdge(){
        Fold();Settle();
    }
    // Rotate the open fan by the smallest angle that keeps all four
    // extrema in the usable area. This lets the handle slide along an edge
    // instead of jumping back to the middle to accommodate an unopened fan.
    double LayoutFan(int index){
        var preferred=Mid(index,bank.Length,dock);
        var start=FanAngle(index,bank.Length,dock);
        var reach=(radius+199)*size;
        int top=display.Top+display.Px(56),bottom=display.Bottom-display.Px(82);
        double[] room=[display.Right-centerX,bottom-centerY,centerX-display.X,centerY-top];
        bool Fits(double heading){
            for(int k=0;k<4;k++){
                var delta=Math.Abs(Math.IEEERemainder(heading-90*k,360));
                var far=Math.Cos(Math.Max(0,delta-Span*.5)*Math.PI/180);
                if(far>0&&reach*far>room[k]+.01)return false;
            }
            return true;
        }
        var angle=start;
        for(int deg=0;deg<=180;deg++){
            if(Fits(start+deg)){angle=start+deg;break;}
            if(Fits(start-deg)){angle=start-deg;break;}
        }
        double offset=Math.IEEERemainder(angle-preferred,360);
        var gap=Math.Abs(offset)-Span/2;
        bridge.Data=gap>0?Outline(Band(radius-1,radius+23,preferred+Math.Sign(offset)*gap/2,gap+6)):null;
        bridge.Fill=hot;
        return angle;
    }
    void Slide(bool files,int step){
        if(dead||drag||landing||inDialog||inTransfer||step==0)return;
        if(files){if(active!=null)Turn(step);return;}
        if(all.Length<=Capacity(dock))return;
        StopMotion();
        bankIndex=(bankIndex+step+all.Length)%all.Length;
        slideDirection=step;
        Rebuild();
        slideDirection=0;
    }
    void Scroll(bool files,int delta){
        files&=host.Model.Look.SplitWheel;
        if(delta==0||drag||landing)return;
        ref int ticks=ref (files?ref fileTicks:ref folderTicks);
        ref long stamp=ref (files?ref fileTime:ref folderTime);
        long now=Environment.TickCount64;
        if(now-stamp>320||Math.Sign(ticks)!=Math.Sign(delta))ticks=0;
        ticks+=delta;stamp=now;
        if(Math.Abs(ticks)<120)return;
        int steps=Math.Clamp(-ticks/120,-3,3);
        ticks%=120;
        Slide(files,steps);
    }
    void WireSwipe(){
        PreviewMouseLeftButtonDown+=(_,e)=>{
            swipeStart=!drag&&fan.IsMouseOver&&e.OriginalSource==shell?e.GetPosition(stage):null;
        };
        PreviewMouseMove+=(_,e)=>{
            if(e.LeftButton!=MouseButtonState.Pressed||swipeStart is not {} start||drag)return;
            var d=e.GetPosition(stage)-start;
            var amount=Math.Abs(d.X)>Math.Abs(d.Y)?d.X:d.Y;
            if(Math.Abs(amount)<28)return;
            swipeStart=null;Slide(true,-Math.Sign(amount));e.Handled=true;
        };
        PreviewMouseLeftButtonUp+=(_,_)=>swipeStart=null;
    }
    internal void Refresh(SpaceItem target){
        if(!dead&&active==target&&!inTransfer)ReadFolder(true);
    }
}
