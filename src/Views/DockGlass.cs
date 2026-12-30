using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Panels;
using TideDock.Native;
using static TideDock.Native.Win32;
using Forms=System.Windows.Forms;

namespace TideDock.Views;

// A composited backdrop independent of the WPF ink. All coordinates passed to
// Place are physical; the same host-backdrop shader is used by the taskbar.
internal sealed class GlassPane(float blur=5,float? rim=null,bool topmost=true,uint tint=0,bool shell=false,bool liquid=false):IDisposable {
    [DllImport("TideGlass.dll")]static extern int GlassCreate(nint hwnd,int w,int h,float scale,out nint result);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(nint h);
    [DllImport("TideGlass.dll")]static extern int GlassShell(nint hwnd,int w,int h,float scale,float blur,out nint result);
    [DllImport("TideGlass.dll")]static extern int GlassTint(nint glass,uint argb);
    [DllImport("TideGlass.dll")]static extern int GlassCard(nint window,int w,int h,float scale,float blur,float rim,out nint result);
    [DllImport("TideGlass.dll")]static extern int GlassFrame(nint glass,int w,int h,float scale,float radius);
    [DllImport("TideGlass.dll")]static extern void GlassClose(nint glass);
    nint back,glass;
    internal Space.AcrylicProfile? Acrylic {get;init;}
    internal bool CropNativeFrame {get;set;}
    Space.NativeAcrylic? native;
    internal bool NativeActive=>native?.Ready==true;
    internal Action? MaterialChanged;
    internal string? NativeError {get;private set;}
    internal nint Handle=>NativeActive?native!.Handle:back;
    internal nint Surface=>glass;
    [DllImport("TideGlass.dll")]static extern int GlassFan(nint glass,float[] coordinates,uint count,[MarshalAs(UnmanagedType.I1)]bool animate);
    [DllImport("TideGlass.dll")]static extern int GlassFanRim(nint glass,float[] coordinates,uint count);
    internal bool ClipFan(float[] coords,bool animate,float[]? inset=null){
        if(glass==0||coords.Length%2!=0)return false;
        try{return GlassFan(glass,coords,(uint)(coords.Length/2),animate)>=0&&
            (inset==null||GlassFanRim(glass,inset,(uint)(inset.Length/2))>=0);}
        catch(EntryPointNotFoundException){return false;}
    }
    int oldWidth,oldHeight;
    double oldScale,oldRadius;
    bool failed;
    internal bool Prepare(int x,int y,int w,int h,double scale,double radius){
        if(failed||w<8||h<8)return false;
        try{
            if(back==0){
                back=CreateWindowExW(topmost?0x082000A8u:0x082000A0u,"STATIC","TideDock · Card glass",0x80000000,x,y,w,h,0,0,0,0);
                if(back==0)throw new IOException("popup backdrop host");
                CapsuleGlass.ClearSystemBackdrop(back);
                if(Acrylic is {} profile){
                    try{
                        native=new();
                        native.Attach(profile,()=>MaterialChanged?.Invoke());
                    }catch(Exception ex){
                        NativeError=ex.ToString();
                        App.Log("acrylic fallback "+ex.GetType().Name+" "+ex.HResult);
                        native?.Dispose();native=null;
                    }
                }
                Marshal.ThrowExceptionForHR(liquid?GlassCreate(back,w,h,(float)scale,out glass):
                    shell?GlassShell(back,w,h,(float)scale,Math.Min(60f,blur),out glass):GlassCard(back,w,h,(float)scale,blur,rim??blur,out glass));
                if(tint!=0)Marshal.ThrowExceptionForHR(GlassTint(glass,tint));
            }
            if(w!=oldWidth || h!=oldHeight || scale!=oldScale || radius!=oldRadius){
                Marshal.ThrowExceptionForHR(GlassFrame(glass,w,h,(float)scale,(float)radius));
                oldWidth=w;oldHeight=h;oldScale=scale;oldRadius=radius;
            }
            return true;
        }catch(Exception e){
            App.Log("card material "+e.GetType().Name);failed=true;Dispose();return false;
        }
    }
    public bool Place(nint foreground,int x,int y,int w,int h,double scale,double radius){
        if(foreground==0 || !Prepare(x,y,w,h,scale,radius))return false;
        if(native?.Place(foreground,x,y,w,h,radius,CropNativeFrame?(int)Math.Ceiling(3*scale):0)==true){
            if(IsWindowVisible(back))ShowWindow(back,SW_HIDE);
            return true;
        }
        native?.Hide();
        if(SetWindowPos(back,foreground,x,y,w,h,SWP_NOACTIVATE|0x40))return true;
        failed=true;Dispose();return false;
    }
    public void Hide(){native?.Hide();if(back!=0)ShowWindow(back,SW_HIDE);}
    public void Dispose(){
        oldWidth=oldHeight=0;
        MaterialChanged=null;native?.Dispose();native=null;
        if(glass!=0){GlassClose(glass);glass=0;}
        if(back!=0){DestroyWindow(back);back=0;}
    }
}
internal static class CardSkin {
    public static T Seal<T>(T x) where T:Freezable{x.Freeze();return x;}
    static Brush Shade(byte alpha,byte value)=>Seal(new SolidColorBrush(Color.FromArgb(alpha,value,value,value)));
    public static readonly Brush Tray=Shade(0x15,16),Tip=Shade(0x20,0),Menu=Shade(0x2f,19),Preview=Shade(0x1d,16);
    public static readonly Brush Flat=Seal(new SolidColorBrush(Color.FromArgb(235,32,33,36)));
    public static readonly Brush Separator=Seal(new SolidColorBrush(Color.FromArgb(46,255,255,255)));
    public static readonly Brush Glow=Seal(new SolidColorBrush(Color.FromArgb(30,180,221,248)));
    public static readonly Brush Ice=Seal(new SolidColorBrush(Color.FromRgb(160,228,255)));
    static Brush Edge(params (double at,byte a,byte v)[] stops){
        var brush=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(0,1)};
        foreach(var (at,a,v) in stops)brush.GradientStops.Add(new(Color.FromArgb(a,v,v,v),at));
        return Seal(brush);
    }
    public static readonly Brush TrayEdge=Edge((0,112,211),(.15,80,64),(.28,69,64),(.5,85,37),(.72,69,64),(.85,80,64),(1,112,193));
    public static readonly Brush TipEdge=Edge((0,112,211),(.15,89,80),(.28,96,64),(.5,96,32),(.72,96,64),(.85,80,89),(1,112,193));
    public static readonly Brush MenuEdge=Edge((0,89,211),(.1,69,73),(.5,80,80),(.9,69,73),(1,80,211));
    public static readonly Brush PreviewEdge=Edge((0,112,192),(.5,96,105),(1,80,80));
    public static readonly FontFamily Face=new("Segoe UI Variable, Microsoft YaHei UI, Segoe UI");
    public static TextBlock Text(string label,double size=13,Brush? color=null)=>new(){
        Foreground=color??Brushes.White,Text=label,FontFamily=Face,FontSize=size,
        FontWeight=FontWeights.Medium,VerticalAlignment=VerticalAlignment.Center,
        TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap
    };
    public static Border Surface(UIElement child,CornerRadius corner,Thickness pad,bool hint=false)=>new(){
        Background=hint?Tip:Menu,BorderBrush=hint?TipEdge:MenuEdge,BorderThickness=new Thickness(1),CornerRadius=corner,
        Padding=pad,Child=child,SnapsToDevicePixels=true
    };
}
internal sealed class CardWindow:Window {
    readonly GlassPane pane;
    readonly bool input;
    readonly double corner;
    readonly Border card;
    nint handle;
    bool placed;
    readonly PanelEntrance.Slide slide=new();
    bool animating;
    int appliedY;
    internal bool Reuse {get;init;}
    int px,py,pw,ph;
    double dpi;
    public bool Retiring=>animating && slide.Closing;
    public CardWindow(Border content,bool interactive){
        card=content;corner=card.CornerRadius.TopLeft;input=interactive;
        bool liquid=interactive && GlassMenu.Liquid && !SystemParameters.HighContrast;
        pane=new(interactive?5:4,liquid:liquid);
        if(liquid){card.Background=CapsuleGlass.Wash;card.BorderBrush=CapsuleGlass.Rim;}
        Title=input?"潮汐坞 · 菜单":"潮汐坞 · 提示";
        AllowsTransparency=true;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        ShowActivated=false;ShowInTaskbar=false;Topmost=true;Background=Brushes.Transparent;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Content=card;UseLayoutRounding=true;
        card.SizeChanged+=(_,e)=>card.Clip=new RectangleGeometry(new Rect(e.NewSize),corner,corner);
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(this,TextHintingMode.Fixed);
        IsHitTestVisible=input;
        Closed+=(_,_)=>{StopFrames();pane.Dispose();};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){StopFrames();pane.Hide();}};
    }
    void StartFrames(){
        if(animating)return;
        animating=true;CompositionTarget.Rendering+=RenderFrame;
    }
    void StopFrames(){
        if(!animating)return;
        animating=false;CompositionTarget.Rendering-=RenderFrame;
    }
    void FinishClose(){
        StopFrames();
        if(Reuse)Hide();else Close();
    }
    void RenderFrame(object? sender,EventArgs args){
        if(!animating || !IsVisible){StopFrames();return;}
        slide.Advance();
        bool done=slide.Finished || !PanelEntrance.Enabled(GlassMenu.Motion);
        if(done && slide.Closing){FinishClose();return;}
        if(done)StopFrames();
        int y=done?py:py+slide.Pixels(dpi);
        card.Opacity=done?1:slide.Opacity;
        if(y==appliedY)return;
        appliedY=y;
        SetWindowPos(handle,0,px,y,0,0,SWP_NOZORDER|SWP_NOACTIVATE|1);
        if(!pane.Place(handle,px,y,pw,ph,dpi,corner*dpi))card.Background=CardSkin.Flat;
    }
    internal void Prepare(){
        if(placed)return;
        new WindowInteropHelper(this).EnsureHandle();placed=true;
        card.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        card.Arrange(new Rect(card.DesiredSize));
        card.UpdateLayout();
        // Build the compositor tree off the click path. Neither HWND is
        // visible until Present assigns the actual monitor and anchor.
        if(Reuse && Application.Current is App){
            var s=VisualTreeHelper.GetDpi(this).DpiScaleX;
            if(!pane.Prepare(0,0,(int)Math.Round(card.ActualWidth*s),(int)Math.Round(card.ActualHeight*s),s,corner*s))
                throw new IOException("quick glass preload");
        }
    }
    [DllImport("user32.dll")]static extern nint SetWindowLongPtrW(nint h,int i,nint value);
    protected override void OnSourceInitialized(EventArgs e){
        base.OnSourceInitialized(e);
        handle=new WindowInteropHelper(this).Handle;
        CapsuleGlass.ClearSystemBackdrop(handle);
        long style=GetWindowLongPtrW(handle,-20).ToInt64()|WS_EX_TOOLWINDOW;
        if(!input)style|=WS_EX_NOACTIVATE|0x20;
        SetWindowLongPtrW(handle,-20,(nint)style);
    }
    public void Retreat(){
        if(Retiring || !IsVisible)return;
        if(!PanelEntrance.Enabled(GlassMenu.Motion)){FinishClose();return;}
        slide.Play(true,animating);
        IsHitTestVisible=false;
        StartFrames();
    }
    public void Resume(){
        if(!Retiring)return;
        slide.Play(false,true);
        IsHitTestVisible=true;
        Activate();
    }
    // Menus and hints have no glyph outline. Use the existing one-shot brightness
    // probe, never a second glass layer. Quick Settings keeps its own 21 inks.
    internal readonly SolidColorBrush MenuInk=new(Colors.White);
    internal readonly SolidColorBrush MenuAccent=new(Color.FromRgb(160,228,255));
    async void ReadMenuTone(int x,int y,int w,int h){
        try{
            var bits=await System.Threading.Tasks.Task.Run(()=>QuickContrast.Sample(x,y,w,h));
            if(bits==null || !IsVisible || Retiring || card.Background==CardSkin.Flat)return;
            if(System.Numerics.BitOperations.PopCount(bits.Value)>=11){
                MenuInk.Color=Color.FromRgb(7,10,15);
                MenuAccent.Color=Color.FromRgb(0,69,94);
            }
        }catch(Exception){/* Keep the default ink if sampling fails. */}
    }
    public void Present(Desk monitor,int cx,int edgeY,bool hint){
        var s=monitor.Scale;
        double maxW=monitor.Width/s-22;
        int head=monitor.Top+monitor.Px(10),limit=monitor.Bottom-monitor.Px(73);
        int bottom=Math.Clamp(edgeY-monitor.Px(9),head+1,limit);
        card.Measure(new Size(maxW,(limit-head)/s));
        // Include fractional glyph bearings at 100% and 150% DPI so a short
        // one-line hint is not trimmed by WPF after text pixel snapping.
        Width=Math.Min(maxW,Math.Ceiling(card.DesiredSize.Width)+(hint?6:0));
        Height=Math.Min((limit-head)/s,Math.Ceiling(card.DesiredSize.Height));
        int width=monitor.Px(Width),height=monitor.Px(Height),padding=monitor.Px(9);
        int x=Math.Clamp(cx-width/2,monitor.X+padding,monitor.Right-width-padding);
        int y=bottom-height;
        if(y<head)y=Math.Clamp(edgeY+padding,head,Math.Max(head,limit-height));
        bool animate=input && PanelEntrance.Enabled(GlassMenu.Motion);
        IsHitTestVisible=input;
        px=x;py=y;pw=width;ph=height;dpi=s;
        if(!Reuse && !SystemParameters.HighContrast)ReadMenuTone(x,y,width,height);
        if(animate)y+=PanelEntrance.Offset(s,0);
        appliedY=y;card.Opacity=animate?.42:1;
        Left=x/s;Top=y/s;
        if(!placed){new WindowInteropHelper(this).EnsureHandle();placed=true;}
        SetWindowPos(handle,-1,x,y,width,height,SWP_NOACTIVATE);
        if(!pane.Place(handle,x,y,width,height,s,s*corner))card.Background=CardSkin.Flat;
        if(!IsVisible)Show();
        SetWindowPos(handle,-1,x,y,width,height,SWP_NOACTIVATE|0x40);
        if(input)Activate();
        // Time the motion from when the window is drawable, not from the
        // start of initial WPF layout / compositor device creation.
        if(animate && IsVisible && !Retiring){slide.Play(false);StartFrames();}
    }
}

