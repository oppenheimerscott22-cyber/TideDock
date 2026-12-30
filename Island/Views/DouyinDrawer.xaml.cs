using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Compositor=System.Windows.Media.CompositionTarget;
using Stopwatch=System.Diagnostics.Stopwatch;
using AI_Island.Native;
using AI_Island.Services;
namespace AI_Island.Views;

public partial class IslandWindow {
    MediaCard? _video;
    DouyinDrawer? _videoDrawer;
    void SetupVideo(){
        _video=IslandMedia.Video;
        IslandMedia.VideoChanged=card=>{
            _video=card;
            SyncRecord();
            if(card==null)_videoDrawer?.Close();else _videoDrawer?.Update(card);
            if(!_glassClosed)RefreshFlow();
        };
        Closed+=(_,_)=>{IslandMedia.VideoChanged=null;_videoDrawer?.Close();};
    }
    void OpenVideo(ContentControl cell){
        if(_video==null||_glassClosed||_fsHidden||!IsVisible||SystemUiTracker.IsFullscreen)return;
        if(_videoDrawer!=null){_videoDrawer.Attach(cell);return;}
        var pane=_videoDrawer=new DouyinDrawer(this,cell,_video);
        pane.Closed+=(_,_)=>{if(_videoDrawer==pane){_videoDrawer=null;if(!_glassClosed)MsgPopupWindow.Reanchor();}};
        pane.Show();pane.Attach(cell);
    }
    internal bool PendantArriving=>LyricConductor.Arriving || _videoDrawer?.Forming==true;
    internal bool PendantAnchor(out Point edge,out Vector halfSpan,out int sign){
        bool lyric=LyricConductor.NoticeAnchor(out edge,out halfSpan,out sign);
        if(_videoDrawer!=null && _videoDrawer.NoticeAnchor(out var video,out var span,out int dir)
           && (!lyric || (dir==sign && dir*(video.Y-edge.Y)>=0))){
            edge=video;halfSpan=span;sign=dir;
            return true;
        }
        if(lyric)return true;
        var slot=NoticeCell();
        if(slot==null)return false;
        var a=MediaSlot(IsVideoCell(slot));
        var area=IslandScreen.Primary();
        if(!Win32.GetWindowRect(new WindowInteropHelper(this).Handle,out var rect))return false;
        sign=area.Bottom-rect.Bottom<area.Pixels(212) && rect.Top-area.Top>=area.Pixels(212)?-1:1;
        edge=new(rect.Left+(rect.Right-rect.Left)/2+area.Pixels(a.Center),sign>0?rect.Bottom:rect.Top);
        halfSpan=new(area.Pixels(a.Pin),0);
        return true;
    }
    ContentControl? NoticeCell()=>_cells.Where(c=>!IsDot(c) && c.IsHitTestVisible && c.IsVisible && c.ActualWidth>0 && c.Content is Caption{Media:not null})
        .OrderByDescending(c=>c.IsMouseOver).ThenByDescending(c=>c.Content is Caption{Media.Playing:true}).FirstOrDefault();
    internal static bool IsVideoCell(ContentControl c)=>!IsDot(c) && c.Content is Caption{App:"抖音"};
}

