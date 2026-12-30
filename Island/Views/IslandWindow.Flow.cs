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
    sealed record Caption(string App,string Tag,string Summary,string Rate,string Mark,Guid Thread,MediaCard? Song=null){
        public MediaCard? Video {get;init;}
        public string Usage {get;init;}="";
        public string Status {get;init;}="";
        public MediaCard? Media=>Song??Video;
        // Keep the region suffix visible; the full ID remains in details/tooltip/UIA.
        public string CapsuleSummary => (LocalTokenStats.IsBuddy(App) || App==DshJournal.App) &&
            Summary.Length>17 && Summary.StartsWith("deepseek-",StringComparison.OrdinalIgnoreCase)
            ? "DS "+Summary[9..].Replace('-',' ') : Summary;
    }
    MediaCard? _song;
    internal bool MusicVisible=>_song!=null;
    internal void SetMusic(MediaCard? song){
        if(song==null){LyricConductor.Recall(MergeMusic);return;}
        if(song.Playing)LyricConductor.Resume();
        LyricConductor.TrackChanged();
        if(_song==song)return;
        _song=song;
        RefreshFlow();
    }
    void MergeMusic(){
        if(_song==null || _glassClosed)return;
        _song=null;
        RefreshFlow();
    }
    void WaveLoaded(object sender,RoutedEventArgs e){
        var bar=(Border)sender;
        if(bar.RenderTransform is ScaleTransform)return;
        var s=new ScaleTransform(1,1);
        bar.RenderTransformOrigin=new Point(.5,.5);bar.RenderTransform=s;
        void Sync(){
            bool play=bar.IsVisible && SystemParameters.ClientAreaAnimation && bar.DataContext is Caption{Media.Playing:true};
            s.BeginAnimation(ScaleTransform.ScaleYProperty,play?new DoubleAnimation(.34,1.1,
                TimeSpan.FromMilliseconds(150+bar.Height*7)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever}:null);
            s.ScaleY=bar.DataContext is Caption{Media.Playing:false}?.24:1;
        }
        bar.IsVisibleChanged+=(_,_)=>Sync();bar.DataContextChanged+=(_,_)=>Sync();Sync();
    }
    long _until, _noticeUntil;
    bool _tracking, _split, _cycling;
    double _phase, _span, _startSpan, _goalSpan, _morph=1, _pitch=314;
    long _frame, _rotateAt;
    bool _flowListening;
    void ListenFlow(bool on){
        if(_flowListening==on)return;
        _flowListening=on;
        if(on)CompositionTarget.Rendering+=FlowFrame;
        else CompositionTarget.Rendering-=FlowFrame;
    }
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
        feed.Completed=(app,result,id)=>{
            if(token.IsCancellationRequested || Dispatcher.HasShutdownStarted)return;
            Dispatcher.InvokeAsync(()=>{
                if(token.IsCancellationRequested || !SuiteLink.Tasks || !SuiteLink.Agents)return;
                string tag=app=="Antigravity"?"任务结束":"任务完成";
                MsgPopupWindow.Post(new("agent",app+" · "+tag,result,"\uE73E",
                    ()=>OpenAgentNotice(app)){Origin=app,EventId=id});
            });
        };
        _=Task.Run(()=>feed.Listen(token),token);
        _=Task.Run(()=>feed.Watch(data=>{
            if(!token.IsCancellationRequested)Dispatcher.InvokeAsync(()=>{
                if(!token.IsCancellationRequested){
                    if(_other.Any(v=>v.App=="Antigravity") && !data.Any(v=>v.App=="Antigravity"))
                        AccountResetService.Antigravity.Completed();
                    _other=data;RefreshFlow();
                    SuiteLink.Publish(_working.Length>0,false,_other);
                }
            });
        },token),token);
    }
    void SetupFlow()
    {
        IslandMedia.CatalogChanged=RefreshFlow;
        SetupRecord();SetupVideo();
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
            IslandMedia.ChangedSong=null;IslandMedia.CatalogChanged=null;
            _flowStop.Cancel();
            _rateExpiry.Stop();
            FlowShift.BeginAnimation(TranslateTransform.XProperty,null);
            _flowTimer.Stop();
            ListenFlow(false);
        };
        AgentRail.MouseWheel+=(_,e)=>{
            if(_drag!=null)return;
            if(_overflow>0){PageDots(e.Delta<0?1:-1);e.Handled=true;return;}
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
        c.MouseEnter+=(_,_)=>{
            if(IsDot(c) || _drag!=null || _sending || _landing || _morph<1 || Mouse.LeftButton==MouseButtonState.Pressed)return;
            if(c.Content is Caption {App:"抖音"}){OpenVideo(c);return;}
            if(c.Content is Caption file && IsFileCell(file)){HoverShelf(c);return;}
            if(c.Content is Caption {App:"媒体",Song:not null})LyricConductor.EnterMusic(c);
            else if(c.Content is Caption {App:"其他播放器",Song:{} other})IslandMedia.OpenExtra(other);
        };
        c.MouseLeave+=(_,_)=>LyricConductor.LeaveMusic(c);
        Caption? down=null;
        Point origin=default;
        string[]? bundle=null;
        c.PreviewMouseLeftButtonDown+=(_,e)=>{
            e.Handled=true;
            if(c.Content is Caption label && c.CaptureMouse()){
                down=label;origin=e.GetPosition(AgentRail);
                bundle=!IsDot(c) && IsFileCell(label)?Bundle(label.App):null;
            }
        };
        c.PreviewMouseMove+=(_,e)=>{
            if(down==null || !c.IsMouseCaptured || e.LeftButton!=MouseButtonState.Pressed)return;
            var point=e.GetPosition(AgentRail);
            if(_drag==null && !FileDrawer.Moved(origin,point))return;
            e.Handled=true;
            var delta=point-origin;
            if(_drag==null && bundle is {Length:>0} paths &&
               (down.App==ShelfApp || _cells.Count<2 || Math.Abs(delta.Y)>=Math.Abs(delta.X))){
                down=null;bundle=null;
                c.ReleaseMouseCapture();
                if(FileDrawer.StillDragging(e))DragFiles(c,paths);
                return;
            }
            PullCell(c,origin,point.X);
        };
        c.LostMouseCapture+=(_,_)=>{
            down=null;bundle=null;
            if(_drag?.Cell==c)DropCell(false);
        };
        c.PreviewMouseLeftButtonUp+=(_,e)=>{
            e.Handled=true;
            if(_drag?.Cell==c){
                down=null;DropCell(true);
                if(c.IsMouseCaptured)c.ReleaseMouseCapture();
                return;
            }
            var item=down;down=null;
            bool inside=new Rect(c.RenderSize).Contains(e.GetPosition(c));
            if(c.IsMouseCaptured)c.ReleaseMouseCapture();
            if(item==null || !inside || c.Content is not Caption current ||
               item.App!=current.App || item.Thread!=current.Thread || !c.IsHitTestVisible)return;
            // On a one-slot display the shelf stays pinned. Open other dots
            // directly instead of swapping out the only file handle.
            if(c.Tag is Lobe{Dot:true} dot && CanExpand(dot)){
                ActivateDot(dot);return;
            }
            if(item.App=="抖音"){OpenVideo(c);return;}
            if(item.App=="潮汐互联"){PhonePulse.Selected=item.Thread==Guid.Empty?null:item.Thread.ToString("N").ToUpperInvariant();OpenLink();return;}
            if(IsFileCell(item)){OpenShelf(c);return;}
            if(item.Song!=null){
                if(item.Song.Source!=current.Song?.Source)return;
                if(item.App=="其他播放器")IslandMedia.OpenExtra(current.Song);
                else LyricConductor.OpenControls(true);
                return;
            }
            if(VisitAgent(c,item) && item.App=="Codex" && _shown?.Thread==item.Thread)NextResult();
        };
        c.MouseRightButtonUp+=(_,e)=>{
            e.Handled=true;
            if(_drag!=null)return;
            if(c.Tag is Lobe{Dot:true} dot && CanExpand(dot)){ActivateDot(dot);return;}
            if(c.Content is Caption {App:"抖音"}){OpenVideo(c);return;}
            if(c.Content is Caption file && IsFileCell(file)){OpenShelf(c);return;}
            if(c.Content is Caption {Song:{} song}){_=IslandMedia.Control(song,0);return;}
            if(IsResult(c))NextResult();
            else if(c.Content is Caption item)AgentDetails(c,item);
        };
        AgentRail.Children.Add(c);return c;
    }

    void NotifyFlow()
    {
        _noticeUntil = Environment.TickCount64 + 6000;
        _flowTimer.Start();
        RefreshFlow();
    }

    void ApplyActivity(IslandActivity state)
    {
        if(state.Finished.Length>0)AccountResetService.Codex.Completed();
        _working = state.Running;
        SuiteLink.Publish(_working.Length>0,state.Finished.Length>0,_other);
        _rates = state.Samples;
        foreach (var item in state.Finished) {
            if(SuiteLink.Tasks && item.Thread!=Guid.Empty)
                MsgPopupWindow.Post(new("agent","Codex · 任务完成",item.Summary,"\uE73E",()=>{
                    using var open=Process.Start(new ProcessStartInfo($"codex://threads/{item.Thread:D}"){UseShellExecute=true});
                }){EventId=item.Thread.GetHashCode()});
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

    // Legacy page calculation retained for the old QA compatibility matrix only.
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

    // Preserve normal-size text; first shed empty margins, then use dots.
    // On very high-DPI portrait displays the entire work area can be <600 DIPs.
    internal static (double Limit,double Core,int Capacity) RailSize(double work,bool record){
        work=Math.Max(1,Math.Floor(work));
        double margin=record && work>=504?144:work>=392?32:0;
        double limit=Math.Min(work,Math.Max(Math.Min(work,360),work-margin));
        return (limit,Math.Min(600,limit),Math.Max(1,(int)((limit-286)/222)));
    }
    double _coreWidth=600;
    void RefreshFlow()
    {
        if(_glassClosed || _drag!=null)return;
        if(_sending){_pendingFlow=true;return;}
        bool busy=_working.Length!=0||_other.Length!=0;
        FlowLane.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        var items=new List<Caption>(4);
        var now=DateTime.UtcNow;
        long clock=Environment.TickCount64;
        if(_cycling && clock>=_rotateAt){
            if(!AgentRail.IsMouseOver && _drawer==null && _videoDrawer==null && !_sending && !_landing)_round=(_round+1)%120000;
            _rotateAt=clock+5000;
        }
        var others=_other.GroupBy(x=>x.App).OrderBy(x=>x.Key switch{
            LocalTokenStats.BuddyCN=>0,LocalTokenStats.BuddyAI=>1,DshJournal.App=>2,"Antigravity"=>3,_=>4}).ToArray();
        // The first active root task gets a capsule, even before token data arrives.
        bool codex=_shown!=null || _working.Length!=0;
        var extra=IslandMedia.Others(_song,_video);
        var transfers=TransferCells();
        double next=double.PositiveInfinity;
        bool cycle=false; // Rotate models within an app, never rotate the apps.
        // A rate is for the displayed software/model pair only. No stale or fabricated zeros.
        void Add(string app, AgentSample[] rows)
        {
            var groups=rows.GroupBy(x=>x.Model,StringComparer.OrdinalIgnoreCase).OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).ToArray();
            if(groups.Length==0)return;
            int index=_round%groups.Length;
            cycle|=groups.Length>1;
            var selected=groups[index];
            string tag=app switch {
                "Codex"=>"CODEX",LocalTokenStats.BuddyCN=>"国内 · WorkBuddy",
                LocalTokenStats.BuddyAI=>"国际 · WorkBuddy",_=>app
            };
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
            var unknown=ByteClients.IsClient(app)?"工作中 · 未提供模型":"等待模型信息";
            long output=selected.Sum(s=>s.Output);
            int steps=selected.Sum(s=>s.Steps);
            string amount=output switch{
                >=1000000=>(output/1000000d).ToString("0.#")+"M",
                >=10000=>(output/1000d).ToString("0.#")+"k",_=>output.ToString("N0")
            };
            string scope=app=="Codex"?"会话":"本轮";
            string stage=steps>0?$"已收到 {steps} 次用量回执":n>0?"正在输出":"处理中 · 等待用量回执";
            items.Add(new Caption(app,tag,selected.Key==""?unknown:selected.Key,rate,"↗",thread){
                Usage=output>0?scope+" ↑"+amount:n>0?"正在输出":"处理中",
                Status=stage+(output>0?$" · {scope}输出 {output:N0} tok":"")
            });
        }
        if(_shown!=null)items.Add(new Caption("Codex","CODEX   /   已完成",MsgPopupWindow.PrivateCards?"点击查看结果":_shown.Summary,"","↗",_shown.Thread));
        Caption VideoLabel(MediaCard video)=>new("抖音",video.Playing?"抖音  ·  "+video.Artist:"抖音  ·  已暂停",video.Title,"","♪",Guid.Empty){Video=video};
        if(_video is {} video)items.Insert(0,VideoLabel(video));
        if(_song is {} music)items.Add(new Caption("媒体",music.Playing?music.Artist:"已暂停",music.Title,"","",Guid.Empty,music));
        foreach(var player in extra)items.Add(new Caption("其他播放器",IslandMedia.PlayerName(player.Source)+(player.Playing?" · 播放中":""),player.Title,"","",Guid.Empty,player));
        if(_shown==null && codex)
            Add("Codex",_rates.Length>0?_rates:[new AgentSample("Codex","",default,-1)]);
        foreach(var group in others)
            Add(group.Key,group.ToArray());

        items.InsertRange(0,transfers);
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
        UpdateRail(items,IslandScreen.Primary().Width);
    }

    // Keep the layout's DIP extent outside Window.Width/Height. WPF may rewrite
    // those properties from the previous monitor's scale during WM_DPICHANGED.
    double _layoutWidth=600;
    const double LayoutHeight=44;
    void SetHostWidth(double target){
        if(Math.Abs(_layoutWidth-target)<.1 && Math.Abs(Width-target)<.1 && Math.Abs(Height-LayoutHeight)<.1)return;
        _layoutWidth=target;
        CenterOnPrimaryScreen();
    }
    void EndMorph(){
        ListenFlow(false);
        SetHostWidth(_coreWidth+_goalSpan);
        _drawer?.Reanchor();
        _videoDrawer?.Reanchor();
        LyricConductor.Reanchor();
        PopupPageWindow.Reanchor();
        MsgPopupWindow.Reanchor();
        RetireLobes();
    }
    void FlowFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(_frame, now).TotalSeconds;
        _frame = now;
        _phase=Math.Clamp(_phase+(_split?dt/.43:-dt/.36),0,1);
        double duration=_drag!=null ? .19 : _reflow ? .34 : _goalSpan>=_startSpan ? .43 : .36;
        _morph=Math.Min(1,_morph+dt/duration);
        _span=_startSpan+(_goalSpan-_startSpan)*(_reflow?1-Math.Pow(1-_morph,3):Smooth(_morph));
        DrawSplit(_phase*_phase*(3-2*_phase));
        if (_phase == (_split ? 1 : 0) && _morph>=1) EndMorph();
        else if(_reflow){
            _videoDrawer?.Reanchor();
            LyricConductor.Reanchor();MsgPopupWindow.Reanchor();
        }
    }

    // Offsets from the centre of the native window, not from the invisible
    // padding of the host or the combined width of all the split capsules.
    double _mainOffset;
    internal int MainCenter(Win32.RECT rect,IslandScreen area)=>
        rect.Left+(rect.Right-rect.Left)/2+area.Pixels(_mainOffset);
    // Every slot cuts into a single, continuous sample of the original glass.
    bool _silverOnMain;
    internal void SetLyricWrap(double? center){
        bool attached=center.HasValue && Math.Abs(center.Value-_mainOffset)<1;
        if(_silverOnMain==attached)return;
        _silverOnMain=attached;
        if(InboxChip.Visibility==Visibility.Visible)FitInbox();
    }
    internal void FitInbox(){
        if(InboxChip==null)return;
        var gap=Math.Max(0,-2*_mainOffset);
        bool show=InboxChip.Visibility==Visibility.Visible;
        // The silver link loops 30 DIP inside the right rim. Gold clasps
        // sit below the text; only the silver wrap needs a reserved lane.
        double reserve=show && _silverOnMain?36:0;
        var m=new Thickness(0,0,gap+12+reserve,0);
        if(InboxChip.Margin!=m)InboxChip.Margin=m;
        var inset=gap>1?new Thickness(76,0,gap+(show?64+reserve:15),0):
            new Thickness(64+reserve,0,64+reserve,0);
        if(TxtCenter.Margin!=inset)TxtCenter.Margin=inset;
    }
    void DrawSplit(double p)
    {
        double rest=Math.Min(360,_coreWidth);
        double core=rest+(_coreWidth-rest)*p,width=core+_span;
        double seam=core/2-8;
        double open=Math.Clamp((p-.68)/.32,0,1);
        double gap=open*open*(3-2*open)*6;
        double l=seam-gap,r=seam+gap;
        _mainOffset=(l-width)*.5*LyricMotion.Ease(p);
        if(Card.Width!=width)Card.Width=width;
        FitSample(width);
        var railVisibility=p==0?Visibility.Collapsed:Visibility.Visible;
        if(AgentRail.Visibility!=railVisibility)AgentRail.Visibility=railVisibility;
        double railAlpha=Math.Clamp((p-.5)*2,0,1);
        if(AgentRail.Opacity!=railAlpha)AgentRail.Opacity=railAlpha;
        if(_count>0 && (p>=1 || _count>1)){
            DrawLiquid(width);
            return;
        }
        // DrawLiquid owns both margins in the multi-capsule path. Setting
        // interim values first invalidated the text layout twice per tick.
        double slide=1-Math.Pow(Math.Max(0,1-p/.54),2);
        if(InboxChip.Visibility==Visibility.Visible)FitInbox();
        else TxtCenter.Margin=new Thickness(64+12*slide,0,64+(width-l+15-64)*slide,0);
        FlowLane.Margin=new Thickness(14,0,14+(width-l)*slide,3);
        _mainDraw=p==0?rest:l;
        FitFileCue();
        for(int i=0;i<_cells.Count;i++){
            var cell=_cells[i];
            double pos=r+i*_pitch;
            double available=width-pos;
            bool visible=available>0 && cell.Content!=null;
            cell.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            if(!visible)continue;
            if(cell.Tag is Lobe part)part.Current=new(pos,Math.Max(1,Math.Min(available,_pitch-12)));
            Canvas.SetLeft(cell,pos);
            cell.Width=Math.Max(1,_pitch-12);
            cell.Opacity=Math.Clamp((available/cell.Width-.46)*2.2,0,1);
        }
        if(_count==0)foreach(var part in _lobes.Values)part.Cell.Visibility=Visibility.Collapsed;
        if(p<=0){
            Card.Child.Clip=rest==360?CardClip:new RectangleGeometry(new Rect(0,0,rest,44),22,22);
            InnerRim.Data=null;return;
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
            for(int i=0;gap>0 && _pitch>=57 && startX<width;i++){
                double slot=_pitch;
                if(width-startX<=slot+44)break;
                if(slot<57){startX+=slot;continue;}
                double t=Math.Min(1,(width-startX-slot-44)/70);
                double dx=6*t*t*(3-2*t);
                double end=startX+slot-6-dx;
                To(end-22,0);Bend(end,0,1,1);Bend(end,44,1,-1);
                To(startX+22,44);Bend(startX,44,-1,-1);
                startX+=slot;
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