internal sealed class GlassTip:IDisposable {
    CardWindow? window;
    public bool IsOpen=>window?.IsVisible==true;
    public void Show(Desk desk,string text,int anchorX,int barTop){
        Hide();
        var label=CardSkin.Text(text,14);
        label.MaxWidth=Math.Min(320,desk.Width/desk.Scale-54);
        window=new CardWindow(CardSkin.Surface(label,new CornerRadius(21),new Thickness(16,9,16,9.5),true),false);
        label.Foreground=window.MenuInk;
        window.Present(desk,anchorX,barTop,true);
    }
    public void Hide(){
        if(window==null)return;
        var old=window;window=null;old.Close();
    }
    public void Dispose()=>Hide();
}

// The ToolStrip data model retains checked state and actions. Windows never
// shows its default opaque WinForms menu: mouse, keyboard and focus stay here.
internal static class GlassMenu {
    internal static bool Motion=true,Liquid=true;
    static CardWindow? active;
    static Forms.ContextMenuStrip? source;
    public static bool IsOpen=>active is {Retiring:false};
    public static bool IsFor(Forms.ContextMenuStrip? owner)=>owner!=null && owner==source && IsOpen;
    public static bool DismissSame(Forms.ContextMenuStrip? owner){
        // The outside-down guard may already have started the animation by
        // the time the dock receives the matching right-button release.
        if(owner==null || owner!=source || active==null)return false;
        active.Retreat();return true;
    }
    public static bool Resume(Forms.ContextMenuStrip? owner){
        if(owner==null || owner!=source || active is not {Retiring:true} menu)return false;
        menu.Resume();return true;
    }
    public static void Dismiss(Forms.ContextMenuStrip? owner=null){
        if(owner!=null && owner!=source)return;
        active?.Retreat();
    }
    static string Symbol(string label,bool toggle,bool on){
        if(toggle)return on?"\uE73E":"\uECCA";
        if(label.StartsWith("关闭") || label.StartsWith("退出"))return "\uE8BB";
        if(label.Contains("设置"))return "\uE713";
        if(label.Contains("暂停"))return "\uE769";
        if(label.Contains("恢复"))return "\uE768";
        if(label.Contains("Windows")||label.Contains("窗口"))return "\uE7F4";
        return "\uE8A7";
    }
    public static void Show(Forms.ContextMenuStrip model,int anchorY=int.MaxValue){
        if(DismissSame(model))return;
        Dismiss();
        var point=Forms.Cursor.Position;
        var monitor=MonitorFromPoint(new POINT{X=point.X,Y=point.Y},2);
        var screen=Desk.List();
        if(screen.Length==0)return;
        var desk=screen.FirstOrDefault(m=>m.Monitor==monitor,screen[0]);
        var stack=new StackPanel{Width=Math.Min(desk.Width/desk.Scale-50,252)};
        var scroll=new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            MaxHeight=Math.Max(48,(desk.Bottom-desk.Top)/desk.Scale-110),Focusable=false};
        var window=new CardWindow(CardSkin.Surface(scroll,new CornerRadius(32,32,30,30),new Thickness(5,9,6,9)),true);
        scroll.Resources["InkText"]=CapsuleGlass.RailInk(window.MenuInk);
        scroll.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary{Source=new System.Uri("/TideDock.Panels;component/GlassRails.xaml",System.UriKind.Relative)});
        active=window;source=model;
        var rows=new List<(Border Row,Forms.ToolStripItem Item)>();
        int selected=-1;
        void Highlight(int slot,bool scrollTo=false){
            if(slot==selected)return;
            if(selected>=0)rows[selected].Row.Background=Brushes.Transparent;
            selected=slot;
            if(slot>=0){
                var element=rows[slot].Row;element.Background=CardSkin.Glow;
                if(scrollTo)element.BringIntoView();
            }
        }
        void Run(Forms.ToolStripItem item){
            if(active!=window || window.Retiring || !item.Enabled)return;
            Dismiss();
            try{item.PerformClick();}catch(Exception e){App.Log("menu "+e.GetType().Name);}
        }
        foreach(Forms.ToolStripItem item in model.Items){
            if(!item.Available)continue;
            if(item is Forms.ToolStripSeparator){
                stack.Children.Add(new Border{Height=1,Background=CardSkin.Separator,Margin=new Thickness(11,5,11,5)});
                continue;
            }
            var label=item.Text??"";
            bool check=item is Forms.ToolStripMenuItem{Checked:true};
            bool toggle=item.Tag is true;
            var icon=CardSkin.Text(item.Enabled?Symbol(label,toggle,check):"\uE909",item.Enabled?13:15,check||!item.Enabled?window.MenuAccent:window.MenuInk);
            icon.FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            icon.Width=30;icon.TextAlignment=TextAlignment.Center;
            if(toggle && !check)icon.Opacity=.5;
            var txt=CardSkin.Text(label,item.Enabled?13.5:12.5,window.MenuInk);
            if(!item.Enabled)txt.FontWeight=FontWeights.SemiBold;
            txt.Margin=new Thickness(5,0,0,0);
            var content=new DockPanel{LastChildFill=true};
            DockPanel.SetDock(icon,Dock.Left);content.Children.Add(icon);content.Children.Add(txt);
            var row=new Border{Child=content,Height=34,Padding=new Thickness(5,0,7,0),Background=Brushes.Transparent,CornerRadius=new CornerRadius(12)};
            System.Windows.Automation.AutomationProperties.SetName(row,label);
            stack.Children.Add(row);
            if(!item.Enabled)continue;
            int slot=rows.Count;rows.Add((row,item));
            row.Cursor=Cursors.Hand;
            row.MouseEnter+=(_,_)=>Highlight(slot);
            row.MouseLeave+=(_,_)=>{if(selected==slot)Highlight(-1);};
            row.MouseLeftButtonUp+=(_,e)=>{e.Handled=true;Run(item);};
        }
        bool keyboard=false;
        window.PreviewKeyDown+=(_,e)=>{
            keyboard=true;
            if(e.Key==Key.Escape){e.Handled=true;Dismiss();return;}
            if(rows.Count==0)return;
            if(e.Key is Key.Up or Key.Down or Key.Home or Key.End){
                int index=e.Key switch{Key.Home=>0,Key.End=>rows.Count-1,Key.Down=>(selected+1)%rows.Count,
                    _=>selected<=0?rows.Count-1:selected-1};
                Highlight(index,true);e.Handled=true;
            }else if(e.Key is Key.Enter or Key.Space && selected>=0){e.Handled=true;Run(rows[selected].Item);}
        };
        window.Deactivated+=(_,_)=>window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            if(active==window && !window.IsActive)Dismiss();
        }));
        window.MouseRightButtonUp+=(_,_)=>Dismiss();
        window.Closed+=(_,_)=>{if(active==window){active=null;source=null;}};
        try{window.Present(desk,point.X,Math.Min(anchorY,point.Y),false);}
        catch{Dismiss();throw;}
        // A notification-area click can leave the OS in the foreground.
        // If focus was denied, dismiss on the next outside click as well.
        var guard=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(65)};
        long outside=0;
        bool entered=false;
        var previous=point;
        guard.Tick+=(_,_)=>{
            if(window!=active){guard.Stop();return;}
            if(window.Retiring){outside=0;entered=false;return;}
            var pt=Forms.Cursor.Position;
            bool inside=GetWindowRect(new WindowInteropHelper(window).Handle,out var r)
                && pt.X>=r.Left && pt.X<r.Right && pt.Y>=r.Top && pt.Y<r.Bottom;
            if(previous!=pt){keyboard=false;previous=pt;}
            if(inside){outside=0;entered=true;}
            else if(outside==0)outside=Environment.TickCount64;
            if(Keyboard.IsKeyDown(Key.Escape) || !inside &&
               (Forms.Control.MouseButtons!=Forms.MouseButtons.None ||
                (!keyboard && Environment.TickCount64-outside>(entered?550:2200)) ||
                (!window.IsActive && Environment.TickCount64-outside>950)))Dismiss();
        };
        window.Closed+=(_,_)=>guard.Stop();guard.Start();
    }
}
