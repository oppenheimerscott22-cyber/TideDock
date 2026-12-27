using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AI_Island.Services;
using AI_Island.Native;

namespace AI_Island.Views;

public partial class IslandWindow
{
    CancellationTokenSource _flowStop = new();
    readonly DispatcherTimer _flowTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly Queue<IslandResult> _waiting = new();
    IslandResult? _shown;
    Guid[] _working = [];
    AgentSample[] _rates = [], _other = [];
    readonly DispatcherTimer _rateExpiry = new();
    readonly List<ContentControl> _cells = new();
    sealed record Caption(string App,string Tag,string Summary,string Rate,string Mark,Guid Thread,MediaCard? Song=null);
    MediaCard? _song;
    readonly DispatcherTimer _foldMusic=new(){Interval=TimeSpan.FromSeconds(3)};
    internal void SetMusic(MediaCard? song){
        LyricConductor.TrackChanged();
        _foldMusic.Stop();
        if(song is {Playing:false}){
            if(_song==null || _song.Source!=song.Source)song=null;
            else _foldMusic.Start();
        }
        if(_song==song)return;
        _song=song;
        RefreshFlow();
    }
    void WaveLoaded(object sender,RoutedEventArgs e){
        var bar=(Border)sender;
        if(bar.RenderTransform is ScaleTransform)return;
        var s=new ScaleTransform(1,1);
        bar.RenderTransformOrigin=new Point(.5,.5);bar.RenderTransform=s;
        void Sync(){
            bool play=bar.IsVisible && SystemParameters.ClientAreaAnimation && bar.DataContext is Caption{Song.Playing:true};
            s.BeginAnimation(ScaleTransform.ScaleYProperty,play?new DoubleAnimation(.34,1.1,
                TimeSpan.FromMilliseconds(150+bar.Height*7)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever}:null);
            s.ScaleY=bar.DataContext is Caption{Song.Playing:false}?.24:1;
        }
        bar.IsVisibleChanged+=(_,_)=>Sync();bar.DataContextChanged+=(_,_)=>Sync();Sync();
    }
    long _until, _noticeUntil;
    bool _tracking, _split, _cycling;
    double _phase, _span, _startSpan, _goalSpan, _morph=1, _pitch=314;
    long _frame, _rotateAt;
    int _round, _count;
    bool IsResult(ContentControl c)=>c.Content is Caption {App:"Codex"} && _shown!=null;

