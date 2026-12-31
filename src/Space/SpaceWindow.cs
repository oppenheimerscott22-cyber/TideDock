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
using Forms=System.Windows.Forms;

namespace TideDock.Space;

// Ordinary, non-topmost tool windows. No Explorer subclass, WorkerW reparenting,
// icon movement, taskbar reservation or keyboard hook.
internal sealed partial class SpaceWindow : Window {
    [DllImport("user32.dll")]static extern nint SetWindowLongPtrW(nint hwnd,int index,nint value);
    readonly SpaceHost host;
    readonly Border shell;
    readonly Grid stage=new();
    readonly ContentControl body=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    readonly Border message=new(){CornerRadius=new(13),Padding=new(12,6,12,6),Background=CardSkin.Flat,
        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(10),
        IsHitTestVisible=false,Visibility=Visibility.Collapsed};
    readonly DispatcherTimer closeDelay=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(200)};
    readonly DispatcherTimer hoverDelay=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(230)};
    Action? hoverAction;
    readonly SolidColorBrush ink=new(Colors.White),secondary=new(Colors.White),accent=new(Colors.White);
    readonly SolidColorBrush tile=new(),selected=new();
    internal readonly SpaceGroup? Group;
    internal SpaceRect Box {get;private set;}=new(0,0,380,320);
    internal Desk Display {get;private set;}
    internal bool Awake {get;private set;}=true;
    internal bool Moving=>moving;
    SpaceLayout Model=>host.Model;
    bool Hub=>Group==null;
    bool Alive=>!dead&&!retiring;
    bool Motion=>StyleChoice.Motion;
    bool Compact=>Group?.Compact==true&&!expanded;
    double Radius=>Hub?26:Compact?26:StyleChoice.Corner;
    nint hwnd;
    GlassPane? glass;
    bool dead,occluded,retiring,moving,expanded,animating,blocked;
    long noteUntil;
    SpaceRect actual=new(0,0,0,0),from=new(0,0,0,0),to=new(0,0,0,0);
    long started;
    double startAlpha,goal;
    CancellationTokenSource lifetime=new();
    Action? refresh;
    Action? cleanup;
    Action? wake;
    TextBlock? status;
    SpaceWindow? candidate;
    long readyAt;
    SpaceRect? dragStart;
    public SpaceWindow(SpaceHost owner,SpaceGroup? group){
        host=owner;Group=group;
        closeDelay.Interval=TimeSpan.FromMilliseconds(StyleChoice.Leave);
        Title=Hub?"潮汐栖境":"栖境 · "+group!.Active.Title;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        ShowInTaskbar=false;ShowActivated=false;Background=Brushes.Transparent;
        WindowStartupLocation=WindowStartupLocation.Manual;UseLayoutRounding=true;
        shell=CardSkin.Surface(stage,new(Radius),new(0));
        shell.SizeChanged+=(_,e)=>shell.Clip=new RectangleGeometry(new Rect(e.NewSize),Radius,Radius);
        stage.Children.Add(body);stage.Children.Add(message);
        Content=shell;
        Resources["InkText"]=CapsuleGlass.RailInk(ink);
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/TideDock.Panels;component/GlassRails.xaml",UriKind.Relative)});
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(this,TextHintingMode.Fixed);
        hoverDelay.Tick+=(_,_)=>{hoverDelay.Stop();var a=hoverAction;hoverAction=null;if(Alive)a?.Invoke();};
        closeDelay.Tick+=(_,_)=>{
            if(!Alive||IsMouseOver||moving){closeDelay.Stop();return;}
            if(IsKeyboardFocusWithin&&Keyboard.FocusedElement is TextBox)return;
            closeDelay.Stop();
            if(expanded&&Group?.Compact==true){expanded=false;Animate(Target());}
        };
        WireGrip();
        MouseEnter+=(_,_)=>Expand();
        PreviewDragEnter+=(_,_)=>Expand();
        MouseLeave+=(_,_)=>{if(expanded)closeDelay.Start();};
        DpiChanged+=(_,_)=>{
            if(!Alive)return;
            CheckDpiFrame();
            if(!moving&&!painting&&IsVisible)host.DisplayChanged();
        };
        Activated+=(_,_)=>{if(!animating&&Alive){Back();QueueHubContrast();}};
        if(Hub){
            StateChanged+=(_,_)=>{if(Alive&&WindowState==WindowState.Normal){Back();QueueHubContrast();}};
            PreviewMouseDown+=(_,_)=>{if(Environment.TickCount64>=contrastDue)QueueHubContrast();};
        }
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)glass?.Hide();};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape&&moving){
                if(dragStart!=null)EndGrip(gripAt,true,false);else Mouse.Capture(null);
                e.Handled=true;return;
            }
            if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control&&showSearch!=null){showSearch(true);e.Handled=true;}
            else if(e.Key==Key.Escape){if(Hub)Close();else{showSearch?.Invoke(false);Keyboard.ClearFocus();if(expanded)closeDelay.Start();}e.Handled=true;}
            else if(!Model.PreferRing&&e.Key==Key.Tab&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){
                var g=Group??Model.Focus;
                host.Switch(g,(g.Index+(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?g.Tabs.Count-1:1))%g.Tabs.Count);e.Handled=true;
            }else if(e.Key==Key.F5){Render();e.Handled=true;}
        };
        Closing+=(_,_)=>{closing=true;EndFrames();};
        Closed+=(_,_)=>{
            dead=true;gripWatch.Stop();dragStart=null;EndFrames();ClearView();closeDelay.Stop();hoverDelay.Stop();ClearTarget();
            glass?.Dispose();glass=null;host.OnClosed(this);
        };
    }
    void Expand(){
        closeDelay.Stop();
        if(!Alive||moving||!Compact)return;
        expanded=true;Animate(Target());
    }
    internal void Notify(string text){
        if(dead)return;
        noteUntil=Environment.TickCount64+2750;
        var label=CardSkin.Text(text,12.5);StyleChoice.Ink(label,12.5);
        message.Child=label;message.Visibility=Visibility.Visible;
    }
    void ClearView(){
        lifetime.Cancel();lifetime.Dispose();
        hoverDelay.Stop();hoverAction=null;
        cleanup?.Invoke();cleanup=null;refresh=null;wake=null;status=null;showSearch=null;refreshSearchInk=null;
    }
    Action<bool?>? showSearch;
    internal void RefreshHub(){
        // Background layout and folder events must not replace an open settings dropdown.
        if(!Configuring||settingsRing!=Model.PreferRing){pendingLook=null;Render();}
    }
    internal void Render(){
        if(!Alive)return;
        ClearView();lifetime=new();
        try{
            changingContent=null;
            var view=Hub?Dashboard():Floating(Group!);
            body.Content=view;
            if(Hub){CheckHubStack();QueueHubContrast();}
            if(Motion&&IsVisible){
                // Never fade the entire workspace (especially the text) through
                // the desktop. Only the new section moves under the fixed bar.
                if(Hub&&changingContent!=null)view=changingContent;
                if(StyleChoice.Transition=="滑入"){
                    var nudge=new TranslateTransform();view.RenderTransform=nudge;
                    var direction=StyleChoice.Direction;
                    nudge.BeginAnimation(direction is "左" or "右"?TranslateTransform.XProperty:TranslateTransform.YProperty,
                        Slide(direction is "左" or "上"?-7:7,0,180));
                }else if(StyleChoice.Transition=="缩放"){
                    var zoom=new ScaleTransform();view.RenderTransform=zoom;view.RenderTransformOrigin=new(.5,.5);
                    zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Slide(.95,1,180));
                    zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Slide(.95,1,180));
                }
                if(!Hub)view.BeginAnimation(OpacityProperty,Slide(.56,1,180));
                else if(StyleChoice.Transition=="淡入")view.BeginAnimation(OpacityProperty,Slide(.94,1,150));
            }
            if(!Hub){
                Title="栖境 · "+Group!.Active.Title;
                if(Group.Compact&&IsMouseOver)expanded=true;
                if(!Group.Compact)expanded=false;
                if(IsVisible&&!moving&&Target()!=to)Animate(Target());
            }
        }catch(Exception ex){App.Log("space view "+ex);body.Content=Text("组件暂时不可用，按 F5 重试",14);}
    }
    DoubleAnimation Slide(double start,double end,int ms)=>StyleChoice.Tween(start,end,ms);
    internal void UpdateGlass(){
        if(Hub){SyncHubGlass();return;}
        glass?.Dispose();
        individual=Group?.Individual is {} local?new SpaceMaterial(Model.Finish,local with{Rim=local.CardOutline}):null;
        shell.BorderThickness=new(StyleChoice.CardOutline?1:0);
        shell.CornerRadius=new(Radius);
        shell.Clip=new RectangleGeometry(new Rect(shell.RenderSize),Radius,Radius);
        bool light=BackgroundMaterial.Light(Box.X,Box.Y,Box.W,Box.H);
        glass=BackgroundMaterial.Pane(Display.Scale,light);
        glass.CropNativeFrame=true;
        Tone(light);
        if(IsVisible)Back();
    }
    void Tone(bool light){
        if(glass!=null)glass.MaterialChanged=()=>{
            if(!Alive||!IsVisible)return;
            shell.Background=glass?.NativeActive==true?Brushes.Transparent:BackgroundMaterial.Fill(light);
            Back();
        };
        if(Hub&&hubFallback)light=false;
        shell.Background=glass?.NativeActive==true?Brushes.Transparent:BackgroundMaterial.Fill(light);
        shell.BorderBrush=!Hub&&!StyleChoice.CardOutline?Brushes.Transparent:BackgroundMaterial.Rim(light);
        ink.Color=light?Color.FromRgb(18,25,37):Colors.White;
        if(!Hub&&!SystemParameters.HighContrast)ink.Color=StyleChoice.InkColor switch{
            "石墨黑"=>Color.FromRgb(24,25,29),"象牙白"=>Colors.FloralWhite,
            "冰蓝"=>Color.FromRgb(172,225,255),"暖金"=>Color.FromRgb(250,209,145),_=>ink.Color};
        secondary.Color=light?Color.FromRgb(38,49,67):Color.FromRgb(223,231,241);
        accent.Color=light?Color.FromRgb(0,76,100):((SolidColorBrush)CardSkin.Ice).Color;
        tile.Color=light?Color.FromArgb(120,255,255,255):Color.FromArgb(95,14,19,28);
        selected.Color=light?Color.FromArgb(175,191,234,250):Color.FromArgb(182,29,79,103);
        if(Hub)HubTone(light);
    }
    void Sample(){
        if(Hub){QueueHubContrast();return;}
        Tone(BackgroundMaterial.Light(Box.X,Box.Y,Box.W,Box.H));
    }
    SpaceRect Neck(SpaceRect peer){
        var target=Target();
        int w=Math.Min(Display.Px(175),target.W),h=Display.Px(42);
        int x=peer.X+(peer.W-w)/2,y=peer.Y+(peer.H-h)/2;
        int dx=target.X+(target.W-w)/2,dy=target.Y+(target.H-h)/2;
        // Keep material on the originating monitor during cross-DPI transfers.
        return new(dx+Math.Clamp(x-dx,-Display.Px(240),Display.Px(240)),
            dy+Math.Clamp(y-dy,-Display.Px(180),Display.Px(180)),w,h);
    }
    internal void Shimmer(){
        if(!Motion||!Alive)return;
        var streak=new LinearGradientBrush(Colors.Transparent,Colors.Transparent,0);
        streak.GradientStops.Add(new(Color.FromArgb(76,205,239,255),.5));
        var sheen=new Border{Background=streak,IsHitTestVisible=false};
        stage.Children.Add(sheen);
        var slide=new TranslateTransform();sheen.RenderTransform=slide;
        var pulse=Slide(-ActualWidth,ActualWidth,320);
        pulse.Completed+=(_,_)=>stage.Children.Remove(sheen);
        slide.BeginAnimation(TranslateTransform.XProperty,pulse);
    }
    internal void Present(SpaceRect box,Desk d,bool activate,SpaceRect? origin=null){
        using var dpi=new SpaceHost.PhysicalPixels();
        Box=box;Display=d;
        Left=box.X/d.Scale;Top=box.Y/d.Scale;Width=box.W/d.Scale;Height=box.H/d.Scale;
        hwnd=new WindowInteropHelper(this).EnsureHandle();
        CapsuleGlass.ClearSystemBackdrop(hwnd);
        SetWindowLongPtrW(hwnd,-20,(nint)(GetWindowLongPtrW(hwnd,-20).ToInt64()|WS_EX_TOOLWINDOW));
        UpdateGlass();Sample();Render();
        actual=Target();stage.Opacity=!Hub&&Motion?.42:1;
        if(Motion)actual=origin==null?StyleChoice.Start(actual,Display):Neck(origin);
        glass!.Prepare(actual.X,actual.Y,actual.W,actual.H,d.Scale,Radius*d.Scale);
        Paint(actual);
        Show();Paint(actual);Animate(Target());CheckDpiFrame();
        if(activate)Raise();
    }
    internal void Raise(){
        if(!Alive)return;
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        SetWindowPos(hwnd,0,0,0,0,0,0x13);Activate();Back();
    }
    SpaceRect Target()=>Compact?Box with{H=Display.Px(52),W=Math.Min(Box.W,Display.Px(218))}:Box;
    internal void Position(SpaceRect r,Desk d){
        if(!Alive)return;
        using var dpi=new SpaceHost.PhysicalPixels();
        bool changed=Display.Scale!=d.Scale;
        EndFrames();Box=r;Display=d;stage.Opacity=1;to=Target();
        if(changed){actual=to;UpdateGlass();}
        Paint(to);
        if(changed)CheckDpiFrame();
    }
    void Back(){
        if(hwnd==0||dead||!IsVisible||WindowState==WindowState.Minimized)return;
        // Back also runs outside Paint. Do not virtualize the plate a second
        // time on a monitor whose scaling differs from the primary one.
        using var dpi=new SpaceHost.PhysicalPixels();
        var bounds=actual;
        if(!painting&&GetWindowRect(hwnd,out var r)&&r.Right>r.Left&&r.Bottom>r.Top)
            bounds=new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
        if(SystemParameters.HighContrast||glass?.Place(hwnd,bounds.X,bounds.Y,bounds.W,bounds.H,Display.Scale,Math.Max(.01,Radius*Display.Scale))!=true){
            if(Hub){hubFallback=true;glass?.Hide();}
            Tone(false);shell.Background=CardSkin.Flat;
        }else if(Hub&&hubFallback){hubFallback=false;Tone(BackgroundMaterial.Light(actual.X,actual.Y,actual.W,actual.H));}
        else if(glass.NativeActive)shell.Background=Brushes.Transparent;
    }
    bool painting,checkingFrame;
    // WPF can apply its suggested WM_DPICHANGED rectangle after SetWindowPos.
    // Our frame is already in destination pixels; never scale it a second time.
    void CheckDpiFrame(){
        if(checkingFrame)return;
        checkingFrame=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            checkingFrame=false;
            if(!Alive||!IsVisible||WindowState!=WindowState.Normal||hwnd==0)return;
            using var dpi=new SpaceHost.PhysicalPixels();
            var r=actual;
            if(GetWindowRect(hwnd,out var b)&&(b.Left!=r.X||b.Top!=r.Y||b.Right-b.Left!=r.W||b.Bottom-b.Top!=r.H))
                Paint(r);
            else Back();
        }));
    }
    void Paint(SpaceRect r){
        actual=r;
        painting=true;
        using var dpi=new SpaceHost.PhysicalPixels();
        try{
            SetWindowPos(hwnd,0,r.X,r.Y,r.W,r.H,SWP_NOACTIVATE|SWP_NOZORDER);
            Back();
        }finally{
            painting=false;
        }
    }
    void Animate(SpaceRect target){
        shell.CornerRadius=new(Radius);
        from=actual;to=target;started=Stopwatch.GetTimestamp();
        startAlpha=stage.Opacity;goal=retiring?0:1;
        if(!Motion){if(retiring){Close();return;}Paint(to);stage.Opacity=1;return;}
        if(!animating){animating=true;CompositionTarget.Rendering+=Frame;}
    }
    void EndFrames(){if(animating)CompositionTarget.Rendering-=Frame;animating=false;}
    bool closing;
    void Frame(object? sender,EventArgs args){
        if(!animating||closing||painting)return;
        var ms=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        bool done=ms>=StyleChoice.Duration||!Motion;
        if(dead||done||!IsVisible){
            EndFrames();
            if(!dead&&retiring){
                // SetWindowPos can synchronously cause another WPF render.
                Dispatcher.InvokeAsync(()=>{if(!dead&&!closing)Close();},DispatcherPriority.Normal);
                return;
            }
            if(!dead){stage.Opacity=1;Paint(to);QueueHubContrast();}
            return;
        }
        double left=StyleChoice.Remaining(ms);
        if(retiring){
            double t=ms/StyleChoice.Duration;
            left=1-t*t*(3-2*t);
        }
        int L(int a,int b)=>(int)Math.Round(b+(a-b)*left);
        stage.Opacity=goal+(startAlpha-goal)*left;
        var r=new SpaceRect(L(from.X,to.X),L(from.Y,to.Y),L(from.W,to.W),L(from.H,to.H));
        if(retiring&&stage.RenderTransform is ScaleTransform shrink){
            shrink.ScaleX=r.W/(double)Math.Max(1,from.W);
            shrink.ScaleY=r.H/(double)Math.Max(1,from.H);
        }
        if(r!=actual)Paint(r);
    }
    internal void Retire(SpaceRect? peer=null){
        if(!Alive)return;
        if(!IsVisible||!Motion){Close();return;}
        retiring=true;IsHitTestVisible=false;
        // Keep the icon grid at its original wrap width while the glass contracts.
        stage.Width=stage.ActualWidth;stage.Height=stage.ActualHeight;
        stage.HorizontalAlignment=HorizontalAlignment.Left;stage.VerticalAlignment=VerticalAlignment.Top;
        stage.RenderTransform=new ScaleTransform();
        var end=peer==null?StyleChoice.Start(actual,Display):Neck(peer);
        int w=Math.Max(8,Math.Min(end.W/4,Display.Px(64))),h=Display.Px(5);
        Animate(new(end.X+(end.W-w)/2,end.Y+(end.H-h)/2,w,h));
    }
    internal void Pulse(bool sleep){
        if(!Alive)return;
        if(message.Visibility==Visibility.Visible&&Environment.TickCount64>noteUntil)message.Visibility=Visibility.Collapsed;
        if(status!=null)status.Text=host.Status;
        if(!moving&&sleep!=occluded){
            occluded=sleep;
            if(sleep){EndFrames();Hide();}
            else{Show();Position(Box,Display);}
        }
        bool covered=false;
        nint front=GetForegroundWindow();
        if(!Hub&&!sleep&&Model.KeepDesktop&&!moving&&front!=0&&
           Services.DockLayout.Class(front) is "Progman" or "WorkerW"&&
           (IsIconic(hwnd)||!IsWindowVisible(hwnd))){
            ShowWindow(hwnd,4);
            SetWindowPos(hwnd,1,0,0,0,0,SWP_NOACTIVATE|3);Back();
        }
        if(Model.Suspend&&front!=0&&front!=hwnd&&!moving&&GetWindowRect(front,out var r))
            covered=r.Left<=actual.X&&r.Right>=actual.X+actual.W&&r.Top<=actual.Y&&r.Bottom>=actual.Y+actual.H&&
                Services.DockLayout.Class(front) is not ("Progman" or "WorkerW");
        bool awake=IsVisible&&WindowState!=WindowState.Minimized&&!occluded&&!covered&&!Compact&&!moving;
        if(!Awake&&awake)wake?.Invoke();
        Awake=awake;
        if(awake&&Hub){
            CheckHubStack();
            if(Environment.TickCount64>=contrastDue)QueueHubContrast();
        }
        if(awake&&!animating&&!hubFallback&&!SystemParameters.HighContrast)refreshSearchInk?.Invoke();
        if(awake)refresh?.Invoke();
    }
    void ClearTarget(){
        if(candidate is {} previous&&previous.Alive){
            previous.shell.BorderBrush=previous.BackgroundMaterial.Rim(previous.ink.Color.R<=128);
            previous.shell.BorderThickness=new(previous.StyleChoice.CardOutline?1:0);
            previous.message.Visibility=Visibility.Collapsed;
        }
        candidate=null;readyAt=0;
    }
    void ProbeTarget(int x,int y){
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)){ClearTarget();return;}
        SpaceWindow? next=null;int delay=160;
        foreach(var w in host.Cards.Values){
            if(w==this||!w.Alive||!w.IsVisible||w.Group!.Locked)continue;
            var b=w.actual;int inset=Math.Min(w.Display.Px(36),(int)(b.W*.14));
            bool head=y>=b.Y&&y<b.Y+w.Display.Px(48)&&x>=b.X&&x<b.X+b.W;
            if(!head&&!(x>b.X+inset&&x<b.X+b.W-inset&&y>b.Y+inset&&y<b.Y+b.H-inset))continue;
            next=w;delay=0;break;
        }
        if(next==candidate)return;
        ClearTarget();
        if(next==null)return;
        candidate=next;readyAt=Environment.TickCount64+delay;
        next.Notify("松开合并 · Alt 保持独立");
        next.shell.BorderBrush=CardSkin.Ice;next.shell.BorderThickness=new(2);
    }
    internal static bool EmptyDragArea(DependencyObject? part,FrameworkElement surface){
        while(part!=null&&part!=surface){
            if(part is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.RangeBase or System.Windows.Controls.Primitives.Thumb
                or System.Windows.Controls.Primitives.Selector or PasswordBox or System.Windows.Documents.Hyperlink
                ||part is FrameworkElement {Cursor:var cur} && (cur==Cursors.SizeNWSE||cur==Cursors.Hand))return false;
            part=part is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(part):LogicalTreeHelper.GetParent(part);
        }
        return part==surface;
    }
    [DllImport("user32.dll")]static extern bool GetPhysicalCursorPos(out System.Drawing.Point p);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    static System.Drawing.Point DragPointer()=>GetPhysicalCursorPos(out var point)?point:Forms.Cursor.Position;
    System.Drawing.Point gripAt;
    Desk gripDisplay;
    bool sizing;
    readonly DispatcherTimer gripWatch=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(12)};
    void WireGrip(){
        PreviewMouseMove+=(_,e)=>{
            if(dragStart==null||!IsMouseCaptured)return;
            e.Handled=true;
            if(e.LeftButton==MouseButtonState.Pressed)MoveGrip(DragPointer());
            else gripWatch.Start();
        };
        PreviewMouseLeftButtonUp+=(_,e)=>{
            if(dragStart==null)return;
            e.Handled=true;EndGrip(DragPointer(),false,true);
        };
        LostMouseCapture+=(_,e)=>{
            // A per-monitor transition can revoke capture. Do not snap back
            // and do not take capture from the new owner.
            if(dragStart!=null&&e.OriginalSource==this&&Alive)gripWatch.Start();
        };
        gripWatch.Tick+=(_,_)=>{
            if(!Alive||dragStart==null){gripWatch.Stop();return;}
            var p=DragPointer();
            if(GetAsyncKeyState(0x1b)<0)EndGrip(p,true,false);
            else if(GetAsyncKeyState(Forms.SystemInformation.MouseButtonsSwapped?2:1)<0)MoveGrip(p);
            else EndGrip(p,false,false);
        };
    }
    void DragHandle(FrameworkElement surface,bool resize=false,bool blank=false){
        if(!blank)surface.Cursor=resize?Cursors.SizeNWSE:Cursors.SizeAll;
        void BeginDrag(object sender,MouseButtonEventArgs e){
            if(!Alive||Group?.Locked==true||blocked||moving||blank&&!EmptyDragArea(e.OriginalSource as DependencyObject,surface))return;
            var point=DragPointer();
            if(!Mouse.Capture(this,CaptureMode.Element))return;
            StartGrip(point,resize);e.Handled=true;
        }
        if(blank)surface.PreviewMouseLeftButtonDown+=BeginDrag;else surface.MouseLeftButtonDown+=BeginDrag;
    }
    void StartGrip(System.Drawing.Point point,bool resize){
        hoverDelay.Stop();hoverAction=null;closeDelay.Stop();
        gripAt=point;gripDisplay=Display;sizing=resize;dragStart=Box;moving=true;
    }
    void MoveGrip(System.Drawing.Point p){
        if(dragStart is not {} start||!Alive)return;
        int dx=p.X-gripAt.X,dy=p.Y-gripAt.Y;
        if(Math.Abs(dx)+Math.Abs(dy)<4&&Box==start)return;
        var d=sizing?gripDisplay:host.At(p.X,p.Y);
        var dest=sizing?SpaceHost.Clamp(d,start with{W=start.W+dx,H=start.H+dy}):
            host.DragTo(Group,start,gripDisplay,d,p.X,p.Y,gripAt.X-start.X,gripAt.Y-start.Y);
        if(dest!=Box||d!=Display)Position(dest,d);
        if(!sizing&&!Hub)ProbeTarget(p.X,p.Y);
    }
    void EndGrip(System.Drawing.Point p,bool cancel,bool canMerge){
        if(dragStart is not {} start)return;
        if(!cancel)MoveGrip(p);
        var other=!cancel&&canMerge&&!sizing&&!Hub&&start!=Box&&!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)
            ?host.Under(Group!,p.X,p.Y)?.Group:null;
        gripWatch.Stop();dragStart=null;moving=false;ClearTarget();
        if(IsMouseCaptured)ReleaseMouseCapture();
        if(cancel||other!=null)Position(start,gripDisplay);
        if(Hub){CheckHubStack();QueueHubContrast();}
        if(other!=null&&Group!=null){
            if(!host.Merge(Group,other))Notify("目标已锁定或标签已满");
            return;
        }
        if(!cancel&&Group!=null&&start!=Box)host.Remember(Group,Box,Display);
        if(!IsMouseOver&&expanded)closeDelay.Start();
    }
}
