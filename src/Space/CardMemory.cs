using TideDock.Native;

namespace TideDock.Space;

internal sealed record RingPin(string Combination,string Screen,double U,double V);

// Save the expanded card, never the animated frame or the 52-DIP collapsed bar.
// U and V are fractions of the available travel, not of the virtual desktop.
internal sealed record CardPose(string Screen,string Scene,double W,double H,double U,double V) {
    public string Combination {get;init;}="";
    internal static CardPose Capture(string screen,string scene,Desk d,SpaceRect box){
        var b=SpaceHost.Clamp(d,box);
        var range=SpaceHost.Room(d);
        static double Fraction(int distance,int travel)=>travel<=0?0:Math.Clamp(distance/(double)travel,0,1);
        return new(screen,scene,b.W/d.Scale,b.H/d.Scale,
            Fraction(b.X-range.X,range.W-b.W),Fraction(b.Y-range.Y,range.H-b.H));
    }
    internal SpaceRect Project(Desk d){
        var range=SpaceHost.Room(d);
        var b=SpaceHost.Clamp(d,new(range.X,range.Y,d.Px(W),d.Px(H)));
        return b with{X=range.X+(int)Math.Round(U*(range.W-b.W)),Y=range.Y+(int)Math.Round(V*(range.H-b.H))};
    }
}

internal sealed partial class SpaceHost {
    Dictionary<nint,string> hardware=new();
    string PanelKey(Desk d)=>hardware.GetValueOrDefault(d.Monitor)??$"fallback:{d.X}:{d.Top}:{d.Width}:{d.Bottom-d.Top}";
    // A+B, C alone and D alone must not share a "single monitor" bucket.
    // DPI, desktop origin and the primary flag are not physical identities.
    string Combination=>string.Join("+",screens.Select(PanelKey).Order(StringComparer.Ordinal));
    internal void SaveRingPoint(Desk d,int x,int y){
        var combo=Combination;
        var panel=PanelKey(d);
        Model.RingPins.RemoveAll(p=>p.Combination==combo&&p.Screen==panel);
        Model.RingPins.Insert(0,new(combo,panel,Math.Clamp((x-d.X)/(double)Math.Max(1,d.Width-1),0,1),
            Math.Clamp((y-d.Top)/(double)Math.Max(1,d.Bottom-d.Top-1),0,1)));
        if(Model.RingPins.Count>32)Model.RingPins.RemoveRange(32,Model.RingPins.Count-32);
        Model.RingCenters[DisplayKey]=new(x,y,0,0);
        if(Model.RingCenters.Count>32)Model.RingCenters.Remove(Model.RingCenters.Keys.First(k=>k!=DisplayKey));
    }
    internal (Desk Screen,int X,int Y) RingPoint(){
        var combo=Combination;
        foreach(var p in Model.RingPins.OrderByDescending(p=>p.Combination==combo))
            foreach(var d in screens)if(PanelKey(d)==p.Screen)
                return (d,d.X+(int)Math.Round(p.U*(d.Width-1)),d.Top+(int)Math.Round(p.V*(d.Bottom-d.Top-1)));
        if(Model.RingCenters.TryGetValue(DisplayKey,out var old))return (At(old.X,old.Y),old.X,old.Y);
        return (Primary,Primary.X,(Primary.Bottom+Primary.Top)/2);
    }
    CardPose? SelectedPose(SpaceGroup g){
        var key=Combination;
        return g.Poses.FirstOrDefault(p=>p.Scene==Model.Mode&&p.Combination==key);
    }
    internal static SpaceRect Room(Desk d){
        int pad=d.Px(12),top=d.Top+d.Px(58),bottom=d.Bottom-d.Px(84);
        return new(d.X+pad,top,Math.Max(1,d.Width-2*pad),Math.Max(1,bottom-top));
    }
    internal void Remember(SpaceGroup g,SpaceRect box,Desk d){
        var pose=CardPose.Capture(PanelKey(d),Model.Mode,d,box) with {Combination=Combination};
        g.Place(LayoutKey,Clamp(d,box));
        g.Poses.RemoveAll(p=>p.Scene==pose.Scene&&p.Screen==pose.Screen&&p.Combination==pose.Combination);
        g.Poses.Insert(0,pose);
        if(g.Poses.Count>48)g.Poses.RemoveRange(48,g.Poses.Count-48);
        Save();
    }
    CardPose? OnScreen(SpaceGroup? g,Desk d){
        var key=Combination;
        var id=PanelKey(d);
        return g?.Poses.Where(p=>p.Scene==Model.Mode&&p.Screen==id)
            .OrderByDescending(p=>p.Combination==key).FirstOrDefault();
    }
    SpaceRect? Projected(SpaceGroup g){
        foreach(var pose in g.Poses){
            if(pose.Scene!=Model.Mode)continue;
            foreach(var d in screens)if(PanelKey(d)==pose.Screen)return pose.Project(d);
        }
        // First visit to an unrelated screen: leave room for the other
        // folders. Never apply this initial cap to a user's saved size.
        if(g.Poses.FirstOrDefault(p=>p.Scene==Model.Mode) is not {} prior)return null;
        var room=Room(Primary);
        var w=room.W/Primary.Scale;
        var h=room.H/Primary.Scale;
        return (prior with{W=Math.Min(prior.W,w*(w>=h?.47:.86)),H=Math.Min(prior.H,h*(w>=h?.74:.46))}).Project(Primary);
    }
    internal SpaceRect DragTo(SpaceGroup? g,SpaceRect start,Desk source,Desk target,int x,int y,int grabX,int grabY){
        if(source.Monitor==target.Monitor&&source.Scale==target.Scale)
            return Clamp(target,start with{X=x-grabX,Y=y-grabY});
        var desired=OnScreen(g,target)?.Project(target)??Clamp(target,new(target.X,target.Top,
            target.Px(start.W/source.Scale),target.Px(start.H/source.Scale)));
        return Clamp(target,desired with{
            X=x-(int)Math.Round(grabX*(double)desired.W/Math.Max(1,start.W)),
            Y=y-target.Px(grabY/source.Scale)
        });
    }
    internal bool MultiScreen=>screens.Length>1;
    internal void NextScreen(SpaceGroup group){
        if(!MultiScreen||group.Locked||!Cards.TryGetValue(group,out var win))return;
        var from=win.Display;
        var next=screens[(Array.IndexOf(screens,from)+1)%screens.Length];
        var pose=OnScreen(group,next)??CardPose.Capture("",Model.Mode,from,win.Box);
        var box=pose.Project(next);
        win.Position(box,next);
        Remember(group,box,next);
        win.Raise();
    }
}