internal sealed partial class DouyinDrawer:Window {
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(90)};
    readonly Image art=new(){Width=74,Height=74,Stretch=System.Windows.Media.Stretch.UniformToFill};
    readonly TextBlock title=Line(15),author=Line(13),status=Line(12);
    readonly Button[] actions=new Button[4];
    MediaCard current;
    ContentControl anchor;
    long lastOver;
    readonly StackPanel row=new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Height=40,Visibility=Visibility.Collapsed};
    bool expanded;
    long began;
    bool above;
    Point chainMount,chainHinge;
    double Age=>!SystemParameters.ClientAreaAnimation?2:began==0?0:Stopwatch.GetElapsedTime(began).TotalSeconds;
    internal bool Forming=>IsVisible && began!=0 && Age<1.6;
    void AnimateChain(object? sender,EventArgs args){
        if(!Forming)Compositor.Rendering-=AnimateChain;
        if(IsVisible)Wire.Frame(Age,chainMount,chainHinge,above?-1:1);
    }
    internal void Reanchor(){if(IsVisible)Place();}
    internal bool NoticeAnchor(out Point edge,out Vector halfSpan,out int sign){
        edge=default;halfSpan=default;sign=above?-1:1;
        if(!IsVisible||!Plate.IsLoaded||Plate.ActualWidth<1||Plate.ActualHeight<1||began==0)return false;
        double cx=Plate.ActualWidth/2,y=above?0:Plate.ActualHeight;
        double dx=LyricFilament.ClaspOffset(Plate.ActualWidth);
        var l=Plate.PointToScreen(new Point(cx-dx,y));
        var r=Plate.PointToScreen(new Point(cx+dx,y));
        halfSpan=(r-l)*.5;edge=l+halfSpan;
        return true;
    }
    (int X,int Y,int Dpi,bool Expanded,int Bottom,int Edge) lastAnchor;
    internal void RevealControls(){lastOver=Environment.TickCount64;Expand(true);}
    void Expand(bool on){
        if(on==expanded)return;
        expanded=on;
        row.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        if(on&&SystemParameters.ClientAreaAnimation)row.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(140)));
        Place();
    }
    static TextBlock Line(double size)=>new(){FontSize=size,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,2,0,2)};
    internal DouyinDrawer(IslandWindow host,ContentControl cell,MediaCard card){
        InitializeComponent();Owner=host;anchor=cell;current=card;
        SourceInitialized+=(_,_)=>HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(Input);
        IslandScreen.OwnSurface(this);GlassDrag.SnapText(this);
        IslandGlass.Link(host,this,Backdrop,Sheen,ReadVeil,Rim);
        Glass.SizeChanged+=(_,e)=>GlassClip.Rect=new Rect(e.NewSize);
        Plate.SizeChanged+=(_,_)=>{if(IsVisible)MsgPopupWindow.LyricMoved();};
        Plate.MouseEnter+=(_,_)=>{lastOver=Environment.TickCount64;Expand(true);};
        IsVisibleChanged+=(_,_)=>{
            Compositor.Rendering-=AnimateChain;
            if(IsVisible)Place(true);
            if(Forming)Compositor.Rendering+=AnimateChain;
        };
        DockPanel.SetDock(row,Dock.Bottom);Layout.Children.Add(row);
        foreach(var dir in new[]{-1,0,1,2}){
            var b=actions[dir+1]=new Button{Content=dir switch{-1=>"上一条",1=>"下一条",2=>"♡ 点赞",_=>"暂停"},Height=30,Margin=new Thickness(2),Padding=new Thickness(9,3,9,3)};
            b.SetResourceReference(StyleProperty,"RelayTouch");
            b.Click+=async (_,_)=>{
                var original=current;
                var text=await IslandMedia.VideoAction(original,dir);
                if(IsVisible&&original==current)status.Text=text;
            };
            row.Children.Add(b);
        }
        var image=new Grid{Width=74,Height=74,Margin=new Thickness(0,0,12,0),Clip=new System.Windows.Media.RectangleGeometry(new Rect(0,0,74,74),12,12)};
        image.Children.Add(new TextBlock{Text="♪",FontSize=42,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
        image.Children.Add(art);DockPanel.SetDock(image,Dock.Left);Layout.Children.Add(image);
        var info=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        info.Children.Add(title);info.Children.Add(author);info.Children.Add(status);Layout.Children.Add(info);
        Update(card);
        Closed+=(_,_)=>{timer.Stop();Compositor.Rendering-=AnimateChain;};
        timer.Tick+=(_,_)=>{
            if(!host.IsVisible||!anchor.IsVisible||!anchor.IsHitTestVisible||!IslandWindow.IsVideoCell(anchor)||SystemUiTracker.IsFullscreen){Close();return;}
            if(anchor.IsMouseOver||Plate.IsMouseOver||IsMouseCaptureWithin){lastOver=Environment.TickCount64;Expand(true);}
            else if(Environment.TickCount64-lastOver>800){
                if(!current.Playing){Close();return;}
                Expand(false);
            }
            Place();
        };
        Loaded+=(_,_)=>{
            began=Stopwatch.GetTimestamp();Attach(anchor);timer.Start();MsgPopupWindow.Reanchor();
            Compositor.Rendering-=AnimateChain;
            if(Forming)Compositor.Rendering+=AnimateChain;
            if(SystemParameters.ClientAreaAnimation)BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(145)){FillBehavior=FillBehavior.Stop});
        };
        Attach(cell);
    }
    nint Input(nint hwnd,int msg,nint w,nint l,ref bool handled){
        if(msg==0x21){handled=true;return 3;}
        if(msg==0x84 && !IsMouseCaptureWithin && Plate.IsLoaded){
            var p=Plate.PointFromScreen(new((short)(long)l,(short)((long)l>>16)));
            if(!new Rect(Plate.RenderSize).Contains(p)){handled=true;return -1;}
        }
        return 0;
    }
    internal void Update(MediaCard card){
        current=card;title.Text=card.Title;author.Text="抖音  ·  "+card.Artist;
        art.Source=card.Cover;actions[0].IsEnabled=card.Previous;actions[1].IsEnabled=card.Toggle;
        actions[1].Content=card.Playing?"暂停":"继续";actions[2].IsEnabled=card.Next;
        actions[3].IsEnabled=card.Title is not ("抖音视频" or "抖音直播" or "正在播放的视频");
        status.Text=card.Playing?"正在播放":"已暂停";
    }
    internal void Attach(ContentControl cell){
        anchor=cell;
        if(cell.IsMouseOver){lastOver=Environment.TickCount64;Expand(true);}
        Place();
    }
    void Place(bool force=false){
        if(!anchor.IsLoaded||!anchor.IsVisible||Owner==null)return;
        var screen=IslandScreen.Primary();
        if(!Win32.GetWindowRect(new WindowInteropHelper(Owner).Handle,out var rect))return;
        var split=((IslandWindow)Owner).MediaSlot(true);
        int x=rect.Left+(rect.Right-rect.Left)/2+screen.Pixels(split.Center);
        var key=(x,rect.Top,(int)screen.Dpi,expanded,rect.Bottom,screen.Right);
        bool moved=lastAnchor!=key;
        if(!force&&!moved)return;
        lastAnchor=key;
        // Include both turns above the bail inside the transparent HWND.
        const double overlap=50, gap=LyricMotion.Length+overlap;
        Width=Math.Min(expanded?365:292,screen.Width-12);
        Height=gap+(expanded?152:108);
        bool up=screen.Bottom-rect.Bottom<screen.Pixels(Height-overlap+6)&&rect.Top-screen.Top>screen.Bottom-rect.Bottom;
        above=up;
        var bounds=screen.Fit(x,up?rect.Top-screen.Pixels(Height-overlap):rect.Bottom-screen.Pixels(overlap),Width,Height,screen.Pixels(6));
        Plate.Margin=up?new Thickness(0,0,0,gap):new Thickness(0,gap,0,0);
        screen.Position(this,bounds);
        double pin=split.Pin;
        double mount=Math.Clamp((x-bounds.Left)/screen.Scale+pin,14,Width-14);
        double pegY=((up?rect.Top:rect.Bottom)-bounds.Top)/screen.Scale+(up?1.5:-1.5);
        if(moved && IsLoaded)Dispatcher.InvokeAsync(()=>{if(IsVisible)MsgPopupWindow.Reanchor();},DispatcherPriority.Loaded);
        chainMount=new Point(mount,pegY);
        chainHinge=new Point(Math.Clamp(Width/2+pin,14,Width-14),up?Height-gap:gap);
        Wire.Frame(Age,chainMount,chainHinge,up?-1:1);
    }
}