    internal void SetAgentFeed(bool enabled){
        if(_tracking==enabled)return;
        _tracking=enabled;
        if(!enabled){
            _working=[];_other=[];_rates=[];
            _shown=null;_waiting.Clear();_rateExpiry.Stop();RefreshFlow();
            _flowStop.Cancel();return;
        }
        if(_flowStop.IsCancellationRequested)_flowStop=new();
        var token=_flowStop.Token;
        _=Task.Run(()=>new IslandTaskFeed().Watch(state=>{
            if(!token.IsCancellationRequested)Dispatcher.InvokeAsync(()=>{
                if(!token.IsCancellationRequested)ApplyActivity(state);
            });
        },token),token);
        var feed=new AgentActivityFeed();
        _=Task.Run(()=>feed.Listen(token),token);
        _=Task.Run(()=>feed.Watch(data=>{
            if(!token.IsCancellationRequested)Dispatcher.InvokeAsync(()=>{
                if(!token.IsCancellationRequested){
                    _other=data;RefreshFlow();
                    SuiteLink.Publish(_working.Length>0,false,_other);
                }
            });
        },token),token);
    }
    void SetupFlow()
    {
        _foldMusic.Tick+=(_,_)=>SetMusic(null);
        SetupRecord();
        _rateExpiry.Tick += (_,_)=>RefreshFlow();
        void SyncSweep()
        {
            FlowShift.BeginAnimation(TranslateTransform.XProperty,
                FlowLane.IsVisible && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(0,1,TimeSpan.FromSeconds(1.85)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }
        FlowLane.IsVisibleChanged += (_,_) => SyncSweep();
        Loaded += (_,_) => SetAgentFeed(SuiteLink.Agents);
        Closed += (_,_) => {
            _foldMusic.Stop();IslandMedia.ChangedSong=null;
            _flowStop.Cancel();
            _rateExpiry.Stop();
            FlowShift.BeginAnimation(TranslateTransform.XProperty,null);
            _flowTimer.Stop();
            CompositionTarget.Rendering -= FlowFrame;
        };
        AgentRail.MouseWheel+=(_,e)=>{
            if(!_cycling)return;
            _round=(_round+(e.Delta<0?1:-1)+120000)%120000;
            _rotateAt=Environment.TickCount64+5000;
            RefreshFlow();e.Handled=true;
        };
        _flowTimer.Tick += (_,_) => {
            long now = Environment.TickCount64;
            if (_shown != null && _cells.Any(c=>c.IsMouseOver && IsResult(c))) _until = Math.Max(_until, now+1300);
            if (_shown != null && now >= _until) NextResult();
            if (_noticeUntil != 0 && now >= _noticeUntil) { _noticeUntil = 0; RefreshFlow(); }
            if (_shown == null && _noticeUntil == 0) _flowTimer.Stop();
        };
    }

    ContentControl MakeCell()
    {
        var c=new ContentControl{ContentTemplate=(DataTemplate)AgentRail.FindResource("AgentCell"),
            Height=44,VerticalContentAlignment=VerticalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Focusable=false,ClipToBounds=true};
        c.SetBinding(Control.ForegroundProperty,new Binding("Foreground"){Source=TxtTime});
        c.SetBinding(EffectProperty,new Binding("Effect"){Source=TextRow});
        Caption? down=null;
        c.PreviewMouseLeftButtonDown+=(_,e)=>{
            e.Handled=true;
            if(c.Content is Caption label && c.CaptureMouse())down=label;
        };
        c.LostMouseCapture+=(_,_)=>down=null;
        c.PreviewMouseLeftButtonUp+=(_,e)=>{
            e.Handled=true;
            var item=down;down=null;
            bool inside=new Rect(c.RenderSize).Contains(e.GetPosition(c));
            if(c.IsMouseCaptured)c.ReleaseMouseCapture();
            if(item==null || !inside || c.Content is not Caption current ||
               item.App!=current.App || item.Thread!=current.Thread || !c.IsHitTestVisible)return;
            if(item.Song!=null){IslandMedia.Reveal();return;}
            if(VisitAgent(c,item) && item.App=="Codex" && _shown?.Thread==item.Thread)NextResult();
        };
        c.MouseRightButtonUp+=(_,e)=>{
            e.Handled=true;
            if(c.Content is Caption {Song:{} song}){_=IslandMedia.Control(song,0);return;}
            if(IsResult(c))NextResult();
            else if(c.Content is Caption item)AgentDetails(c,item);
        };
        AgentRail.Children.Add(c);_cells.Add(c);return c;
    }

    void NotifyFlow()
    {
        _noticeUntil = Environment.TickCount64 + 6000;
        _flowTimer.Start();
        RefreshFlow();
    }

    void ApplyActivity(IslandActivity state)
    {
        _working = state.Running;
        SuiteLink.Publish(_working.Length>0,state.Finished.Length>0,_other);
        _rates = state.Samples;
        foreach (var item in state.Finished) {
            if(SuiteLink.Tasks && item.Thread!=Guid.Empty)
                MsgPopupWindow.Post(new("agent","Codex · 任务完成",item.Summary,"\uE73E",()=>{
                    using var open=Process.Start(new ProcessStartInfo($"codex://threads/{item.Thread:D}"){UseShellExecute=true});
                }));
            if (_waiting.Count >= 5) _waiting.Dequeue();
            _waiting.Enqueue(item);
        }
        if (_shown == null && _waiting.Count != 0) NextResult();
        else RefreshFlow();
    }

    void NextResult()
    {
        _shown = _waiting.TryDequeue(out var result) ? result : null;
        if (_shown != null) {
            _until = Environment.TickCount64 + 9000;
            _flowTimer.Start();
        }
        RefreshFlow();
    }

    // Keep a stable number of slots. Each model gets a full pass over the pages
    // before rotation; otherwise 2 pages and 2 models can hide a model forever.
    internal static (int Offset,int Pinned,int ModelRound) Page(int total,int capacity,bool result,int round)
    {
        if(total<=capacity)return (0,0,round);
        int pinned=result?1:0;
        int slots=capacity-pinned;
        if(slots==0)return (0,pinned,round);
        int pages=(total-pinned+slots-1)/slots;
        int offset=Math.Min((round%pages)*slots,total-capacity);
        return (offset,pinned,round/pages);
    }

    void RefreshFlow()
    {
        if(_glassClosed)return;
        bool busy=_working.Length!=0||_other.Length!=0;
        FlowLane.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        var items=new List<Caption>(4);
        var now=DateTime.UtcNow;
        long clock=Environment.TickCount64;
        if(_cycling && clock>=_rotateAt){
            if(!AgentRail.IsMouseOver)_round=(_round+1)%120000;
            _rotateAt=clock+5000;
        }
        var (work,dpi)=Win32.PrimaryWorkArea();
        int gutter=_recordEnabled && _recordSong!=null?112:32;
        double limit=Math.Max(600,Math.Floor((work.Right-work.Left)*96.0/Math.Max(96u,dpi))-gutter);
        int capacity=Math.Max(1,(int)((limit-286)/222));
        var others=_other.GroupBy(x=>x.App).OrderBy(x=>x.Key switch{"WorkBuddy"=>0,"Antigravity"=>1,_=>2}).ToArray();
        // The first active root task gets a capsule, even before token data arrives.
        bool codex=_shown!=null || _working.Length!=0;
        int total=others.Length+(codex?1:0)+(_song==null?0:1);
        var page=Page(total,capacity,_shown!=null,_round);
        double next=double.PositiveInfinity;
        bool cycle=total>capacity;
        // A rate is for the displayed software/model pair only. No stale or fabricated zeros.
        void Add(string app, AgentSample[] rows)
        {
            var groups=rows.GroupBy(x=>x.Model,StringComparer.OrdinalIgnoreCase).OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).ToArray();
            if(groups.Length==0)return;
            int index=page.ModelRound%groups.Length;
            cycle|=groups.Length>1;
            var selected=groups[index];
            string tag=app=="Codex"?"CODEX":app;
            if(rows.Length>1)tag+="  ·  "+rows.Length+" 并行";
            if(groups.Length>1)tag+="  "+(index+1)+"/"+groups.Length;
            int n=0;double sum=0;
            foreach(var sample in selected){
                double age=(now-sample.At).TotalSeconds;
                if(age<0 || age>=30 || sample.Speed<0 || !double.IsFinite(sample.Speed))continue;
                sum+=sample.Speed;n++;
                next=Math.Min(next,30-age);
            }
            string rate=n==0?"— tok/s":(n<selected.Count()?"≈":"")+
                (sum<1000?sum.ToString("0.#"):(sum/1000).ToString("0.#")+"k")+" tok/s";
            Guid thread=Guid.Empty;
            if(app=="Codex"){
                // Samples and thread ids are emitted in the same traversal, before model grouping.
                int row=Array.FindLastIndex(rows,x=>string.Equals(x.Model,selected.Key,StringComparison.OrdinalIgnoreCase));
                thread=row>=0 && row<_working.Length?_working[row]:_working.LastOrDefault();
            }
            items.Add(new Caption(app,tag,selected.Key==""?"等待模型信息":selected.Key,rate,"↗",thread));
        }
        if(_shown!=null)items.Add(new Caption("Codex","CODEX   /   已完成",_shown.Summary,"","↗",_shown.Thread));
        if(_song is {} music)items.Add(new Caption("媒体",music.Playing?music.Artist:"已暂停",music.Title,"","",Guid.Empty,music));
        if(_shown==null && codex)
            Add("Codex",_rates.Length>0?_rates:[new AgentSample("Codex","",default,-1)]);
        foreach(var group in others)
            Add(group.Key,group.ToArray());

        if(items.Count>capacity) {
            items.RemoveRange(page.Pinned,page.Offset);
            items.RemoveRange(capacity,items.Count-capacity);
        }
        _rateExpiry.Stop();
        if(cycle){
            if(!_cycling)_rotateAt=clock+5000;
            next=Math.Min(next,(_rotateAt-clock)/1000.0);
        }
        else _round=0;
        _cycling=cycle;
        if(double.IsFinite(next)){
            _rateExpiry.Interval=TimeSpan.FromSeconds(Math.Max(.12,next));
            _rateExpiry.Start();
        }
        for(int i=0;i<items.Count;i++){
            var c=i<_cells.Count?_cells[i]:MakeCell();
            var label=items[i];
            if(!Equals(c.Content,label)){
                c.ContentTemplate=(DataTemplate)AgentRail.FindResource(label.Song!=null?"MusicCell":"AgentCell");
                c.Content=label;
                c.Cursor=Cursors.Hand;
                c.ToolTip=label.Song!=null?"左键播放控制  ·  右键暂停或继续":"打开 "+label.App+(IsResult(c)?"  ·  右键收起":"  ·  右键查看详情");
                System.Windows.Automation.AutomationProperties.SetName(c,label.Tag+" "+label.Summary+" "+label.Rate);
            }
            c.IsHitTestVisible=true;
        }
        for(int i=items.Count;i<_cells.Count;i++)_cells[i].IsHitTestVisible=false;
        LyricConductor.Reanchor();
        int count=items.Count;
        double pitch=Math.Min(314,Math.Floor((limit-286)/Math.Max(1,count)));
        if(count==_count && _pitch==pitch)return;
        _count=count;
        _split=count>0;
        _startSpan=_span;
        _goalSpan=Math.Max(0,count*pitch-314);
        _pitch=pitch;
        _morph=0;
        SetHostWidth(Math.Min(limit,Math.Max(600+_goalSpan,600+_span)));
        CompositionTarget.Rendering -= FlowFrame;
        if (!SystemParameters.ClientAreaAnimation || !IsVisible) {
            _phase=_split?1:0; _span=_goalSpan; _morph=1;
            DrawSplit(_phase); EndMorph();
            return;
        }
        _frame=Stopwatch.GetTimestamp();
        CompositionTarget.Rendering+=FlowFrame;
    }

    void SetHostWidth(double target){
        if(Math.Abs(Width-target)<.1)return;
        Width=target;
        CenterOnPrimaryScreen();
    }
    void EndMorph(){
        CompositionTarget.Rendering-=FlowFrame;
        SetHostWidth(600+_goalSpan);
        for(int i=_count;i<_cells.Count;i++){
            _cells[i].Visibility=Visibility.Collapsed;
            _cells[i].Content=null;
        }
    }
    void FlowFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(_frame, now).TotalSeconds;
        _frame = now;
        _phase=Math.Clamp(_phase+(_split?dt/.43:-dt/.36),0,1);
        _morph=Math.Min(1,_morph+dt/(_goalSpan>=_startSpan ? .43 : .36));
        _span=_startSpan+(_goalSpan-_startSpan)*_morph*_morph*(3-2*_morph);
        DrawSplit(_phase*_phase*(3-2*_phase));
        if (_phase == (_split ? 1 : 0) && _morph>=1) EndMorph();
    }

