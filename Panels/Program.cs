global using System.IO;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Controls.Primitives;
global using System.Windows.Media;
global using System.Windows.Media.Imaging;
global using System.Windows.Input;
global using System.Windows.Threading;
global using System.Windows.Automation;
global using System.Diagnostics;
global using static TideDock.Panels.StyleBook;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using TideDock.Views;
using Microsoft.Win32;

namespace TideDock.Panels;

public sealed partial class DesktopPanel:Window {
    readonly StyleBook book=new();
    readonly List<Material> layers=[];
    bool liquid=true;
    public bool LiquidGlass {
        get=>liquid;
        set{
            if(value==liquid||dead)return;
            liquid=value;
            UpdateInk();
            foreach(var layer in layers)layer.Finish(value);
            if(IsLoaded)LayoutGlass();
        }
    }
    readonly Grid stage=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly TextBlock message=new();
    bool dark;
    internal static string ThemeKey(int index)=>index is 1 or 2?"SystemUsesLightTheme":"AppsUseLightTheme";
    bool SystemDark(){
        try{return Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",ThemeKey(page),1),0);}
        catch{return dark;}
    }
    void ApplyTheme(bool night){
        if(dead||night==dark)return;
        dark=night;UpdateInk();
        foreach(var layer in layers)layer.UpdateTheme(dark);
    }
    readonly bool clear=!SystemParameters.HighContrast&&Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),1);
    long hideAt;
    readonly int page;
    readonly Action<int> openPanel;
    bool dead,scheduled;
    Action<Key>? fileKey;
    nint handle;
    readonly SolidColorBrush Ink=new(),Soft=new(),Line=new(),Hover=new(),Accent=new();
    readonly SolidColorBrush folderInk=new(),dateInk=new(),selection=new();
    readonly SolidColorBrush liquidFace=new(),hit=new();
    // Shared per window, not across windows. Live search and recycled rows keep
    // their bindings, scroll offsets, selected item and caret on a mode change.
    readonly SolidColorBrush card=new(),fieldFill=new(),selectedTab=new();
    Brush Card=>card;
    void UpdateInk(){
        bool classic=clear&&!liquid;
        // Keep references stable for already-realized controls and recycled rows.
        bool plainStart=page==1;
        if(plainStart)nextInkCheck=0;
        UpdatePowerInk();
        Ink.Color=Solid(dark?"#FFFFFF":plainStart?"#080B10":"#0B1017");
        Soft.Color=Solid(dark?"#EDF3FA":plainStart?"#1D2530":"#27313D");
        Line.Color=Solid(dark?"#22FFFFFF":"#16000000");
        Hover.Color=Solid(dark?"#16FFFFFF":"#10000000");
        Accent.Color=Solid(dark?"#96EBFF":"#004762");
        folderInk.Color=Solid(dark?"#FFDA83":"#784604");
        dateInk.Color=Solid(dark?"#10212B":"#FFFFFF");
        selection.Color=Solid(dark?"#17689D":"#A0DDF5");
        // Non-zero alpha only on interactive targets: layered windows pass
        // fully transparent pixels through to the desktop, even over buttons.
        hit.Color=clear?Color.FromArgb(1,0,0,0):Colors.Transparent;
        // The native backplate already has the capsule wash. A second
        // theme-colored veil here would turn it into an opaque-looking sheet.
        liquidFace.Color=clear?Colors.Transparent:Solid(dark?"#1C222A":"#F6F6F6");
        string panel=dark?"#12FFFFFF":"#65FFFFFF";
        string field=dark?"#20080B0F":"#20FFFFFF";
        if(classic){
            if(page==2)panel="#00000000";
            if(page==1){
                var search=book.Get("Start","Border#TaskbarSearchBackground");
                field=Attr(search["Background"],"TintColor","#15000000");
                var more=book.Get("Start","Button#ShowAllAppsButton > ContentPresenter","Normal",dark);
                panel=Attr(more.GetValueOrDefault("Background",""),"TintColor","#15C0C0C0");
            }
            if(page==0)field="#00000000";
        }
        string fill=book.Get("Explorer","TabViewItem > Grid#LayoutRoot > Canvas > Microsoft.UI.Xaml.Shapes.Path#SelectedBackgroundPath")["Fill"];
        static Color Solid(string value)=>((SolidColorBrush)B(value)).Color;
        selectedTab.Color=Solid(classic||dark?fill:"#B5FFFFFF");
        // The shared search/address editor already sits on a full glass
        // surface. Keep a hit target, not a second white or tinted rectangle.
        fieldFill.Color=clear?hit.Color:Solid(field);card.Color=Solid(panel);
        if(albumBase!=null)albumBase.Background=classic?Clear:albumGradient;
    }
    Grid? albumBase;
    Brush? albumGradient;
    static readonly FontFamily Symbols=new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static readonly FontFamily Body=new("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
    static readonly SolidColorBrush Clear=Brushes.Transparent;
    static readonly Dictionary<string,Brush> colors=[];
    static Brush B(string val){
        if(!colors.TryGetValue(val,out var brush)){brush=(Brush)new BrushConverter().ConvertFromInvariantString(val)!;brush.Freeze();colors[val]=brush;}
        return brush;
    }
    static T Put<T>(Panel parent,T item,int column=0,int row=0)where T:UIElement{
        Grid.SetColumn(item,column);Grid.SetRow(item,row);parent.Children.Add(item);return item;
    }
    static Grid Box(string cols="*",string rows="*"){
        var g=new Grid();
        GridLength SizeOf(string s)=>s switch{"*"=>new GridLength(1,GridUnitType.Star),"a"=>GridLength.Auto,_=>new GridLength(Number(s))};
        foreach(string s in cols.Split(' '))g.ColumnDefinitions.Add(new(){Width=SizeOf(s)});
        foreach(string s in rows.Split(' '))g.RowDefinitions.Add(new(){Height=SizeOf(s)});
        return g;
    }
    static StackPanel Row()=>new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    static T Pad<T>(T e,double l,double t,double r,double b)where T:FrameworkElement{e.Margin=new(l,t,r,b);return e;}
    static Border Tile(UIElement? content,Brush? bg=null,double corner=7,double pad=0,Brush? edge=null)=>new(){
        Child=content,Background=bg??Clear,CornerRadius=new(corner),Padding=new(pad),BorderThickness=new(edge==null?0:1),BorderBrush=edge};
    TextBlock Txt(string s,double size=14,Brush? color=null,bool bold=false){
        var t=new TextBlock{Text=s,FontFamily=Body,FontSize=Math.Max(12.5,size),
            Foreground=color??Ink,VerticalAlignment=VerticalAlignment.Center,FontWeight=bold?FontWeights.SemiBold:FontWeights.Medium,TextTrimming=TextTrimming.CharacterEllipsis};
        return t;
    }
    TextBlock Glyph(string s,double size=16,Brush? color=null){var t=Txt(s,size,color);t.FontFamily=Symbols;t.FontWeight=FontWeights.Normal;t.HorizontalAlignment=HorizontalAlignment.Center;return t;}
    ScrollViewer Scroll(UIElement p)=>new(){Content=p,Background=hit,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,PanningMode=PanningMode.VerticalOnly};
    static readonly ControlTemplate Plain=MakeTemplate();
    static ControlTemplate MakeTemplate(){
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Stretch);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Stretch);
        var surface=new FrameworkElementFactory(typeof(Border));
        surface.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Button.BackgroundProperty));
        surface.AppendChild(presenter);
        return new ControlTemplate(typeof(Button)){VisualTree=surface};
    }
    const string StartRow="ListViewItem > Grid#ContentBorder";
    const string StartTile="Border#ContentBorder > Grid#DroppedFlickerWorkaroundWrapper > Border";
    Button Btn(UIElement child,string label,Action action,double width=0,double height=36,Brush? normal=null,string? reveal=null){
        var wrap=Tile(child,normal,6,0,Clear);
        var b=new Button{Template=Plain,Background=hit,Content=wrap,Height=height,Focusable=true,Cursor=Cursors.Hand};
        if(width>0)b.Width=width;
        AutomationProperties.SetName(b,label);
        if(label!=""){
            var tipText=Txt(label,12.5,Brushes.White);tipText.MaxWidth=380;tipText.Effect=null;
            b.ToolTip=new ToolTip{Content=tipText,Placement=PlacementMode.Bottom,VerticalOffset=4,HasDropShadow=false};
            ToolTipService.SetInitialShowDelay(b,600);ToolTipService.SetShowDuration(b,2700);
        }
        b.Click+=(_,_)=>{try{action();}catch(Exception ex){Note(ex.Message);}};
        var radial=new RadialGradientBrush{MappingMode=BrushMappingMode.Absolute,RadiusX=98,RadiusY=98};
        radial.GradientStops.Add(new(dark?Colors.White:Colors.Gray,0));
        radial.GradientStops.Add(new(Colors.Transparent,1));
        radial.Center=radial.GradientOrigin=new Point(-250,-250);
        var edge=radial.Clone();
        void Paint(){
            var state=b.IsPressed?"Pressed":b.IsMouseOver||b.IsKeyboardFocused?"PointerOver":"Normal";
            wrap.BorderBrush=b.IsKeyboardFocused?Accent:Clear;
            wrap.Background=state=="Normal"?normal??Clear:state=="Pressed"?Card:Hover;
            if(reveal!=null){
                radial.GradientStops[0].Color=edge.GradientStops[0].Color=dark?Colors.White:Colors.Gray;
                var r=book.Get("Start",reveal,state,dark);
                if(r.TryGetValue("CornerRadius",out var radius))wrap.CornerRadius=new(Number(radius));
                if(r.TryGetValue("Background",out var bg)&&bg.Contains("RevealBorderBrush")){
                    radial.Opacity=Number(Attr(bg,"Opacity","0.2"))*.14;
                    wrap.Background=radial;
                }
                if(r.TryGetValue("BorderBrush",out var border)&&!b.IsKeyboardFocused){
                    edge.Opacity=Number(Attr(border,"Opacity","0.4"))*.75;
                    wrap.BorderBrush=edge;
                }
            }
        }
        if(reveal!=null)b.MouseMove+=(_,e)=>{var p=e.GetPosition(wrap);edge.Center=edge.GradientOrigin=radial.GradientOrigin=radial.Center=p;};
        b.MouseEnter+=(_,_)=>Paint();b.MouseLeave+=(_,_)=>{edge.Center=edge.GradientOrigin=radial.GradientOrigin=radial.Center=new Point(-250,-250);Paint();};b.IsKeyboardFocusedChanged+=(_,_)=>Paint();
        b.PreviewMouseLeftButtonDown+=(_,_)=>Dispatcher.BeginInvoke(Paint);
        b.PreviewMouseLeftButtonUp+=(_,_)=>Dispatcher.BeginInvoke(Paint);
        Paint();return b;
    }
    Button Tool(string icon,string label,Action click,double width=38)=>Btn(Glyph(icon),label,click,width);
    Grid Label(string icon,string caption,bool selected=false){
        var g=Box("36 *");Put(g,Glyph(icon,16,selected?Accent:Ink));Put(g,Txt(caption,13.5),1);return g;
    }
    TextBox Field(Panel parent,string hint,int col=0,int row=0,string initial="",double radius=7){
        var g=Box("36 * 32");Put(g,Glyph("\uE721",15,Soft));
        var f=new TextBox{Template=(ControlTemplate)FindResource("GlassEdit"),Text=initial,BorderThickness=new(0),Foreground=Ink,Background=Clear,FontFamily=Body,FontSize=14,FontWeight=FontWeights.Medium,SelectionBrush=selection,SelectionOpacity=.92,
            VerticalContentAlignment=VerticalAlignment.Center,CaretBrush=Ink,SelectionTextBrush=Ink,Padding=new(0),FocusVisualStyle=null};
        g.Background=hit;
        AutomationProperties.SetName(f,hint);
        var ph=Put(g,Txt(hint,14,Soft),1);ph.IsHitTestVisible=false;f.Tag=ph;
        Put(g,f,1);
        var clear=Put(g,Tool("\uE711","清空",()=>{f.Clear();f.Focus();},30),2);
        var frame=Put(parent,Tile(g,fieldFill,radius,0,Clear),col,row);
        g.Loaded+=(_,_)=>{searchRows.Add(g);nextInkCheck=0;};
        g.Unloaded+=(_,_)=>searchRows.Remove(g);
        var underline=Put(g,new Border{Height=1,Background=Line,Margin=new(6,0,6,0),
            CornerRadius=new(1),VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false});
        Grid.SetColumnSpan(underline,3);
        frame.Height=38;frame.VerticalAlignment=VerticalAlignment.Center;
        void ShowHint(){ph.Visibility=f.Text.Length==0?Visibility.Visible:Visibility.Collapsed;clear.Visibility=f.Text.Length==0?Visibility.Collapsed:Visibility.Hidden;}
        f.TextChanged+=(_,_)=>ShowHint();ShowHint();
        void FocusLine(){
            underline.Background=f.IsKeyboardFocusWithin?Accent:frame.IsMouseOver?Soft:Line;
            underline.Height=f.IsKeyboardFocusWithin?2:1;
        }
        frame.MouseEnter+=(_,_)=>FocusLine();frame.MouseLeave+=(_,_)=>FocusLine();
        f.IsKeyboardFocusWithinChanged+=(_,_)=>FocusLine();
        return f;
    }
    Border Pane(UIElement content,Spec spec){
        var edge=Line;
        var p=Tile(content,liquidFace,spec.Radius,0,clear?edge:null);
        if(clear){
            var layer=new Material(p,spec);
            layer.Finish(liquid);layers.Add(layer);
        }
        return p;
    }
    void Note(string text){
        message.Text=text;message.Visibility=Visibility.Visible;hideAt=Environment.TickCount64+2800;
        if(page==0)FileReveal(message);
    }
    void Open(string path){
        try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}
        catch{Note("未能打开此项目，请检查文件或应用是否还在。");}
    }
    void ArrangeGlass(){
        if(dead||!IsLoaded||scheduled)return;
        scheduled=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render,()=>{
            if(!scheduled)return;
            LayoutGlass();
        });
    }
    void LayoutGlass(){
        scheduled=false;
        if(dead||handle==0)return;
        foreach(var l in layers)if(WindowState==WindowState.Minimized||!IsVisible)l.Hide();else l.Move(handle,dark);
    }
    void ReleaseLayers(){
        foreach(var l in layers)l.Dispose();layers.Clear();stage.Children.Clear();
    }
    static readonly string[] Titles=["文件","开始","通知"];
    // Only the free space in the first row is a drag target.
    void DragGrip(Grid row,int moveColumn){
        var grip=Put(row,new Border{Background=hit,Cursor=Cursors.SizeAll,MinWidth=32},moveColumn);
        grip.MouseLeftButtonDown+=(_,e)=>{
            if(e.LeftButton==MouseButtonState.Pressed&&Mouse.LeftButton==MouseButtonState.Pressed){
                e.Handled=true;StopEntrance(true);DragMove();
            }
        };
    }
    readonly DispatcherTimer leaveWatch=new(){Interval=TimeSpan.FromMilliseconds(45)};
    bool entered;
    long outsideSince;
    [StructLayout(LayoutKind.Sequential)] struct CursorPoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] struct Bounds{public int L,T,R,B;}
    [DllImport("user32.dll")]static extern bool GetCursorPos(out CursorPoint p);
    [DllImport("user32.dll")]static extern bool GetWindowRect(nint window,out Bounds rect);
    // Use the full panel rectangle (including the gaps between notification panes).
    // The pointer starts on the dock, not necessarily inside the new window.
    internal bool LeaveDue(bool inside,bool busy,long now){
        if(inside)entered=true;
        if(!entered||inside||busy){outsideSince=0;return false;}
        if(outsideSince==0)outsideSince=now;
        return now-outsideSince>=180;
    }
    Int32Rect? startAnchor;
    internal static bool OverStart(Int32Rect button,int panelBottom,int x,int y)=>
        x>=button.X && x<button.X+button.Width && y>=Math.Min(panelBottom,button.Y) && y<button.Y+button.Height;
    void WatchPointer(){
        // A fully occluded surface can stop receiving rendering callbacks.
        if(IsDismissing){EnterFrame(null,EventArgs.Empty);return;}
        if(dead||!IsVisible||WindowState!=WindowState.Normal||handle==0||
           !GetCursorPos(out var p)||!GetWindowRect(handle,out var r))return;
        bool inside=p.X>=r.L&&p.X<r.R&&p.Y>=r.T&&p.Y<r.B;
        if(page==0&&filePreviewKey!=null&&IsActive){outsideSince=0;return;}
        if(startAnchor is {} button && OverStart(button,r.B,p.X,p.Y))inside=true;
        bool busy=Mouse.Captured!=null||Mouse.LeftButton==MouseButtonState.Pressed||
            Mouse.RightButton==MouseButtonState.Pressed||Mouse.MiddleButton==MouseButtonState.Pressed;
        long now=Environment.TickCount64;
        if(LeaveDue(inside,busy,now))Dismiss();
        else if(clear && now>=nextInkCheck && !entering && !PowerOpen &&
                (page==1||searchRows.Count!=0))RefreshStartInk(r,now);
    }
    void BuildPanel(){
        int i=page;
        Title="潮汐坞 · "+Titles[i];fileKey=null;reload=null;ReleaseLayers();
        var area=SystemParameters.WorkArea;
        double maxW=Math.Max(640,area.Width-48), maxH=Math.Max(500,area.Height-48);
        double cx=IsLoaded?Left+Width/2:area.Left+area.Width/2,cy=IsLoaded?Top+Height/2:area.Top+area.Height/2;
        double w=i switch{1=>742,2=>814,_=>1052},h=692;
        double zoom=Math.Min(1,Math.Min(maxH/h,maxW/w));
        stage.Width=w;stage.Height=h;Width=Math.Round(w*zoom);Height=Math.Round(h*zoom);
        Left=cx-Width/2;Top=cy-Height/2;
        FrameworkElement view;
        try{view=i switch{0=>FilesPage(),1=>StartPage(),2=>NotificationsPage(),_=>throw new ArgumentOutOfRangeException(nameof(i))};}
        catch(Exception ex){
            foreach(var layer in layers)layer.Dispose();layers.Clear();
            view=Pane(Pad(Txt("该面板未能加载 · "+ex.GetType().Name),30,30,30,30),book.Frost(8));
        }
        Put(stage,view);
        message.Visibility=Visibility.Collapsed;
        Put(stage,message);
        ArrangeGlass();
    }
    readonly Action openNotifications;
    public DesktopPanel(int index,Action nativeNotifications,Action<int> openPanel){
        if((uint)index>=Titles.Length)throw new ArgumentOutOfRangeException(nameof(index));
        page=index;dark=SystemDark();this.openPanel=openPanel;UpdateInk();
        openNotifications=nativeNotifications;
        Resources["InkText"]=CapsuleGlass.RailInk(Ink);
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/TideDock.Panels;component/Scroll.xaml",UriKind.Relative)});
        Background=Clear;WindowStyle=WindowStyle.None;AllowsTransparency=true;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;
        UseLayoutRounding=true;TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
        Content=new Viewbox{Child=stage,Stretch=Stretch.Fill};
        message.HorizontalAlignment=HorizontalAlignment.Center;message.VerticalAlignment=VerticalAlignment.Bottom;
        message.Margin=new(0,0,0,22);message.Padding=new(14,9,14,9);message.MaxWidth=550;message.Foreground=Brushes.White;message.Background=B("#F0222630");
        message.FontFamily=Body;message.FontSize=14;message.TextTrimming=TextTrimming.CharacterEllipsis;
        if(page==0){
            message.Height=33;message.Padding=new(10,5,10,5);message.Margin=new(0,0,16,2);
            message.Foreground=Accent;message.Background=Clear;message.HorizontalAlignment=HorizontalAlignment.Right;
            message.IsHitTestVisible=false;message.MaxWidth=438;
        }
        SourceInitialized+=(_,_)=>{
            handle=new WindowInteropHelper(this).Handle;
            CapsuleGlass.ClearSystemBackdrop(handle);
        };
        Loaded+=(_,_)=>LayoutGlass();
        IsVisibleChanged+=(_,_)=>{
            entered=false;outsideSince=0;
            if(IsVisible){nextInkCheck=0;ApplyTheme(SystemDark());timer.Start();leaveWatch.Start();ArrangeGlass();}
            else{stopFiles?.Invoke();ClosePower(false);StopEntrance();leaveWatch.Stop();timer.Stop();foreach(var layer in layers)layer.Hide();}
            if(IsVisible && page==0)resumeFiles?.Invoke();
        };
        leaveWatch.Tick+=(_,_)=>WatchPointer();
        MouseEnter+=(_,_)=>{if(IsVisible){entered=true;outsideSince=0;}};
        Deactivated+=(_,_)=>{
            int ticket=placement;
            if(!dead && WindowState==WindowState.Normal)
                Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{if(!dead&&!IsActive&&IsVisible&&ticket==placement)Dismiss();});
        };
        Activated+=(_,_)=>ArrangeGlass();LocationChanged+=(_,_)=>ArrangeGlass();StateChanged+=(_,_)=>ArrangeGlass();
        DpiChanged+=(_,_)=>ArrangeGlass();SizeChanged+=(_,_)=>ArrangeGlass();
        Closed+=(_,_)=>{dead=true;stopFiles?.Invoke();StopEntrance();leaveWatch.Stop();timer.Stop();ReleaseLayers();};
        timer.Tick+=(_,_)=>{
            ApplyTheme(SystemDark());
            if(Environment.TickCount64>hideAt)message.Visibility=Visibility.Collapsed;
            if(page==2&&WindowState!=WindowState.Minimized)RefreshMedia();
        };
        PreviewKeyDown+=(_,e)=>{
            if(page==0 && e.Key==Key.P&&Keyboard.Modifiers==ModifierKeys.Control){if(!e.IsRepeat)OpenOmni();e.Handled=true;return;}
            if(page==0 && filePreviewKey?.Invoke(e)==true){e.Handled=true;return;}
            if(page==0 && e.Key==Key.F6){if(!e.IsRepeat)fileKey?.Invoke(Key.F6);e.Handled=true;return;}
            if(PowerOpen && PowerKey(e.Key,e.IsRepeat)){e.Handled=true;return;}
            if(page==0&&e.Key==Key.F5){fileKey?.Invoke(Key.F5);e.Handled=true;return;}
            if(page==0&&Keyboard.Modifiers==ModifierKeys.Control&&e.Key is Key.T or Key.W or Key.Tab or Key.L or Key.F or Key.K){
                fileKey?.Invoke(e.Key);e.Handled=true;
            }
            if(e.Key==Key.Escape){if(Keyboard.FocusedElement is TextBox entry&&entry.Text.Length>0)entry.Clear();else Dismiss();e.Handled=true;}
        };
        BuildPanel();
    }
    // Screen coordinates are physical pixels, including on monitors left of the primary.
    public static Int32Rect BatteryBounds(int left,int top,int width,int barY,double dpi,int clickX,double designW,double designH){
        int margin=(int)Math.Round(16*dpi),gap=(int)Math.Round(10*dpi);
        int roomW=Math.Max(1,width-2*margin),roomH=Math.Max(1,barY-gap-top-margin);
        double factor=Math.Min(dpi,Math.Min(roomW/designW,roomH/designH));
        int w=Math.Max(1,(int)Math.Round(designW*factor)),h=Math.Max(1,(int)Math.Round(designH*factor));
        int x=Math.Clamp(clickX-w/2,left+margin,left+margin+roomW-w);
        return new Int32Rect(x,barY-gap-h,w,h);
    }
    int placement;
    public void Present(int left,int top,int width,int height,double dpi,int? clickX=null,int? barY=null,
        Int32Rect? startButton=null,bool passive=false){
        if(dead)return;
        startAnchor=page==1?startButton:null;
        if(page==1 && (!IsVisible || IsDismissing))resetStart?.Invoke();
        ShowActivated=!passive;
        entered=false;outsideSince=0;
        if(IsDismissing && PanelEntrance.Enabled(MotionEnabled) &&
           enterX>=left && enterX<left+width && enterY>=top && enterY<top+height){
            ++placement;
            entered=startAnchor.HasValue;
            StartEntrance(enterX,enterY,enterScale);
            if(!passive)Activate();
            return;
        }
        StopEntrance();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        int index=page;
        double z=Math.Min(1,Math.Min((width/dpi-48)/stage.Width,(height/dpi-90)/stage.Height));
        Width=Math.Round(stage.Width*z);Height=Math.Round(stage.Height*z);
        int w=(int)Math.Round(Width*dpi),h=(int)Math.Round(Height*dpi);
        int x=left+(width-w)/2,y=top+(height-h)/2;
        if(index==1){x=left+Math.Min((width-w)/2,(int)(140*dpi));y=top+height-h-(int)(82*dpi);}
        if(index==2){x=left+width-w-(int)(22*dpi);y=top+height-h-(int)(82*dpi);}
        if(index==1 && clickX.HasValue && barY.HasValue){
            var bounds=BatteryBounds(left,top,width,barY.Value,dpi,clickX.Value,stage.Width,stage.Height);
            x=bounds.X;y=bounds.Y;w=bounds.Width;h=bounds.Height;
            Width=w/dpi;Height=h/dpi;
        }
        bool animate=!IsVisible && PanelEntrance.Enabled(MotionEnabled);
        if(animate){enterOffset=PanelEntrance.Offset(dpi,0);stage.Opacity=.42;}
        if(!IsVisible){Left=x/dpi;Top=(y+enterOffset)/dpi;Show();}
        if(startAnchor.HasValue)entered=true;
        int ticket=++placement;
        bool changed=Math.Abs(VisualTreeHelper.GetDpi(this).DpiScaleX-dpi)>.01;
        SetWindowPos(handle,0,x,y+enterOffset,w,h,0x10);
        // WPF can apply a scaled WM_DPICHANGED suggestion to already physical
        // dimensions. Finish the move on the target monitor before composition.
        if(changed)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{
            if(dead || !IsVisible || ticket!=placement || page!=index || WindowState!=WindowState.Normal)return;
            Width=w/dpi;Height=h/dpi;
            SetWindowPos(handle,0,x,y+enterOffset,w,h,0x14);
            UpdateLayout();LayoutGlass();
        });
        UpdateLayout();LayoutGlass();
        if(!passive){
            Activate();
            if(index==1)startSearch?.Focus();
        }
        if(animate && IsVisible)StartEntrance(x,y,dpi);
    }
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
}
