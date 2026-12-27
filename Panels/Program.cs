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
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using TideDock.Views;
using Microsoft.Win32;

namespace TideDock.Panels;

public sealed partial class DesktopPanel:Window {
    readonly StyleBook book=new();
    readonly List<Material> layers=[];
    readonly Grid stage=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly TextBlock message=new();
    readonly bool dark=Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1),0);
    readonly bool clear=!SystemParameters.HighContrast&&Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),1);
    long hideAt;
    int page=-1;
    bool dead,scheduled;
    Action<Key>? fileKey;
    nint handle;
    Brush Ink=>dark?Brushes.White:B("#0B1017");
    Brush Soft=>dark?B("#EDF3FA"):B("#27313D");
    Brush Line=>dark?B("#22FFFFFF"):B("#16000000");
    Brush Card=>dark?B("#12FFFFFF"):B("#65FFFFFF");
    Brush Hover=>dark?B("#16FFFFFF"):B("#10000000");
    Brush Accent=>B(dark?"#96EBFF":"#004762");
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
    static DropShadowEffect Shadow(Color color){
        var effect=new DropShadowEffect{Color=color,Opacity=.72,BlurRadius=2,ShadowDepth=0,Direction=270,RenderingBias=RenderingBias.Quality};
        effect.Freeze();return effect;
    }
    static readonly DropShadowEffect black=Shadow(Colors.Black),white=Shadow(Colors.White);
    TextBlock Txt(string s,double size=14,Brush? color=null,bool bold=false)=>new(){Text=s,FontFamily=Body,FontSize=Math.Max(12.5,size),
        Effect=bold||size>=16?(dark?black:white):null,Foreground=color??Ink,VerticalAlignment=VerticalAlignment.Center,FontWeight=bold?FontWeights.SemiBold:FontWeights.Medium,TextTrimming=TextTrimming.CharacterEllipsis};
    TextBlock Glyph(string s,double size=16,Brush? color=null){var t=Txt(s,size,color);t.FontFamily=Symbols;t.FontWeight=FontWeights.Normal;t.Effect=null;t.HorizontalAlignment=HorizontalAlignment.Center;return t;}
    static ScrollViewer Scroll(UIElement p)=>new(){Content=p,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,PanningMode=PanningMode.VerticalOnly};
    static readonly ControlTemplate Plain=MakeTemplate();
    static ControlTemplate MakeTemplate(){
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Stretch);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Stretch);
        return new ControlTemplate(typeof(Button)){VisualTree=presenter};
    }
    const string StartRow="ListViewItem > Grid#ContentBorder";
    const string StartTile="Border#ContentBorder > Grid#DroppedFlickerWorkaroundWrapper > Border";
    Button Btn(UIElement child,string label,Action action,double width=0,double height=36,Brush? normal=null,string? reveal=null){
        var wrap=Tile(child,normal,6,0,Clear);
        var b=new Button{Template=Plain,Content=wrap,Height=height,Focusable=true,Cursor=Cursors.Hand};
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
        var f=new TextBox{Text=initial,BorderThickness=new(0),Foreground=Ink,Background=Clear,FontFamily=Body,FontSize=14,FontWeight=FontWeights.Medium,SelectionBrush=B(dark?"#17689D":"#A0DDF5"),SelectionOpacity=.92,
            VerticalContentAlignment=VerticalAlignment.Center,CaretBrush=Ink,Padding=new(0),FocusVisualStyle=null};
        AutomationProperties.SetName(f,hint);
        var ph=Put(g,Txt(hint,14,Soft),1);ph.IsHitTestVisible=false;
        Put(g,f,1);
        var clear=Put(g,Tool("\uE711","清空",()=>{f.Clear();f.Focus();},30),2);
        var frame=Put(parent,Tile(g,dark?B("#70040C16"):B("#BEFFFFFF"),radius,0,Line),col,row);
        frame.Height=38;frame.VerticalAlignment=VerticalAlignment.Center;
        void ShowHint(){ph.Visibility=f.Text.Length==0?Visibility.Visible:Visibility.Collapsed;clear.Visibility=f.Text.Length==0?Visibility.Collapsed:Visibility.Hidden;}
        f.TextChanged+=(_,_)=>ShowHint();ShowHint();
        f.GotKeyboardFocus+=(_,_)=>frame.BorderBrush=Accent;f.LostKeyboardFocus+=(_,_)=>frame.BorderBrush=Line;
        return f;
    }
    Border Pane(UIElement content,Spec spec){
        var p=Tile(content,clear?IslandFinish.Fill(dark,true):B(dark?"#1C222A":"#F6F6F6"),spec.Radius,0,clear?IslandFinish.Rim:null);
        if(clear)layers.Add(new(p,spec));
        return p;
    }
    void Note(string text){message.Text=text;message.Visibility=Visibility.Visible;hideAt=Environment.TickCount64+2800;}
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
    static readonly string[] Titles=["文件","开始","通知","设置"];
    void ShowPage(int i){
        if(dead||page==i)return;
        page=i;Title="潮汐坞 · "+Titles[i];fileKey=null;reload=null;ReleaseLayers();
        var area=SystemParameters.WorkArea;
        double maxW=Math.Max(640,area.Width-48), maxH=Math.Max(500,area.Height-48);
        double cx=IsLoaded?Left+Width/2:area.Left+area.Width/2,cy=IsLoaded?Top+Height/2:area.Top+area.Height/2;
        double w=i switch{1=>742,2=>814,_=>1052},h=748;
        double zoom=Math.Min(1,Math.Min(maxH/h,maxW/w));
        stage.Width=w;stage.Height=h;Width=Math.Round(w*zoom);Height=Math.Round(h*zoom);
        Left=cx-Width/2;Top=cy-Height/2;
        var head=Box("a * a");
        var brand=Put(head,Row());
        Put(brand,Pad(new Image{Source=new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory,"TideDock.png"))),Width=25,Height=25},14,0,9,0));
        Put(brand,Txt("潮汐坞",14,Ink,true));
        var nav=Put(head,Row(),1);nav.HorizontalAlignment=HorizontalAlignment.Center;
        string[] signs=["\uE8B7","\uE80F","\uE7E7","\uE713"];
        for(int j=0;j<4;j++){
            int k=j;
            var contents=Label(signs[j],Titles[j],j==i);
            Put(nav,Pad(Btn(contents,Titles[j],()=>ShowPage(k),86,34,i==j?Hover:null),2,0,2,0));
            if(i==j)Put(contents,new Border{Background=Accent,Width=20,Height=2,CornerRadius=new(1),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(3,0,0,0)},1);
        }
        var sys=Put(head,Row(),2);Put(sys,Tool("\uE921","最小化",()=>WindowState=WindowState.Minimized,44));Put(sys,Tool("\uE8BB","关闭",Close,44));
        var top=Put(stage,Pane(head,book.Frost(IslandFinish.Corner)));
        top.Height=48;top.VerticalAlignment=VerticalAlignment.Top;
        top.MouseLeftButtonDown+=(_,e)=>{if(e.LeftButton==MouseButtonState.Pressed)DragMove();};
        FrameworkElement view;
        try{view=i switch{0=>FilesPage(),1=>StartPage(),2=>NotificationsPage(),_=>SettingsPage()};}
        catch(Exception ex){
            foreach(var layer in layers)layer.Dispose();layers.Clear();
            view=Pane(Pad(Txt("该面板未能加载 · "+ex.GetType().Name),30,30,30,30),book.Frost(8));
        }
        Put(stage,Pad(view,0,56,0,0));
        message.Visibility=Visibility.Collapsed;
        Put(stage,message);
        if(SystemParameters.ClientAreaAnimation)view.BeginAnimation(OpacityProperty,new DoubleAnimation(.6,1,TimeSpan.FromMilliseconds(145)){FillBehavior=FillBehavior.Stop});
        ArrangeGlass();
    }
    readonly Action openNotifications;
    public DesktopPanel(int index,Action nativeNotifications){
        openNotifications=nativeNotifications;
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/TideDock.Panels;component/Scroll.xaml",UriKind.Relative)});
        Background=Clear;WindowStyle=WindowStyle.None;AllowsTransparency=true;ResizeMode=ResizeMode.NoResize;
        UseLayoutRounding=true;TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        Content=new Viewbox{Child=stage,Stretch=Stretch.Fill};
        message.HorizontalAlignment=HorizontalAlignment.Center;message.VerticalAlignment=VerticalAlignment.Bottom;
        message.Margin=new(0,0,0,22);message.Padding=new(14,9,14,9);message.MaxWidth=550;message.Foreground=Brushes.White;message.Background=B("#F0222630");
        message.FontFamily=Body;message.FontSize=14;message.TextTrimming=TextTrimming.CharacterEllipsis;
        SourceInitialized+=(_,_)=>handle=new WindowInteropHelper(this).Handle;
        Loaded+=(_,_)=>LayoutGlass();
        IsVisibleChanged+=(_,_)=>{
            if(IsVisible){timer.Start();ArrangeGlass();}
            else{timer.Stop();foreach(var layer in layers)layer.Hide();}
        };
        Deactivated+=(_,_)=>{
            if(page is 1 or 2 && !dead && WindowState==WindowState.Normal)
                Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{if(!dead&&!IsActive&&IsVisible&&page is 1 or 2)Hide();});
        };
        Activated+=(_,_)=>ArrangeGlass();LocationChanged+=(_,_)=>ArrangeGlass();StateChanged+=(_,_)=>ArrangeGlass();
        DpiChanged+=(_,_)=>ArrangeGlass();SizeChanged+=(_,_)=>ArrangeGlass();
        Closed+=(_,_)=>{dead=true;timer.Stop();ReleaseLayers();};
        timer.Tick+=(_,_)=>{
            if(Environment.TickCount64>hideAt)message.Visibility=Visibility.Collapsed;
            if(page==2&&WindowState!=WindowState.Minimized)RefreshMedia();
        };
        PreviewKeyDown+=(_,e)=>{
            if(page==0&&e.Key==Key.F5){reload?.Invoke();e.Handled=true;}
            if(page==0&&Keyboard.Modifiers==ModifierKeys.Control&&e.Key is Key.T or Key.W or Key.Tab or Key.L or Key.F){
                fileKey?.Invoke(e.Key);e.Handled=true;
            }
            if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key>=Key.D1&&e.Key<=Key.D4){ShowPage(e.Key-Key.D1);e.Handled=true;}
            else if(e.Key==Key.Escape){if(Keyboard.FocusedElement is TextBox entry&&entry.Text.Length>0)entry.Clear();else Close();e.Handled=true;}
        };
        ShowPage(index);
    }
    // Screen coordinates are physical pixels, including on monitors left of the primary.
    internal static Int32Rect BatteryBounds(int left,int top,int width,int barY,double dpi,int clickX,double designW,double designH){
        int margin=(int)Math.Round(16*dpi),gap=(int)Math.Round(10*dpi);
        int roomW=Math.Max(1,width-2*margin),roomH=Math.Max(1,barY-gap-top-margin);
        double factor=Math.Min(dpi,Math.Min(roomW/designW,roomH/designH));
        int w=Math.Max(1,(int)Math.Round(designW*factor)),h=Math.Max(1,(int)Math.Round(designH*factor));
        int x=Math.Clamp(clickX-w/2,left+margin,left+margin+roomW-w);
        return new Int32Rect(x,barY-gap-h,w,h);
    }
    int placement;
    public void Present(int index,int left,int top,int width,int height,double dpi,int? clickX=null,int? barY=null){
        if(dead)return;
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        ShowPage(index);
        double z=Math.Min(1,Math.Min((width/dpi-48)/stage.Width,(height/dpi-90)/stage.Height));
        Width=Math.Round(stage.Width*z);Height=Math.Round(stage.Height*z);
        int w=(int)Math.Round(Width*dpi),h=(int)Math.Round(Height*dpi);
        int x=left+(width-w)/2,y=top+(height-h)/2;
        if(index==1){x=left+Math.Min((width-w)/2,(int)(140*dpi));y=top+height-h-(int)(82*dpi);}
        if(index==2){x=left+width-w-(int)(22*dpi);y=top+height-h-(int)(82*dpi);}
        if(index==3 && clickX.HasValue && barY.HasValue){
            var bounds=BatteryBounds(left,top,width,barY.Value,dpi,clickX.Value,stage.Width,stage.Height);
            x=bounds.X;y=bounds.Y;w=bounds.Width;h=bounds.Height;
            Width=w/dpi;Height=h/dpi;
        }
        if(!IsVisible){Left=x/dpi;Top=y/dpi;Show();}
        int ticket=++placement;
        bool changed=Math.Abs(VisualTreeHelper.GetDpi(this).DpiScaleX-dpi)>.01;
        SetWindowPos(handle,0,x,y,w,h,0x10);
        // WPF can apply a scaled WM_DPICHANGED suggestion to already physical
        // dimensions. Finish the move on the target monitor before composition.
        if(changed)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{
            if(dead || !IsVisible || ticket!=placement || page!=index || WindowState!=WindowState.Normal)return;
            Width=w/dpi;Height=h/dpi;
            SetWindowPos(handle,0,x,y,w,h,0x14);
            UpdateLayout();LayoutGlass();
        });
        UpdateLayout();LayoutGlass();Activate();
    }
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
}