    // Every slot cuts into a single, continuous sample of the original glass.
    void DrawSplit(double p)
    {
        double core=360+240*p,width=core+_span;
        double seam=core/2-8;
        double open=Math.Clamp((p-.68)/.32,0,1);
        double gap=open*open*(3-2*open)*6;
        double l=seam-gap,r=seam+gap;
        Card.Width=width;
        double slide=1-Math.Pow(Math.Max(0,1-p/.54),2);
        TxtCenter.Margin=new Thickness(64+12*slide,0,64+(width-l+15-64)*slide,0);
        FlowLane.Margin=new Thickness(14,0,14+(width-l)*slide,3);
        AgentRail.Visibility=p==0?Visibility.Collapsed:Visibility.Visible;
        AgentRail.Opacity=Math.Clamp((p-.5)*2,0,1);
        for(int i=0;i<_cells.Count;i++){
            var cell=_cells[i];
            double pos=r+i*_pitch;
            double available=width-pos;
            bool visible=available>0 && cell.Content!=null;
            cell.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            if(!visible)continue;
            Canvas.SetLeft(cell,pos);
            cell.Width=_pitch-12;
            cell.Opacity=Math.Clamp((available/cell.Width-.46)*2.2,0,1);
        }
        if(p<=0){
            Card.Child.Clip=CardClip;InnerRim.Data=null;return;
        }
        double pinch=Math.Clamp((p-.19)/.49,0,1);
        double depth=22*pinch*pinch*(3-2*pinch);
        double radius=22*Math.Sqrt(depth/22);
        var shape=new StreamGeometry();
        var rim=new StreamGeometry();
        using(var g=shape.Open())
        using(var edge=rim.Open()){
            Point Pt(double x,double y)=>new(x,y);
            void To(double x,double y)=>g.LineTo(Pt(x,y),true,false);
            void Arc(double x,double y)=>g.ArcTo(Pt(x,y),new Size(22,22),0,false,SweepDirection.Clockwise,true,false);
            void Bend(double x,double y,double side,double sign){
                double b=radius*.552285;
                var a=Pt(x-side*(radius-b),y);
                var mid=Pt(x,y+sign*(depth-.552285*depth));
                var tip=Pt(x,y+sign*depth);
                var start=Pt(x-side*radius,y);
                edge.BeginFigure(start,false,false);
                edge.BezierTo(a,mid,tip,true,false);
                if(sign!=side)g.BezierTo(mid,a,start,true,false);
                else g.BezierTo(a,mid,tip,true,false);
            }
            g.BeginFigure(Pt(22,0),true,true);
            To(l-radius,0);Bend(l,0,1,1);
            if(gap==0){Bend(r,0,-1,1);To(r+radius,0);}
            else{
                Bend(l,44,1,-1);To(22,44);Arc(0,22);Arc(22,0);
                g.BeginFigure(Pt(r,22),true,true);
                Bend(r,0,-1,1);
            }
            // The notch for the next app widens only after there is enough glass on both sides.
            double startX=r;
            while(gap>0 && width-startX>_pitch+44){
                double t=Math.Min(1,(width-startX-_pitch-44)/70);
                double dx=6*t*t*(3-2*t);
                double end=startX+_pitch-6-dx;
                To(end-22,0);Bend(end,0,1,1);Bend(end,44,1,-1);
                To(startX+22,44);Bend(startX,44,-1,-1);
                startX+=_pitch;
                double nextX=startX-6+dx;
                g.BeginFigure(Pt(nextX,22),true,true);Bend(nextX,0,-1,1);
                r=nextX;
            }
            To(width-22,0);Arc(width,22);Arc(width-22,44);
            To(r+radius,44);Bend(r,44,-1,-1);
            if(gap==0){Bend(l,44,1,-1);To(22,44);Arc(0,22);Arc(22,0);}
        }
        shape.Freeze();rim.Freeze();Card.Child.Clip=shape;InnerRim.Data=rim;
    }
}
