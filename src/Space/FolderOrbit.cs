using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TideDock.Native;
using TideDock.Panels;
using TideDock.Views;
using static TideDock.Native.Win32;
using static TideDock.Space.OrbitPlan;
using Forms=System.Windows.Forms;
using Shape=System.Windows.Shapes.Path;

namespace TideDock.Space;

internal sealed partial class FolderOrbit {
    [DllImport("user32.dll")]static extern nint SetWindowLongPtrW(nint hwnd,int index,nint value);
    readonly SpaceHost host;
    readonly Canvas stage=new(){Width=2*C,Height=2*C};
    readonly Canvas viewport=new(){ClipToBounds=true};
    readonly Canvas sectors=new(){Width=2*C,Height=2*C};
    readonly Canvas fan=new(){Width=2*C,Height=2*C,Visibility=Visibility.Hidden};
    readonly Border hub=new(){Width=Core*2,Height=Core*2,CornerRadius=new(Core),BorderBrush=Edge,BorderThickness=new(.8),Cursor=Cursors.SizeAll};
    readonly StackPanel stack=new(){VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
    readonly Shape face=new(){StrokeThickness=1};
    readonly TextBlock name=CardSkin.Text("收纳",14),sub=CardSkin.Text("",11);
    readonly SolidColorBrush ink=new(Colors.White),soft=new(Colors.White),idle=new(),hot=new();
    readonly List<Slice> shapes=[];
    readonly DispatcherTimer delay=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(75)};
    readonly DispatcherTimer leave=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(280)};
    GlassPane Pane(double scale)=>host.RingMaterial.Pane(scale);
    GlassPane disc,blade;
    nint handle;
    SpaceItem[] all=[],bank=[];
    SpaceItem? active;
    int next=-1,bankIndex,centerX,centerY,pressedX,pressedY;
    double size,radius;
    Desk display;
    bool dead,drag,dragged,inTransfer,inDialog,sleep,ready,animating;
    long lastUse;
    string signature="";
    bool Motion=>host.Model.Look.Motion;
    void StyleCore(){
        var look=host.Model.Look;
        look.Ink(name,14,true);look.Ink(sub,11);
        delay.Interval=TimeSpan.FromMilliseconds(look.Hover);
        leave.Interval=TimeSpan.FromMilliseconds(look.Leave);
    }
    internal void ApplyLook(){
        Fold();StopMotion();StyleCore();UpdateGlass();signature="";Rebuild();
    }
    double Heading{get;set;}
    internal bool GlassReady=>ready;
    internal int SegmentCount=>bank.Length;
    internal double RingRadius=>radius;
    internal int FanCount=>rows.Count;
    internal FolderOrbit(SpaceHost owner){
        host=owner;
        disc=Pane(1);blade=Pane(1);
        Title="潮汐栖境 · 环形收纳";
        WindowStyle=WindowStyle.None;AllowsTransparency=true;ShowInTaskbar=false;ShowActivated=false;
        ResizeMode=ResizeMode.NoResize;Background=Brushes.Transparent;WindowStartupLocation=WindowStartupLocation.Manual;
        viewport.Children.Add(stage);
        Content=new Viewbox{Child=viewport,Stretch=Stretch.Fill};
        DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(()=>{
            if(dead||!IsVisible)return;
            Position(true);Disc();if(active!=null)Blade(false);
        },DispatcherPriority.Loaded);
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
        stage.Children.Add(fan);stage.Children.Add(sectors);stage.Children.Add(hub);
        stage.Children.Insert(2,gripPad);Center(gripPad,new(C,C));
        stage.Children.Add(gripRim);
        Center(hub,new(C,C));
        hub.Child=stack;
        name.Foreground=ink;name.HorizontalAlignment=HorizontalAlignment.Center;name.MaxWidth=72;name.FontWeight=FontWeights.SemiBold;
        sub.Foreground=soft;sub.HorizontalAlignment=HorizontalAlignment.Center;sub.Margin=new(0,1,0,0);
        stack.Children.Add(name);stack.Children.Add(sub);StyleCore();
        var plus=new Border{CornerRadius=new(10),Height=20,Width=33,Child=CardSkin.Text("＋",14,ink),
            Cursor=Cursors.Hand,Background=Sheen,ToolTip="新建收纳分区 / 关联文件夹",Margin=new(0,3,0,0)};
        ((TextBlock)plus.Child).HorizontalAlignment=HorizontalAlignment.Center;
        stack.Children.Add(plus);
        WireGrab(plus);
        hub.AllowDrop=true;
        hub.DragOver+=(_,e)=>{if(active!=null)Fold();Over(e);};
        hub.Drop+=(_,e)=>{Over(e);if(e.Effects!=DragDropEffects.None&&e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            Dispatcher.InvokeAsync(()=>host.Quick(paths));};
        hub.MouseEnter+=(_,_)=>{delay.Stop();next=-1;if(!drag&&!inTransfer)Withdraw();};
        MouseRightButtonUp+=(_,e)=>{
            if(e.Handled||drag)return;
            e.Handled=true;Menu(false);
        };
        delay.Tick+=(_,_)=>{delay.Stop();if(!dead&&IsMouseOver&&next>=0&&HoverAllowed)Unfold(next);};
        leave.Tick+=(_,_)=>{leave.Stop();if(!IsMouseOver&&!inTransfer&&!drag)Withdraw();};
        MouseEnter+=(_,_)=>{leave.Stop();if(!hub.IsMouseOver)ReviveFan();};
        MouseLeave+=(_,_)=>{delay.Stop();if(!drag){if(active==null)Highlight(-1);leave.Start();}};
        fan.MouseEnter+=(_,_)=>{delay.Stop();next=-1;ReviveFan();Highlight(Array.IndexOf(bank,active));};
        fadeOut.Tick+=(_,_)=>{fadeOut.Stop();if(withdrawing)Fold();};
        PreviewMouseWheel+=(_,e)=>{
            e.Handled=true;
            Scroll(fan.IsMouseOver,e.Delta);
        };
        WireSwipe();
        gpuEnd.Tick+=(_,_)=>{if(gpuActive)StopMotion();else gpuEnd.Stop();};
        KeyDown+=(_,e)=>{if(e.Key==Key.Escape){CancelGrab();Fold();}};
        Activated+=(_,_)=>{if(handle!=0&&IsVisible){Disc();if(active!=null)Blade(false);}};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){disc.Hide();blade.Hide();}};
        Closed+=(_,_)=>{
            dead=true;CancelGrab();Fold();StopMotion();delay.Stop();leave.Stop();disc.Dispose();blade.Dispose();
            if(host.Ring==this)host.OrbitClosed();
        };
    }
    void Menu(bool create){
        Fold();
        var m=new Forms.ContextMenuStrip{ShowImageMargin=false};
        if(!create){
            m.Items.Add("便捷收纳 · 选择文件…",null,(_,_)=>host.Pick(this));
            m.Items.Add("收纳已复制的文件",null,(_,_)=>host.Paste());
            m.Items.Add("一键整理桌面 · 先预览",null,(_,_)=>host.QuickDesktop());
            m.Items.Add(new Forms.ToolStripSeparator());
        }
        m.Items.Add("新建独立收纳分区",null,(_,_)=>host.NewManaged());
        m.Items.Add("关联已有文件夹",null,(_,_)=>NewFolder());
        if(!create){
            m.Items.Add(host.Model.FullAtEdge?"改为等大半环":"整环靠边",null,(_,_)=>SwitchEdge());
            m.Items.Add("图标大小与密度…",null,(_,_)=>{host.Open();host.Hub?.IconSettings();});
            m.Items.Add("管理分区与顺序",null,(_,_)=>host.RingSettings());
            m.Items.Add("切换到卡片收纳",null,(_,_)=>host.UseCards());
            m.Items.Add("隐藏圆环",null,(_,_)=>host.RingToggle(false));
        }
        GlassMenu.Show(m);
    }
    void NewFolder(){
        if(dead||inDialog)return;
        Fold();inDialog=true;
        try{host.NewPartition(this);}catch{host.Tell("无法打开目录选择器");}finally{inDialog=false;}
    }
    internal void Present(){
        display=host.Primary;
        Width=Height=C*2;
        handle=new WindowInteropHelper(this).EnsureHandle();
        CapsuleGlass.ClearSystemBackdrop(handle);
        SetWindowLongPtrW(handle,-20,(nint)(GetWindowLongPtrW(handle,-20).ToInt64()|WS_EX_TOOLWINDOW));
        Reposition();
        Rebuild();
        Show();Position(true);Disc();
    }
    internal void Reposition(){
        if(drag)return;
        EndLanding();
        Fold();StopMotion();
        var (d,x,y)=host.RingPoint();
        snap=Side.Free;
        Place(d,x,y);
    }
    int bufferedRadius;
    (int X,int Y,int W,int H) viewportBox;
    void Position(bool force=false){
        if(handle==0||size<=0||dead)return;
        // Avoid presenting a transparent 2K square for a 500px-wide half
        // ring. Keep the coordinates, physical radius and DPI unchanged.
        int half=active==null?(int)Math.Ceiling((bufferedRadius>0?bufferedRadius:Math.Max(1,radius))*size)+3:(int)Math.Round(size*C);
        int l=Math.Min(half,Math.Max(0,centerX-display.X)),t=Math.Min(half,Math.Max(0,centerY-display.Top));
        int r=Math.Min(half,Math.Max(1,display.Right-centerX)),b=Math.Min(half,Math.Max(1,display.Bottom-centerY));
        if(Gliding){
            // A fixed-size layered window avoids reallocating its swap chain on
            // every pixel of a pull-out. Crop to the current monitor, not its neighbour.
            travelClip.Rect=new Rect(C-l/size,C-t/size,(l+r)/size,(t+b)/size);
            stage.Clip=travelClip;l=t=r=b=half;
        }else if(stage.Clip==travelClip)stage.Clip=null;
        int x=centerX-l,y=centerY-t,w=l+r,h=t+b;
        double dx=l/size-C,dy=t/size-C;
        if(viewport.Width!=w/size)viewport.Width=w/size;
        if(viewport.Height!=h/size)viewport.Height=h/size;
        if(Canvas.GetLeft(stage)!=dx)Canvas.SetLeft(stage,dx);
        if(Canvas.GetTop(stage)!=dy)Canvas.SetTop(stage,dy);
        if(!force&&viewportBox==(x,y,w,h))return;
        viewportBox=(x,y,w,h);
        SetWindowPos(handle,0,x,y,w,h,SWP_NOACTIVATE|SWP_NOZORDER);
    }
    internal void Raise(){
        if(dead)return;
        if(!IsVisible&&!sleep)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        SetWindowPos(handle,0,0,0,0,0,0x13);Disc();
        if(active!=null)Blade(false);
    }
    internal void Pulse(nint foreground){
        if(dead)return;
        if(gpuLast!=0&&!gpuActive&&Environment.TickCount64-gpuLast>8000)ReleaseAtlas();
        var hide=host.Model.Suspend&&display.HideForPlayback(foreground);
        if(hide!=sleep&&!drag&&!landing&&!inDialog){
            sleep=hide;
            if(hide){Fold();Hide();}
            else{Show();Position(true);Disc();}
        }
        if(active==null&&blade.Handle!=0&&Environment.TickCount64-lastUse>10000){
            blade.Dispose();blade=Pane(display.Scale);ready=false;
        }
        if(noticeUntil>0&&Environment.TickCount64>=noticeUntil){noticeUntil=0;Label();}
        if(active!=null&&invalidated!=0&&Environment.TickCount64-Interlocked.Read(ref invalidated)>500&&!inTransfer)ReadFolder(false);
    }
    internal void UpdateGlass(){
        if(gpuActive)StopMotion();
        ReleaseAtlas();glassBounds=default;
        disc.Dispose();blade.Dispose();ready=false;
        disc=Pane(display.Scale);blade=Pane(display.Scale);clipKey=null;
        Tone();
        if(IsVisible){Disc();if(active!=null)Blade(false);}
    }
    void Disc(){
        if(dead||!IsVisible||radius<20)return;
        int half=(int)Math.Round(size*radius);
        if(!disc.Prepare(centerX-half,centerY-half,half*2,half*2,size,half)||!ApplyMask(half)||!LimitGlass(half)||
            !disc.Place(handle,centerX-half,centerY-half,half*2,half*2,size,half)){
            disc.Hide();face.Fill=CardSkin.Flat;ink.Color=Colors.White;soft.Color=Colors.White;
        }
    }
    void Tone(){
        int r=(int)(radius*size);
        if(r<1)return;
        bool light=host.RingMaterial.Light(centerX-(dock==Side.Left?0:r),centerY-(dock==Side.Top?0:r),
            dock is Side.Left or Side.Right?r:r*2,dock is Side.Top or Side.Bottom?r:r*2);
        ink.Color=light?Color.FromRgb(10,23,35):Colors.White;
        soft.Color=light?Color.FromRgb(23,54,73):Color.FromRgb(214,236,249);
        idle.Color=Color.FromArgb(1,255,255,255);
        hot.Color=light?Color.FromArgb(44,31,68,89):Color.FromArgb(50,226,244,255);
        face.Fill=host.RingMaterial.Fill(light);
        face.Stroke=shell.Stroke=host.RingMaterial.Rim(light);
        hub.Background=face.Fill;gripRim.Stroke=face.Stroke;
        hub.BorderBrush=dock==Side.Free?face.Stroke:Brushes.Transparent;
    }
    long noticeUntil;
    internal void Notify(string message){
        if(dead)return;
        noticeUntil=Environment.TickCount64+3600;
        name.Text=message;sub.Text="收纳";hub.ToolTip=message;
    }
    void Label(){
        if(noticeUntil>Environment.TickCount64)return;
        name.Text=active?.Title??"收纳";
        sub.Text=active!=null?$"{rows.Count} 项":all.Length>bank.Length?$"{bankIndex+1}/{all.Length}":
            dock==Side.Free?$"{bank.Length} 个分区":$"{bank.Length} 区";
        hub.ToolTip=(active?.Title??"拖动圆心贴边 · 点击管理 · 拖入文件便捷收纳")+
            (all.Length>bank.Length?"\n内环滚动切分区，外层扇面滚动翻文件":"");
    }
    internal void Rebuild(string? focus=null){
        if(dead)return;
        var files=host.Model.Folders().Where(t=>!t.OffRing).ToArray();
        int cap=Capacity(dock);
        if(focus!=null&&Array.FindIndex(files,x=>x.Id==focus) is int at&&at>=0)bankIndex=at;
        bankIndex=files.Length<=cap?0:bankIndex%files.Length;
        string hash=dock+"|"+bankIndex+"|"+string.Join('|',files.Select(f=>f.Id+":"+f.Title+":"+f.Folder));
        if(hash==signature&&focus==null)return;
        signature=hash;Fold();StopMotion();
        var old=bank;
        all=files;bank=files.Skip(bankIndex).Concat(files.Take(bankIndex)).Take(Math.Min(cap,files.Length)).ToArray();
        bool scrollOnly=slideDirection!=0&&old.Length==bank.Length&&lastDock==dock&&shapes.Count==bank.Length;
        if(!scrollOnly){sectors.Children.Clear();shapes.Clear();sectors.Children.Add(face);}
        double initial=radius,final=Radius(all.Length);
        var ring=face;
        if(initial>0&&initial!=final&&IsVisible&&!drag)Settle();
        var previous=new Dictionary<SpaceItem,(double Center,double Width)>();
        for(int i=0;i<old.Length;i++)previous[old[i]]=(Mid(i,old.Length,lastDock),Sweep(lastDock)/old.Length);
        bool edge=lastDock!=dock&&initial==final;
        lastDock=dock;
        for(int i=0;i<bank.Length;i++){
            int n=i;
            if(scrollOnly){shapes[i].Bind(bank[i],dock==Side.Free?bank.Length:bank.Length*2);continue;}
            var seg=new Slice(sectors,bank[i],dock==Side.Free?bank.Length:bank.Length*2,ink,host.Model.Look);shapes.Add(seg);
            seg.Label.CacheMode=new BitmapCache(size){SnapsToDevicePixels=false};
            seg.Wedge.Fill=seg.Highlight;seg.Wedge.Cursor=Cursors.Hand;
            seg.Wedge.MouseEnter+=(_,_)=>Hover(n);
            seg.Wedge.MouseLeave+=(_,_)=>{
                if(next!=n||drag)return;
                next=-1;delay.Stop();Highlight(Array.IndexOf(bank,active));
            };
            seg.Wedge.AllowDrop=true;
            seg.Wedge.DragEnter+=(_,e)=>{if(!inTransfer){Unfold(n);Over(e);}};
            seg.Wedge.DragOver+=(_,e)=>Over(e);
            seg.Wedge.Drop+=(_,e)=>AddRefs(e,bank[n]);
        }
        int direction=slideDirection;
        bool animate=Motion&&(!drag||edge)&&IsVisible&&initial>0&&bank.Length>0;
        if(edge){
            hub.BorderBrush=dock==Side.Free?face.Stroke:Brushes.Transparent;
            if(animate)EdgeEntrance();
        }
        bool composite=animate&&(scrollOnly||edge)&&BeginGpu(previous,direction);
        for(int i=0;i<bank.Length;i++){
            var item=shapes[i].Label;
            item.BeginAnimation(OpacityProperty,!composite&&animate&&!previous.ContainsKey(bank[i])?Spring(0,1,PanelEntrance.DurationMs):null);
            item.Opacity=composite?0:1;
        }
        void Draw(double t){
            bool resized=initial!=final;
            radius=initial+(final-initial)*t;
            if(resized||ring.Data==null)ring.Data=Annulus(radius,dock);
            for(int i=0;i<bank.Length;i++){
                double angle=Mid(i,bank.Length,dock),span=Sweep(dock)/bank.Length;
                var start=previous.GetValueOrDefault(bank[i],(angle+direction*span*.65,direction==0?0d:span));
                double offset=Math.IEEERemainder(start.Item1-angle,360);
                var theta=angle+offset*(1-t);
                shapes[i].Set(scrollOnly?angle:theta,span*t+start.Item2*(1-t),radius,dock==Side.Free?bank.Length:bank.Length*2,theta);
            }
            if(IsVisible&&(resized||t==1))Disc();
        }
        bufferedRadius=(int)Math.Ceiling(Math.Max(initial,final));
        Position();
        if(composite){
            animating=true;Draw(1);bufferedRadius=0;
            gpuEnd.Interval=TimeSpan.FromMilliseconds(host.Model.Look.Duration+8);gpuEnd.Start();
        }else if(animate){
            draw=Draw;began=Stopwatch.GetTimestamp();animating=true;
            CompositionTarget.Rendering+=Frame;Draw(0);
        }else{Draw(1);bufferedRadius=0;Position();}
        if(direction==0&&!gpuActive)Tone();Label();
    }
    Action<double>? draw;
    long began;
    void Frame(object? s,EventArgs e){
        var t=Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        if(t>=host.Model.Look.Duration||!Motion){StopMotion();return;}
        draw?.Invoke(1-host.Model.Look.Remaining(t));
    }
    void StopMotion(){
        if(!animating)return;
        CompositionTarget.Rendering-=Frame;animating=false;
        if(gpuActive)EndGpu();
        if(!dead){draw?.Invoke(1);bufferedRadius=0;Position();}
        draw=null;
        if(!dead&&IsMouseOver&&!drag&&active==null){
            int at=shapes.FindIndex(s=>s.Wedge.IsMouseOver);
            if(at>=0)Hover(at);
        }
    }
    void Hover(int n){
        if(!HoverAllowed||dead||n<0||n>=bank.Length)return;
        ReviveFan();Highlight(n);
        delay.Stop();leave.Stop();next=n;
        if(active!=bank[n])delay.Start();
    }
}
