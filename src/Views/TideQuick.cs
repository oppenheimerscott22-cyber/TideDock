using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TideDock.Native;

namespace TideDock.Views;

// A separate, ordinary TideDock window. No Win+A surface, frame copy or
// native-window opacity changes. CardWindow owns the same glass as the dock.
internal sealed partial class TideQuick {
    static TideQuick? current;
    internal static bool Enabled=true;
    internal static bool Available=>Enabled && GlassMenu.Liquid && !SystemParameters.HighContrast &&
        Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),1);
    internal static bool Showing=>current?.window is {IsVisible:true,Retiring:false};
    internal static void Close(){if(Showing)current!.window.Retreat();}
    internal static void Release(){
        current?.window.Close();current=null;pendingInk=null;
    }
    internal static void Prime(){
        if(current!=null || !Available)return;
        try{
            var card=current=new TideQuick();
            card.window.Prepare();
            _=card.Sample(Environment.TickCount64,true);
        }catch(Exception ex){App.Log("quick preload "+ex.GetType().Name);Release();}
    }
    static Task<uint?>? pendingInk;
    static long pressedAt;
    // Start the one-shot brightness read on pointer-down. Waiting for a
    // desktop-to-CPU transfer must never stall the first animation frame.
    internal static void Press(Desk monitor,int anchor,int barY){
        if(!Available || Showing || monitor.Width<monitor.Px(384) || barY-monitor.Top<monitor.Px(410))return;
        int w=monitor.Px(362),h=monitor.Px(390),pad=monitor.Px(9);
        int x=Math.Clamp(anchor-w/2,monitor.X+pad,monitor.Right-w-pad);
        int y=Math.Min(barY-pad,monitor.Bottom-monitor.Px(73))-h;
        pressedAt=Environment.TickCount64;
        pendingInk=Task.Run(()=>QuickContrast.Sample(x,y,w,h));
    }
    int generation;
    async void Ink(){
        var work=pendingInk;pendingInk=null;
        if(work==null || Environment.TickCount64-pressedAt>900)return;
        int run=generation;
        try{
            var bits=await work;
            if(closed || generation!=run || !bits.HasValue)return;
            for(int i=0;i<tone.Length;i++){
                var ink=(bits.Value&(1u<<i))!=0?Color.FromRgb(7,10,15):Colors.White;
                if(tone[i].Color!=ink)tone[i].Color=ink;
            }
        }catch(Exception ex){App.Log("quick contrast "+ex.GetType().Name);}
    }
    internal static bool TryOpen(Desk monitor,int anchor,int barY){
        if(!Available || monitor.Width<monitor.Px(384) || barY-monitor.Top<monitor.Px(410))return false;
        try{
            if(current is {window.IsVisible:true} prior){
                if(prior.window.Retiring){prior.window.Resume();return true;}
                Close();return true;
            }
            var card=current??=new TideQuick();
            ++card.generation;
            card.Ink();
            card.window.Present(monitor,anchor,barY,false);
            card.Start();
            return true;
        }catch(Exception e){
            App.Log("tide quick open "+e.GetBaseException().Message);
            current?.window.Close();current=null;return false;
        }
    }
    readonly ResourceDictionary kit=new(){Source=new Uri("/TideDock;component/Views/QuickKit.xaml",UriKind.Relative)};
    readonly Canvas home=new(){Width=360,Height=388,Background=Brushes.Transparent};
    readonly Canvas tiles=new(){Width=360,Height=211,Background=Brushes.Transparent};
    readonly Grid root=new(){Width=360,Height=388};
    readonly CardWindow window;
    readonly DispatcherTimer timer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(300)};
    static readonly FontFamily TextFace=new("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
    static readonly FontFamily IconFace=new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static SolidColorBrush Fill(uint argb){
        var b=new SolidColorBrush(Color.FromArgb((byte)(argb>>24),(byte)(argb>>16),(byte)(argb>>8),(byte)argb));b.Freeze();return b;
    }
    static readonly Brush Blue=Fill(0xFF4CC2FF),Back=Fill(0x1AFFFFFF),Edge=Fill(0x38FFFFFF),
        Dark=Fill(0xFF071624),AccentEdge=Fill(0x37FFFFFF),Line=Fill(0x33FFFFFF);
    readonly SolidColorBrush[] tone=Enumerable.Range(0,21).Select(_=>new SolidColorBrush(Colors.White)).ToArray();
    readonly TextBlock volumeIcon,battery,batterySymbol,linkStatus;
    readonly Slider light,volume;
    readonly Border toast;
    readonly TextBlock message;
    readonly Dictionary<int,(Button Main,Button? More,TextBlock Caption)> grid=[];
    bool closed,second,syncing,sampling,changing;
    long showUntil,nextRefresh,nextRadios;
    bool? wifi,bt,flight;
    bool muted,captions;
    string network="",device="";
    TideQuick(){
        root.Children.Add(home);
        Put(home,tiles,0,0);
        Put(home,new Border{Background=Line,Width=360,Height=1},0,212);
        Put(home,new Border{Background=Line,Width=360,Height=1},0,337);
        var sun=Icon("\uE706",17);
        Put(home,Button(sun,"显示设置",()=>Settings("display"),tone[12]),12,229,40,40);
        light=Level("屏幕亮度",tone[13],229,WriteLight);
        volumeIcon=Icon("\uE767",17);
        Put(home,Button(volumeIcon,"静音或取消静音",ToggleMute,tone[15]),12,281,40,40);
        volume=Level("音量",tone[16],281,WriteVolume);
        var output=new StackPanel{Orientation=Orientation.Horizontal};
        output.Children.Add(Icon("\uE9E9",15));output.Children.Add(Icon("\uE76C",10));
        Put(home,Button(output,"选择声音输出设备",AudioPage,tone[17]),306,281,42,40);
        var power=new StackPanel{Orientation=Orientation.Horizontal};
        batterySymbol=Icon("\uE83F",20);battery=Text("…",13.5);
        battery.Margin=new Thickness(5,0,0,0);
        power.Children.Add(batterySymbol);power.Children.Add(battery);
        Put(home,Button(power,"电源和电池",()=>Settings("powersleep"),tone[18]),10,342,90,40);
        // Keep Wi-Fi a real radio switch; report Ethernet separately.
        linkStatus=Text(DockSystemZone.WiredStatus,13);
        linkStatus.Foreground=tone[19];
        Put(home,new Border{Child=linkStatus,IsHitTestVisible=false},102,342,156,40);
        Put(home,Button(Icon("\uE713",17),"打开 Windows 设置",()=>App.Present(3),tone[20]),306,342,40,40);
        message=Text("",13);message.Foreground=Brushes.White;message.MaxWidth=296;
        toast=new Border{Background=Fill(0xF21B1C20),CornerRadius=new(7),Padding=new(12,6,12,6),
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,9),
            Child=message,Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        root.Children.Add(toast);
        DrawPage();
        var shell=CardSkin.Surface(root,new CornerRadius(12),new Thickness(0));
        window=new CardWindow(shell,true){Title="潮汐坞 · 快速设置",Reuse=true};
        TextOptions.SetTextRenderingMode(window,TextRenderingMode.Grayscale);
        window.Deactivated+=(_,_)=>window.Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{
            if(!closed && window.IsVisible && !window.IsActive && !window.Retiring)window.Retreat();
        });
        window.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){if(detail!=null)BackHome();else window.Retreat();e.Handled=true;}
            else if(detail==null && e.Key is Key.PageDown or Key.PageUp){Flip(e.Key==Key.PageDown);e.Handled=true;}
        };
        tiles.PreviewMouseWheel+=(_,e)=>{Flip(e.Delta<0);e.Handled=true;};
        window.IsVisibleChanged+=(_,_)=>{
            if(window.IsVisible)return;
            timer.Stop();++generation;
            if(detail!=null)BackHome();
            Flip(false);
            toast.Visibility=Visibility.Collapsed;
        };
        window.Closed+=(_,_)=>{closed=true;timer.Stop();if(current==this)current=null;};
        timer.Tick+=(_,_)=>Refresh();
    }
    void Start(){
        nextRefresh=nextRadios=0;
        timer.Start();
        if(!sampling)_=Sample(Environment.TickCount64);
    }
    static T Put<T>(Canvas parent,T child,double x,double y,double width=0,double height=0) where T:FrameworkElement{
        if(width>0)child.Width=width;if(height>0)child.Height=height;
        Canvas.SetLeft(child,x);Canvas.SetTop(child,y);parent.Children.Add(child);return child;
    }
    static TextBlock Text(string label,double size=13)=>new(){
        Text=label,FontSize=size,FontFamily=TextFace,FontWeight=FontWeights.Medium,
        TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,
        TextWrapping=TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center};
    static TextBlock Icon(string code,double size=17)=>new(){
        Text=code,FontFamily=IconFace,FontSize=size,VerticalAlignment=VerticalAlignment.Center,
        HorizontalAlignment=HorizontalAlignment.Center};
    Button Button(UIElement content,string name,Action click,Brush foreground,CornerRadius? corner=null){
        var b=new Button{Content=content,Cursor=Cursors.Hand,Tag=corner??new CornerRadius(6),Template=(ControlTemplate)kit["QuickButton"],
            BorderBrush=Brushes.Transparent,BorderThickness=new(0),Background=Brushes.Transparent,Foreground=foreground,ToolTip=name,
            FocusVisualStyle=null};
        AutomationProperties.SetName(b,name);
        b.Click+=(_,_)=>{try{if(!closed && !window.Retiring)click();}catch(Exception e){App.Log("quick action "+e.GetType().Name);Note("操作未完成");}};
        return b;
    }
    Slider Level(string title,Brush track,int y,Action<int> write){
        var control=new Slider{Template=(ControlTemplate)kit["QuickLevel"],Minimum=0,Maximum=100,
            TickFrequency=1,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,SmallChange=1,LargeChange=10,
            Background=track,Foreground=Blue,IsEnabled=false,FocusVisualStyle=null,Cursor=Cursors.Hand,
            AutoToolTipPlacement=AutoToolTipPlacement.TopLeft};
        AutomationProperties.SetName(control,title);
        control.ValueChanged+=(_,e)=>{
            control.ToolTip=title+" · "+(int)e.NewValue+"%";
            if(!syncing && !closed && control.IsEnabled)write((int)e.NewValue);
        };
        control.PreviewMouseWheel+=(_,e)=>{control.Value=Math.Clamp(control.Value+Math.Sign(e.Delta)*2,0,100);e.Handled=true;};
        return Put(home,control,54,y,248,40);
    }
    void Tile(int slot,string name,string glyph,Action click,Action? more=null){
        int col=slot%3,row=slot/3,x=24+108*col,y=23+96*row;
        var ink=tone[6*row+col];
        UIElement face=Icon(glyph);
        if(name=="辅助功能"){
            var group=new StackPanel{Orientation=Orientation.Horizontal};
            var arrow=Icon("\uE76C",11);arrow.Margin=new(5,0,0,0);
            group.Children.Add(face);group.Children.Add(arrow);face=group;
        }
        var left=Put(tiles,Button(face,name,click,ink,more==null?new CornerRadius(6):new CornerRadius(6,0,0,6)),x,y,more==null?96:48,48);
        Button? right=null;
        if(more!=null){
            right=Put(tiles,Button(Icon("\uE76C",12),name+" · 详细信息",more,ink,new CornerRadius(0,6,6,0)),x+48,y,48,48);
            right.BorderThickness=new(0,1,1,1);
        }
        left.BorderThickness=new(1);
        string uri=name switch{
            "Wi-Fi"=>"network-wifi","蓝牙"=>"bluetooth","飞行模式"=>"network-airplanemode",
            "辅助功能"=>"easeofaccess","实时字幕"=>"easeofaccess-closedcaptioning","夜间模式"=>"nightlight",
            "移动热点"=>"network-mobilehotspot","VPN"=>"network-vpn","就近共享"=>"crossdevice",
            "节能模式"=>"batterysaver",_=>"display"};
        void Context(object sender,MouseButtonEventArgs e){
            e.Handled=true;
            if(name=="Wi-Fi")Wireless();
            else if(name=="蓝牙")Bluetooth();
            else Settings(uri);
        }
        left.PreviewMouseRightButtonUp+=Context;
        if(right!=null)right.PreviewMouseRightButtonUp+=Context;
        var text=Put(tiles,Text(name),x-4,y+55,104,23);
        text.Foreground=tone[6*row+col+3];
        grid[slot]=(left,right,text);
        Paint(slot,false,name);
    }
    void Paint(int slot,bool enabled,string name){
        if(!grid.TryGetValue(slot,out var cell))return;
        void Style(Button button){
            button.Foreground=enabled?Dark:tone[(slot/3)*6+slot%3];
            button.Background=enabled?Blue:Back;
            button.BorderBrush=enabled?AccentEdge:Edge;
        }
        Style(cell.Main);if(cell.More!=null)Style(cell.More);
        cell.Caption.Text=name;
        cell.Caption.ToolTip=name;
    }
    void Flip(bool next){
        if(next==second)return;
        second=next;DrawPage();
    }
    void DrawPage(){
        tiles.Children.Clear();grid.Clear();
        if(!second){
            Tile(0,"Wi-Fi","\uE701",()=>Switch(0),Wireless);
            Tile(1,"蓝牙","\uE702",()=>Switch(1),Bluetooth);
            Tile(2,"飞行模式","\uE709",()=>Switch(2));
            Tile(3,"辅助功能","\uE776",Accessibility);
            Tile(4,"实时字幕","\uE7F0",Caption);
            Tile(5,"夜间模式","\uE708",()=>Settings("nightlight"));
            States();
        }else{
            Tile(0,"投放","\uE703",()=>Chord(0x4B));
            Tile(1,"投影","\uEBC6",()=>Chord(0x50));
            Tile(2,"移动热点","\uE88A",()=>Settings("network-mobilehotspot"));
            Tile(3,"VPN","\uE705",()=>Settings("network-vpn"));
            Tile(4,"就近共享","\uE72D",()=>Settings("crossdevice"));
            Tile(5,"节能模式","\uEA95",()=>Settings("batterysaver"));
        }
        var step=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};
        if(second)step.Children.Add(Icon("\uE70E",10));
        for(int i=0;i<2;i++){
            var dot=Icon("\uE91F",i==(second?1:0)?6:4);
            dot.Margin=new(0,4,0,4);dot.Opacity=i==(second?1:0)?1:.60;step.Children.Add(dot);
        }
        if(!second)step.Children.Add(Icon("\uE70D",10));
        Put(tiles,Button(step,second?"上一页":"下一页",()=>Flip(!second),tone[5]),336,75,22,66);
    }
    void States(){
        if(second)return;
        Paint(0,wifi==true,wifi==true?(network.Length>0?network:"可用"):"Wi-Fi");
        Paint(1,bt==true,bt==true?(device.Length>0?device:"未连接"):"蓝牙");
        Paint(2,flight==true,"飞行模式");Paint(4,captions,"实时字幕");
        for(int i=0;i<3;i++)grid[i].Main.IsEnabled=!changing;
    }
    void Note(string value){message.Text=value;toast.Visibility=Visibility.Visible;showUntil=Environment.TickCount64+2200;}
}
