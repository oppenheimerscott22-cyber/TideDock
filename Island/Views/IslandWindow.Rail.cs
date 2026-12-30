using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class IslandWindow {
    // All distances are DIPs. The pitch includes the 12 DIP liquid seam.
    internal readonly record struct RailPlan(double Main,int Wide,double Pitch,int Dots,double DotPitch) {
        internal double Width=>Main+Wide*Pitch+Dots*DotPitch;
    }
    internal static RailPlan FitRail(double work,bool record,int count){
        var (limit,core,capacity)=RailSize(work,record);
        if(count<=0)return new(Math.Min(360,core),0,0,0,0);
        double main=core/2-14;
        if(count<=capacity){
            double pitch=Math.Min(core/2+14,Math.Floor((limit-main)/count));
            return new(main,count,pitch,0,0);
        }
        double minMain=Math.Min(main,Math.Clamp(limit*.23,92,210));
        double minPitch=Math.Min(206,Math.Max(60,limit-minMain-68));
        // Shed margins before taking a full-size slot away. On very small
        // portrait screens the last circle pages through the remaining dots.
        int wide=capacity;
        while(wide>1 && minMain+wide*minPitch+(count-wide)*34>limit)wide--;
        int dots=Math.Min(count-wide,Math.Max(1,(int)Math.Floor((limit-minMain-wide*minPitch)/34)));
        double step=Math.Clamp(Math.Floor((limit-minMain-wide*minPitch)/dots),1,48);
        main=Math.Min(main,limit-step*dots-minPitch*wide);
        double full=Math.Min(314,Math.Floor((limit-main-step*dots)/wide));
        return new(main,wide,full,dots,step);
    }

    const string MoreKey=":rail-more:";
    sealed class Lobe(string id,ContentControl cell){
        internal readonly string Id=id;
        internal readonly ContentControl Cell=cell;
        internal bool Dot,Gone;
        internal Body From,To,Current;
    }
    readonly record struct Body(double X,double W){
        internal double End=>X+W;
        internal double Center=>X+W*.5;
        internal Body Mix(Body other,double t)=>new(X+(other.X-X)*t,Math.Max(0,W+(other.W-W)*t));
    }
    readonly Dictionary<string,Lobe> _lobes=new();
    readonly List<string> _order=new();
    readonly HashSet<string> _expanded=new();
    RailPlan _plan;
    double _mainDraw=360,_mainStart=360;
    int _dotOffset,_overflow;
    bool _reflow;
    Lobe? _drag;
    string[]? _beforeDrag;
    double _grab,_finger;
    static bool IsDot(ContentControl c)=>c.Tag is Lobe{Dot:true};
    static string IdOf(Caption x)=>x.App switch {
        "潮汐互联"=>"link:"+x.Thread.ToString("N"),
        "媒体" or "其他播放器" when x.Song!=null=>"player:"+IslandMedia.Key(x.Song.Source),
        _=>x.App
    };
    // A manual order survives a restart. Never persist thread IDs, filenames,
    // track titles, tokens, or notification content. Phone tasks share one rank.
    static string RankOf(string id)=>id.StartsWith("link:",StringComparison.Ordinal)?"link":id;
    static string OrderFile=>System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","rail-order.v1.json");
    static List<string> LoadRanks(){
        try{
            if(File.Exists(OrderFile) && new FileInfo(OrderFile).Length<32768)
                return (System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(OrderFile))??[])
                    .Where(s=>!string.IsNullOrEmpty(s)).Distinct().Take(100).ToList();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){}
        return [];
    }
    readonly List<string> _ranks=LoadRanks();
    void RememberOrder(){
        var active=_order.Where(k=>k!=ShelfApp).Select(RankOf).Distinct().ToList();
        var merged=_ranks.ToList();
        foreach(string key in active)if(!merged.Contains(key))merged.Add(key);
        int j=0;
        for(int i=0;i<merged.Count;i++)if(active.Contains(merged[i]))merged[i]=active[j++];
        _ranks.Clear();_ranks.AddRange(merged.Take(100));
        try{
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(OrderFile)!);
            File.WriteAllText(OrderFile+".tmp",System.Text.Json.JsonSerializer.Serialize(_ranks));
            File.Move(OrderFile+".tmp",OrderFile,true);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Debug.WriteLine(ex.Message);}
    }
    void Reconcile(IEnumerable<string> keys,int wide){
        var live=keys.ToHashSet();
        if(_order.RemoveAll(k=>!live.Contains(k))!=0)_dotOffset=0;
        _expanded.IntersectWith(live);
        foreach(string key in keys){
            if(_order.Contains(key))continue;
            int rank=_ranks.IndexOf(RankOf(key));
            int at=rank<0?-1:_order.FindIndex(k=>k!=ShelfApp && _ranks.IndexOf(RankOf(k))>rank);
            _order.Insert(at<0?_order.Count:at,key);
        }
        // Live drop target, not a saved app rank. Reserve the first full slot
        // before pruning overflow, including when a previous order put it last.
        if(live.Contains(ShelfApp)){
            if(_order[0]!=ShelfApp){_order.Remove(ShelfApp);_order.Insert(0,ShelfApp);}
            _expanded.Add(ShelfApp);
        }
        foreach(string key in _order.Where(_expanded.Contains).Skip(wide).ToArray())_expanded.Remove(key);
        foreach(string key in _order){
            if(_expanded.Count>=wide)break;
            _expanded.Add(key);
        }
    }
    bool Promote(string key){
        int i=_order.IndexOf(key);
        if(i<0 || _expanded.Contains(key))return false;
        // Swap sizes, not identities. The opposite end makes room, so the
        // intervening capsules drift as one row and keep their relative order.
        string? far=_order.Where(k=>k!=ShelfApp && _expanded.Contains(k)).MaxBy(x=>Math.Abs(i-_order.IndexOf(x)));
        if(far==null)return false;
        _expanded.Remove(far);_expanded.Add(key);
        return true;
    }
    bool CanExpand(Lobe part)=>part.Id==MoreKey || _plan.Wide>1 || !_expanded.Contains(ShelfApp);
    void ActivateDot(Lobe part){
        if(part.Id==MoreKey)PageDots(1);
        else if(Promote(part.Id))RefreshFlow();
    }
    void PageDots(int step){
        if(_overflow<1)return;
        int n=_order.Count-_expanded.Count;
        _dotOffset=(_dotOffset+step*Math.Max(1,_plan.Dots-1)+n)%n;
        RefreshFlow();
    }
    void BindLobe(Lobe part,Caption label,bool dot){
        var c=part.Cell;
        if(Equals(c.Content,label) && dot==part.Dot && !part.Gone)return;
        part.Dot=dot;part.Gone=false;
        c.ContentTemplate=(DataTemplate)AgentRail.FindResource(dot?"RailDot":label.Media!=null?"MusicCell":"AgentCell");
        c.Content=label;
        c.Cursor=Cursors.Hand;
        c.ToolTip=dot ? (part.Id==MoreKey?"更多胶囊 · 点击翻页":label.Tag+"\n"+label.Summary+(CanExpand(part)?"  ·  点击展开":"  ·  点击打开"))
            : label.Media!=null || IsFileCell(label)?null:"打开 "+label.App+(IsResult(c)?"  ·  右键收起":
                    "\n"+label.Summary+"  ·  "+label.Rate+(label.Status==""?"":"\n"+label.Status)+"  ·  右键查看详情");
        ToolTipService.SetInitialShowDelay(c,dot?160:500);
        AutomationProperties.SetName(c,(dot?"展开 ":"")+label.Tag+" "+label.Summary+" "+label.Rate);
        c.IsHitTestVisible=true;
        if(dot || label.App!="媒体")LyricConductor.LeaveMusic(c);
        if(!dot && c.IsMouseOver && _drag==null && !_landing && !_sending && !c.IsMouseCaptured){
            if(label.App=="抖音")OpenVideo(c);
            else if(label.App=="媒体" && label.Song!=null)LyricConductor.EnterMusic(c);
        }
    }

    void UpdateRail(List<Caption> items,double work){
        var byId=new Dictionary<string,Caption>();
        foreach(var item in items)byId.TryAdd(IdOf(item),item);
        var plan=FitRail(work,_recordEnabled,byId.Count);
        Reconcile(byId.Keys,plan.Wide);
        _overflow=byId.Count-plan.Wide-plan.Dots;
        var visible=_order.ToList();
        if(_overflow>0){
            var dots=_order.Where(k=>!_expanded.Contains(k)).ToArray();
            var slice=dots.Concat(dots).Skip(_dotOffset%dots.Length).Take(plan.Dots-1).ToHashSet();
            visible.RemoveAll(k=>!_expanded.Contains(k) && !slice.Contains(k));
            visible.Add(MoreKey);
            byId[MoreKey]=new(MoreKey,"更多胶囊","点击换一组","","+",Guid.Empty);
        }else _dotOffset=0;

        bool changed=plan!=_plan || _cells.Count!=visible.Count;
        _plan=plan;
        var next=new List<ContentControl>(visible.Count);
        foreach(string key in visible){
            if(!_lobes.TryGetValue(key,out var part)){
                var c=MakeCell();
                part=new(key,c);c.Tag=part;_lobes.Add(key,part);
            }
            bool dot=!_expanded.Contains(key);
            changed|=part.Dot!=dot || part.Gone || next.Count>=_cells.Count || _cells[next.Count]!=part.Cell;
            BindLobe(part,byId[key],dot);
            next.Add(part.Cell);
        }
        foreach(var part in _lobes.Values){
            if(part.Gone || next.Contains(part.Cell))continue;
            part.Gone=true;part.Cell.IsHitTestVisible=false;LyricConductor.LeaveMusic(part.Cell);
            if(part.Cell==_fileAnchor){_fileHover.Stop();_drawer?.Close();}
        }
        _cells.Clear();_cells.AddRange(next);
        if(_video is {Playing:true} && _cells.FirstOrDefault(IsVideoCell) is {} videoCell)OpenVideo(videoCell);
        else if(!_cells.Any(IsVideoCell))_videoDrawer?.Close();
        if(!changed)return;
        _count=next.Count;
        _split=_count!=0;
        var (limit,core,_)=RailSize(work,_recordEnabled);
        _coreWidth=Math.Min(core,_split?plan.Width:core);
        _pitch=plan.Pitch;
        _span=Math.Clamp(_span,0,Math.Max(0,limit-_coreWidth));
        _goalSpan=_split?Math.Max(0,plan.Width-_coreWidth):0;
        SetHostWidth(_coreWidth+Math.Max(_goalSpan,_span));
        BeginReflow();
    }

    void BeginReflow(){
        double next=_plan.Main+12;
        foreach(var cell in _cells){
            var part=(Lobe)cell.Tag;
            double pitch=part.Dot?_plan.DotPitch:_plan.Pitch;
            part.To=new(next,Math.Max(1,pitch-12));
            if(part.Current.W==0)part.Current=new(Math.Min(next,Card.Width),0);
            next+=pitch;
        }
        foreach(var part in _lobes.Values){
            if(part.Gone)part.To=new(Math.Min(part.Current.Center,_plan.Width),0);
            part.From=part.Current;
        }
        _mainStart=_mainDraw;
        _startSpan=_span;
        _morph=0;
        _reflow=_phase>=1 && _split;
        if(!SystemParameters.ClientAreaAnimation || !IsVisible){
            _phase=_split?1:0;_span=_goalSpan;_morph=1;
            DrawSplit(_phase);EndMorph();
            return;
        }
        _frame=Stopwatch.GetTimestamp();
        ListenFlow(true);
    }

    void RetireLobes(){
        foreach(var part in _lobes.Values.Where(s=>s.Gone).ToArray()){
            AgentRail.Children.Remove(part.Cell);
            part.Cell.Content=null;part.Cell.Tag=null;
            _lobes.Remove(part.Id);
        }
    }

    void PullCell(ContentControl cell,Point origin,double x){
        if(cell.Tag is not Lobe part || part.Gone || part.Id is MoreKey or ShelfApp || _cells.Count<2 ||
           AdjustingPosition || _landing || _sending || _phase<1)return;
        if(_drag==null){
            _drag=part;_beforeDrag=_order.ToArray();
            _grab=Math.Clamp(origin.X-part.Current.X,0,part.Current.W);
            Panel.SetZIndex(cell,3);cell.Cursor=Cursors.SizeWE;
            ToolTipService.SetIsEnabled(cell,false);
            _fileHover.Stop();_drawer?.Close();
            LyricConductor.LeaveMusic(cell);
        }
        if(_drag!=part)return;
        _finger=x;
        int from=_cells.IndexOf(cell),to=from;
        double delta=x-_grab-part.To.X;
        int direction=delta>0?1:-1;
        double distance=Math.Abs(delta);
        while(to+direction>=0 && to+direction<_cells.Count){
            var neighbor=(Lobe)_cells[to+direction].Tag;
            if(neighbor.Id is MoreKey or ShelfApp || distance<(neighbor.To.W+12)*.5+3)break;
            distance-=neighbor.To.W+12;to+=direction;
        }
        if(to!=from){
            var target=(Lobe)_cells[to].Tag;
            int destination=_order.IndexOf(target.Id);
            _order.Remove(part.Id);_order.Insert(destination,part.Id);
            _cells.RemoveAt(from);_cells.Insert(to,cell);
            BeginReflow();
        }
        // Coalesce high-polling-rate mice into a single composition frame.
        if(_morph>=1 && IsVisible){
            ListenFlow(true);
        }else if(_morph>=1)DrawSplit(1);
    }
    void DropCell(bool commit){
        if(_drag is not {} part)return;
        _drag=null;
        Panel.SetZIndex(part.Cell,0);part.Cell.Cursor=Cursors.Hand;
        ToolTipService.SetIsEnabled(part.Cell,true);
        if(!commit && _beforeDrag!=null){
            _order.Clear();_order.AddRange(_beforeDrag);
        }else if(commit && _beforeDrag!=null && !_order.SequenceEqual(_beforeDrag))RememberOrder();
        _beforeDrag=null;
        if(_glassClosed)return;
        BeginReflow();
        RefreshFlow();
    }

    // One shared glass sample. Only its silhouette and the existing rim change.
    // The monotone width interpolation keeps small dots clickable during swaps.
    readonly List<(Body Box,double Travel)> _silhouettes=new();
    static double Smooth(double t){t=Math.Clamp(t,0,1);return t*t*(3-2*t);}
    void DrawLiquid(double width){
        double t=_morph;
        double k=_reflow?1-Math.Pow(1-t,3)*Math.Cos(t*3.3):Smooth(t);
        double pulse=t>=1?0:Math.Sin(Math.PI*t);
        _mainDraw=Math.Clamp(_mainStart+(_plan.Main-_mainStart)*k,44,width);
        FitFileCue();
        _mainOffset=(_mainDraw-width)*.5;
        if(InboxChip.Visibility==Visibility.Visible)FitInbox();
        else{
            var textInset=new Thickness(76,0,width-_mainDraw+15,0);
            if(TxtCenter.Margin!=textInset)TxtCenter.Margin=textInset;
        }
        var laneInset=new Thickness(14,0,14+width-_mainDraw,3);
        if(FlowLane.Margin!=laneInset)FlowLane.Margin=laneInset;
        _silhouettes.Clear();_silhouettes.Add((new(0,_mainDraw),Math.Abs(_plan.Main-_mainStart)));
        Body moving=default;
        if(_drag!=null){
            var slot=_drag.From.Mix(_drag.To,k);
            double stop=_lobes.TryGetValue(ShelfApp,out var pinned) && !pinned.Gone?pinned.To.End:_mainDraw;
            moving=new(Math.Clamp(_finger-_grab,Math.Min(stop+1,width-slot.W),width-slot.W),slot.W);
        }
        foreach(var part in _lobes.Values){
            var cell=part.Cell;
            var b=part==_drag?moving:part.From.Mix(part.To,k);
            double left=Math.Clamp(b.X,0,width);
            b=new(left,Math.Min(b.W,width-left));
            part.Current=b;
            if(b.W<1){cell.Visibility=Visibility.Collapsed;continue;}
            double travel=Math.Max(Math.Abs(part.From.X-part.To.X),Math.Abs(part.From.End-part.To.End));
            _silhouettes.Add((b,travel));
            if(cell.Visibility!=Visibility.Visible)cell.Visibility=Visibility.Visible;
            if(Canvas.GetLeft(cell)!=b.X)Canvas.SetLeft(cell,b.X);
            if(cell.Width!=b.W)cell.Width=b.W;
            double alpha=part.Dot?Smooth((b.W-4)/16):Smooth((b.W-122)/58);
            if(part.Gone)alpha*=1-Smooth(t*2);
            if(part!=_drag && _drag!=null){
                double overlap=Math.Min(b.End,moving.End)-Math.Max(b.X,moving.X);
                alpha*=1-.92*Smooth(overlap/Math.Min(44,b.W));
            }
            if(cell.Opacity!=alpha)cell.Opacity=alpha;
        }
        _silhouettes.Sort(static(a,b)=>a.Box.Center.CompareTo(b.Box.Center));
        var clip=new StreamGeometry{FillRule=FillRule.Nonzero};
        var rim=new StreamGeometry();
        using(var g=clip.Open())
        using(var edge=rim.Open()){
            for(int i=0;i<_silhouettes.Count;i++){
                var (b,travel)=_silhouettes[i];
                double r=Math.Min(22,b.W*.5);
                var size=new Size(r,r);
                double y=22-r,bot=22+r;
                // Each body winds clockwise. Intersecting lobes never punch a hole.
                g.BeginFigure(new(b.X+r,y),true,true);
                g.LineTo(new(b.End-r,y),true,false);
                g.ArcTo(new(b.End-r,bot),size,0,false,SweepDirection.Clockwise,true,false);
                g.LineTo(new(b.X+r,bot),true,false);
                g.ArcTo(new(b.X+r,y),size,0,false,SweepDirection.Clockwise,true,false);
                if(i>0){
                    edge.BeginFigure(new(b.X+r,bot),false,false);
                    edge.ArcTo(new(b.X+r,y),size,0,false,SweepDirection.Clockwise,true,false);
                }
                if(i+1<_silhouettes.Count || r<22){
                    edge.BeginFigure(new(b.End-r,y),false,false);
                    edge.ArcTo(new(b.End-r,bot),size,0,false,SweepDirection.Clockwise,true,false);
                }
                if(i==0)continue;
                var (prev,previousTravel)=_silhouettes[i-1];
                double gap=b.X-prev.End;
                if(gap>=17 || gap<=-18)continue;
                double contact=Smooth((12-gap)/12);
                double response=Smooth(Math.Max(travel,previousTravel)/36);
                double pull=Math.Max(contact,response*pulse*Smooth((17-gap)/5));
                if(pull<=.01)continue;
                Bridge(g,edge,prev,b,pull);
            }
        }
        clip.Freeze();rim.Freeze();
        Card.Child.Clip=clip;InnerRim.Data=rim;
    }
    // Two tangent shoulders, a narrowing liquid waist, then a clean break.
    static void Bridge(StreamGeometryContext g,StreamGeometryContext edge,Body left,Body right,double pull){
        double r=Math.Min(22,Math.Min(left.W,right.W)*.5);
        if(r<3)return;
        double a=left.End-.48*r,b=right.X+.48*r;
        if(b-a<1)return;
        double h=.84*r*pull,waist=h*.54*pull;
        double mid=(a+b)*.5,d=(b-a)*.21;
        g.BeginFigure(new(a,22-h),true,true);
        void Side(StreamGeometryContext ctx,double x,double y,double step){
            ctx.BezierTo(new(x,22-y*.46),new(mid-step,22-Math.CopySign(waist,y)),new(mid,22-Math.CopySign(waist,y)),true,false);
            ctx.BezierTo(new(mid+step,22-Math.CopySign(waist,y)),new(2*mid-x,22-y*.46),new(2*mid-x,22-y),true,false);
        }
        Side(g,a,h,d);g.LineTo(new(b,22+h),true,false);Side(g,b,-h,-d);
        edge.BeginFigure(new(a,22-h),false,false);Side(edge,a,h,d);
    }
}
