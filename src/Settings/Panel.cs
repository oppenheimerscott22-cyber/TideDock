using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace TidePanel;

public partial class Program : Application {
    Window? window;
    [STAThread]
    static void Main(string[] args){
        if(!args.Contains("--dock")){
            string exe=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","TideDock.exe"));
            if(File.Exists(exe))Process.Start(exe,"--settings");
            return;
        }
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Log((Exception)e.ExceptionObject);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_=>{
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            try{new Program();}catch(Exception ex){Log(ex);Environment.Exit(2);}
        });
    }
    public Program(){
        InitializeComponent();
        UnhandledException+=(_,e)=>Log(e.Exception);
    }
    internal static void Log(Exception ex){
        try{var dir=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","data"));Directory.CreateDirectory(dir);File.AppendAllText(Path.Combine(dir,"settings-error.log"),ex+"\n");}catch{}
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args){
        try{window=new Panel();window.Activate();}
        catch(Exception ex){Log(ex);Environment.Exit(1);}
    }
}

sealed partial class Panel : Window {
    readonly NavigationView nav=new(){
        PaneDisplayMode=NavigationViewPaneDisplayMode.Left,OpenPaneLength=218,
        IsSettingsVisible=false,IsBackButtonVisible=NavigationViewBackButtonVisible.Collapsed,
        IsPaneToggleButtonVisible=false,IsPaneOpen=true,AlwaysShowHeader=false
    };
    readonly StackPanel page=new(){Spacing=9,MaxWidth=880,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly List<(Border Box,TextBlock Description)> glassCards=new();
    readonly Windows.UI.ViewManagement.AccessibilitySettings accessibility=new();
    bool? paintedClassic;
    void PaintCards(bool force=false){
        bool classic=states.TryGetValue("底栏液态玻璃",out var liquid)&&!liquid&&!accessibility.HighContrast;
        if(!force&&paintedClassic==classic)return;
        paintedClassic=classic;
        bool night=nav.ActualTheme==ElementTheme.Dark;
        Brush fill=classic?new SolidColorBrush(Color.FromArgb(night?(byte)0x09:(byte)0x55,255,255,255)):Resource("CardBackgroundFillColorDefaultBrush");
        Brush edge=classic?new SolidColorBrush(Color.FromArgb(night?(byte)0x19:(byte)0x0F,0,0,0)):Resource("CardStrokeColorDefaultBrush");
        foreach(var (box,description) in glassCards){
            box.Background=fill;box.BorderBrush=edge;
            box.CornerRadius=new CornerRadius(classic?8:9);
            description.Opacity=accessibility.HighContrast?1:classic?.92:.72;
        }
    }
    readonly ScrollViewer scroll=new(){HorizontalScrollMode=ScrollMode.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly Dictionary<string,ToggleSwitch> toggles=new();
    readonly Dictionary<string,Slider> sliders=new();
    readonly Dictionary<string,bool> states=new();
    readonly Dictionary<string,string> counts=new();
    readonly Dictionary<string,TextBlock> origins=new();
    int blocked;
    static int SurfaceKey(string name)=>name switch{"资源管理器"=>1,"开始与搜索"=>2,"通知与日历"=>4,"Windows 设置"=>8,_=>0};
    readonly TextBlock status=Text("",13),saved=Text("正在连接潮汐桌面…",12),heading=Text("",27),sub=Text("",14);
    readonly Button pause=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly StreamWriter writer=new(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
    readonly StreamReader reader=new(Console.OpenStandardInput(),Encoding.UTF8);
    static readonly string[] titles=["常规设置","任务栏交互","多屏与联动","玻璃与兼容","桌面与系统","维护与恢复","顶部智能岛"];
    static readonly string[] intros=["关闭设置后，潮汐桌面仍在后台运行。","调整参数，再将鼠标移到任务栏上试试。","各屏共享固定应用。胶囊先伸长，空间用尽后才缩小图标。","这里只调整潮汐桌面自身的效果，不改动其他美化软件。","上方是内置面板，下方开关只调整 Windows 原生窗口背景。","潮汐桌面 1.0   ·   WinUI 3   ·   Windows 11 x64   ·   MIT","消息、天气、余额均为可选功能。可随时单独关闭，不影响任务栏。"];
    int capsuleFont;
    ComboBox? fontPicker;
    TextBlock? summary,islandInfo;
    string islandState="正在连接";
    string toastState="";
    string lyricState="";
    TextBlock? lyricInfo;
    TextBlock? toastInfo;
    bool ready;
    readonly List<Button> islandButtons=new();
    Button? strip;
    int seq,zoom=20,delay=335;
    bool syncing,closed,layoutReady;
    string layoutStatus="";
    Action? layoutView;
    string overview="";
    static TextBlock Text(string s,double pt)=>new(){Text=s,FontSize=pt,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    static FontIcon Glyph(string code,int pt=17)=>new(){Glyph=code,FontSize=pt};
    static Brush Resource(string name)=>(Brush)Application.Current.Resources[name];
    static void Name(DependencyObject o,string title)=>AutomationProperties.SetName(o,title);
    public Panel(){
        Title="潮汐桌面 · 设置中心";
        try{SystemBackdrop=new DesktopAcrylicBackdrop();}catch{SystemBackdrop=new MicaBackdrop();}
        var area=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        var w=Math.Min((int)(970*scale),area.Width-24);var h=Math.Min((int)(690*scale),area.Height-28);
        AppWindow.MoveAndResize(new RectInt32(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h));
        if(AppWindow.Presenter is OverlappedPresenter p){
            p.PreferredMinimumWidth=Math.Min(w,(int)(720*scale));
            p.PreferredMinimumHeight=Math.Min(h,(int)(490*scale));
        }
        var brand=new StackPanel{Orientation=Orientation.Horizontal,Spacing=11,Margin=new Thickness(18,20,12,23)};
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
        string logoPath=Path.Combine(root,"TideDock.png");
        string iconPath=Path.Combine(root,"TideDock.ico");
        if(File.Exists(iconPath))AppWindow.SetIcon(iconPath);
        if(File.Exists(logoPath)){
            var logo=new Image{Width=36,Height=36,Source=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(logoPath))};
            brand.Children.Add(logo);
        }
        var title=Text("潮汐桌面",20);title.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;brand.Children.Add(title);
        var version=Text(ProductVersion,12);version.Opacity=.68;brand.Children.Add(version);
        nav.PaneHeader=brand;
        string[] glyphs=["\uE713","\uE962","\uE7F4","\uE790","\uE781","\uE90F","\uE7F4"];
        for(int i=0;i<titles.Length;i++)nav.MenuItems.Add(new NavigationViewItem{Icon=Glyph(glyphs[i]),Content=titles[i],Tag=i});
        nav.FooterMenuItems.Add(new NavigationViewItem{Icon=Glyph("\uE946"),Content="关于",Tag=titles.Length});
        nav.FooterMenuItems.Add(new NavigationViewItem{Icon=Glyph("\uE939"),Content="问题工单",Tag=titles.Length+1});
        var foot=new StackPanel{Spacing=12,Margin=new Thickness(16,12,16,19)};
        pause.Click+=(_,_)=>Send("pause");foot.Children.Add(status);foot.Children.Add(pause);nav.PaneFooter=foot;
        var body=new Grid{Padding=new Thickness(29,22,16,16),RowSpacing=12};
        body.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        body.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        body.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var top=new StackPanel{Spacing=5,Margin=new Thickness(0,0,12,6)};
        heading.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        sub.Opacity=.75;top.Children.Add(heading);top.Children.Add(sub);body.Children.Add(top);
        page.Margin=new Thickness(0,0,14,0);scroll.Content=page;Grid.SetRow(scroll,1);body.Children.Add(scroll);
        var bottom=new Grid{Margin=new Thickness(0,0,13,0)};
        bottom.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        bottom.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var hot=Text("Ctrl + Alt + F10   暂停接管",12);hot.Opacity=.66;Grid.SetColumn(hot,1);
        bottom.Children.Add(saved);bottom.Children.Add(hot);Grid.SetRow(bottom,2);body.Children.Add(bottom);
        nav.Content=body;
        nav.ActualThemeChanged+=(_,_)=>PaintCards(true);
        nav.SelectionChanged+=(_,e)=>{if(e.SelectedItem is NavigationViewItem it)Build((int)it.Tag);};
        // Let Windows own caption hit-testing; only the title strip is draggable.
        var shell=new Grid();
        shell.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        shell.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        if(AppWindowTitleBar.IsCustomizationSupported()){
            ExtendsContentIntoTitleBar=true;
            var drag=new Grid{Height=34,Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent)};
            var caption=Text("潮汐桌面  ·  设置中心",12);
            caption.Margin=new Thickness(19,0,150,0);caption.Opacity=.75;
            drag.Children.Add(caption);shell.Children.Add(drag);SetTitleBar(drag);
            void Colors(){
                var t=AppWindow.TitleBar;
                t.ButtonBackgroundColor=Microsoft.UI.Colors.Transparent;
                t.ButtonInactiveBackgroundColor=Microsoft.UI.Colors.Transparent;
                t.ButtonForegroundColor=shell.ActualTheme==ElementTheme.Dark?Microsoft.UI.Colors.White:Microsoft.UI.Colors.Black;
                t.ButtonInactiveForegroundColor=Microsoft.UI.Colors.Gray;
            }
            shell.ActualThemeChanged+=(_,_)=>Colors();
            shell.Loaded+=(_,_)=>Colors();
        }
        Grid.SetRow(nav,1);shell.Children.Add(nav);
        Content=shell;nav.IsEnabled=false;
        uint noBorder=0xFFFFFFFE;
        DwmSetWindowAttribute(WinRT.Interop.WindowNative.GetWindowHandle(this),34,ref noBorder,4);
        nav.SelectedItem=nav.MenuItems[0];Build(0);
        Closed+=(_,_)=>{closed=true;writer.Dispose();};
        var queue=DispatcherQueue;
        _=Task.Run(async ()=>{
            try{
                while(await reader.ReadLineAsync() is string line){
                    var frame=JsonSerializer.Deserialize<JsonElement>(line);
                    if(!queue.TryEnqueue(()=>{if(!closed)try{Receive(frame);}catch(Exception ex){Program.Log(ex);Environment.Exit(3);}}))return;
                }
            }catch(IOException){}
            finally{queue.TryEnqueue(()=>{if(!closed)Close();});}
        });
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint hwnd);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd,int key,ref uint value,int size);
    void Send(string op,string name="",object? value=null){
        if(syncing||closed)return;
        try{writer.WriteLine(JsonSerializer.Serialize(new{id=++seq,op,name,value}));}
        catch(IOException){Close();}
    }
    void Receive(JsonElement m){
        if(m.GetProperty("activate").GetBoolean()){
            if(AppWindow.Presenter is OverlappedPresenter p&&p.State==OverlappedPresenterState.Minimized)p.Restore();
            Activate();
        }
        if(m.GetProperty("acknowledged").GetInt32()<seq)return;
        nav.IsEnabled=true;
        if(m.TryGetProperty("update",out var release))update=release;
        layoutReady=m.TryGetProperty("layoutReady",out var canLayout) && canLayout.GetBoolean();
        layoutStatus=m.TryGetProperty("layoutStatus",out var lsText)?lsText.GetString()??"":"";
        if(m.TryGetProperty("showUpdates",out var open) && open.GetBoolean()){
            nav.SelectedItem=nav.FooterMenuItems[0];
            scroll.ChangeView(null,0,null,true);
        }
        ready=m.GetProperty("islandReady").GetBoolean();
        islandState=m.GetProperty("islandState").GetString()??"";
        toastState=m.TryGetProperty("toastState",out var access)?access.GetString()??"":"";
        lyricState=m.TryGetProperty("lyricState",out var ls)?ls.GetString()??"":"";
        bool paused=m.GetProperty("paused").GetBoolean();
        int monitors=m.GetProperty("monitors").GetInt32();
        status.Text=paused?"已暂停 · 系统任务栏":monitors==0?"正在连接显示器":$"运行中    /    {monitors} 台显示器";
        pause.Content=paused?"恢复运行":"暂停接管";
        overview=paused?"正在使用 Windows 任务栏":$"{monitors} 台显示器    ·    {m.GetProperty("slots").GetInt32()} 个应用位    ·    {m.GetProperty("groups").GetInt32()} 个窗口组";
        saved.Text=m.GetProperty("notice").GetString()??"";
        saved.Foreground=Resource(m.GetProperty("noticeError").GetBoolean()?"SystemFillColorCriticalBrush":"AccentTextFillColorPrimaryBrush");
        foreach(var pair in m.GetProperty("switches").EnumerateObject())states[pair.Name]=pair.Value.GetBoolean();
        if(m.TryGetProperty("excluded",out var list)){
            var next=list.EnumerateArray().Select(x=>x.GetString()??"").ToArray();
            if(!excluded.SequenceEqual(next)){excluded=next;DrawExclusions();}
        }
        if(m.TryGetProperty("blocked",out var mask))blocked=mask.GetInt32();
        if(m.TryGetProperty("shell",out var values)){
            counts.Clear();
            foreach(var p in values.EnumerateObject())counts[p.Name]=p.Value.GetString()??"";
        }
        if(m.TryGetProperty("capsuleFont",out var font))capsuleFont=font.GetInt32();
        zoom=m.GetProperty("zoom").GetInt32();delay=m.GetProperty("delay").GetInt32();
        Sync();
    }
    void Sync(){
        syncing=true;
        try{
            PaintCards();
            SyncUpdates();
            layoutView?.Invoke();
            if(fontPicker!=null)fontPicker.SelectedIndex=capsuleFont;
            if(islandInfo!=null)islandInfo.Text="Tide Island    /    "+islandState;
            if(toastInfo!=null)toastInfo.Text=ready?toastState:"智能岛未连接";
            if(lyricInfo!=null)lyricInfo.Text=ready?lyricState:"智能岛未连接";
            foreach(var button in islandButtons)button.IsEnabled=ready;
            if(summary!=null)summary.Text=overview;
            if(strip!=null)strip.IsEnabled=pause.Content as string=="暂停接管";
            foreach(var (key,t) in toggles){
                bool locked=(blocked&SurfaceKey(key))!=0 ||
                    (key=="桌面歌词" && !states.GetValueOrDefault("音乐与视频联动")) ||
                    (key=="顶边黑胶唱片"&&!states.GetValueOrDefault("音乐与视频联动")) ||
                    (key=="仅在智能岛弹出"&&!states.GetValueOrDefault("Windows 通知气泡")) ||
                    (key=="云端截图识别"&&!states.GetValueOrDefault("微信与 QQ 消息预览"));
                t.IsOn=!locked && states.GetValueOrDefault(key);
                t.IsEnabled=!locked;
                if(origins.TryGetValue(key,out var info)){
                    var owner=locked?(counts.Count>0?"暂不可用":"配置待核对"):t.IsOn?"背景已开启":"背景未开启";
                    info.Text=counts.TryGetValue(key,out var stat)?owner+"    /    "+stat:owner;
                }
            }
            foreach(var (key,s) in sliders){
                s.IsEnabled=states.GetValueOrDefault(key=="zoom"?"独立图标放大":"窗口星群");
                s.Value=key=="zoom"?zoom:delay;
            }
        }finally{syncing=false;}
    }
    Button ActionButton(string title,string op){
        var b=new Button{Content=title,MinWidth=103,VerticalAlignment=VerticalAlignment.Center};
        b.Click+=(_,_)=>Send(op);return b;
    }
    void Card(string icon,string title,string desc,FrameworkElement input,UIElement? lower=null){
        var grid=new Grid{ColumnSpacing=17};
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.Children.Add(Glyph(icon,19));
        var labels=new StackPanel{Spacing=3,VerticalAlignment=VerticalAlignment.Center};
        labels.Children.Add(Text(title,15));var explain=Text(desc,12.5);explain.Opacity=.72;labels.Children.Add(explain);
        Grid.SetColumn(labels,1);grid.Children.Add(labels);
        Grid.SetColumn(input,2);grid.Children.Add(input);
        var stack=new StackPanel{Spacing=7};stack.Children.Add(grid);
        if(lower!=null)stack.Children.Add(lower);
        var surface=new Border{Padding=new Thickness(18,15,17,15),BorderThickness=new Thickness(1),Child=stack};
        glassCards.Add((surface,explain));paintedClassic=null;
        page.Children.Add(surface);
    }
    void Option(string icon,string name,string desc,string? title=null,string? param=null){
        var t=new ToggleSwitch{IsOn=states.GetValueOrDefault(name),VerticalAlignment=VerticalAlignment.Center,MinWidth=0,OffContent="关",OnContent="开"};
        Name(t,title??name);
        t.Toggled+=(_,_)=>{if(!syncing){states[name]=t.IsOn;Send("set",name,t.IsOn);}};
        toggles.Add(name,t);
        Grid? line=null;
        if(param!=null){
            bool z=param=="zoom";
            var s=new Slider{Minimum=z?5:150,Maximum=z?35:900,StepFrequency=5,SmallChange=5,LargeChange=z?5:50,Value=z?zoom:delay};
            Name(s,z?"最大放大比例":"预览等待时间");
            var value=Text("",14);value.Foreground=Resource("AccentTextFillColorPrimaryBrush");
            value.MinWidth=80;value.TextAlignment=TextAlignment.Right;
            void Update()=>value.Text=z?$"{s.Value:0} %":$"{s.Value:0} 毫秒";
            Update();
            s.ValueChanged+=(_,_)=>{
                Update();if(syncing)return;
                if(z)zoom=(int)s.Value;else delay=(int)s.Value;
                Send(param,value:(int)s.Value);
            };
            sliders.Add(param,s);
            line=new Grid{Margin=new Thickness(35,0,0,0),ColumnSpacing=10};
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            Grid.SetColumn(value,1);line.Children.Add(s);line.Children.Add(value);
        }
        if(SurfaceKey(name)!=0){
            var info=Text("",12);
            info.Margin=new Thickness(36,0,0,1);info.Foreground=Resource("AccentTextFillColorPrimaryBrush");
            origins[name]=info;
            Card(icon,title??name,desc,t,info);
        }else if(name=="仅在智能岛弹出"){
            var area=new StackPanel{Spacing=8,Margin=new Thickness(36,1,0,0)};
            var show=new Button{Content="查看接管列表",HorizontalAlignment=HorizontalAlignment.Left};
            var apps=Text("",13);
            apps.Visibility=Visibility.Collapsed;
            void Collapse(){apps.Visibility=Visibility.Collapsed;apps.Text="";show.Content="查看接管列表";}
            t.Toggled+=(_,_)=>{if(!t.IsOn)Collapse();};
            show.Click+=(_,_)=>{
                if(apps.Visibility==Visibility.Visible){Collapse();return;}
                try{
                    string result=TideNotices.BannerLease.Summary(Microsoft.Win32.Registry.CurrentUser);
                    apps.Text=result.Length==0?"当前没有接管的横幅。请检查开关、通知授权和智能岛状态。":
                        "已接管的 Windows 通知来源（"+DateTime.Now.ToString("HH:mm:ss")+"）\n"+result;
                }catch{apps.Text="暂时无法读取接管状态。";}
                apps.Visibility=Visibility.Visible;show.Content="收起接管列表";
            };
            area.Children.Add(show);area.Children.Add(apps);
            Card(icon,name,desc,t,area);
        }else if(name=="音乐与视频联动"){
            var library=new StackPanel{Spacing=5,Margin=new Thickness(36,1,0,0)};
            var show=new Button{Content="本地喜欢",MinWidth=103,HorizontalAlignment=HorizontalAlignment.Left};
            var songs=new ListView{MaxHeight=216,SelectionMode=ListViewSelectionMode.None,Visibility=Visibility.Collapsed};
            int generation=0;
            show.Click+=async (_,_)=>{
                int ticket=++generation;
                if(songs.Visibility==Visibility.Visible){
                    show.Content="本地喜欢";songs.Visibility=Visibility.Collapsed;songs.ItemsSource=null;return;
                }
                show.Content="收起本地喜欢";songs.Visibility=Visibility.Visible;
                string[] entries;
                try{
                    entries=await Task.Run(()=>TideMusic.LocalHearts.Library.Read()
                        .Select(x=>x.Title+"  —  "+x.Artist+"      ·      "+x.Player).ToArray());
                    if(entries.Length==0)entries=["还没有本地喜欢的歌曲。此列表不包含播放器账号内的收藏。"];
                }catch{entries=["暂时无法读取本地喜欢列表。原文件已保留。"];}
                if(!closed && generation==ticket)songs.ItemsSource=entries;
            };
            library.Children.Add(show);library.Children.Add(songs);
            Card(icon,name,desc,t,library);
        }else if(name=="桌面歌词"){
            var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Margin=new Thickness(36,1,0,0)};
            foreach(var pair in new[]{("预览水滴动效","previewLyrics"),("关联 LRC","chooseLyrics")}){
                var b=ActionButton(pair.Item1,pair.Item2);actions.Children.Add(b);islandButtons.Add(b);
            }
            lyricInfo=Text("",12);lyricInfo.VerticalAlignment=VerticalAlignment.Center;actions.Children.Add(lyricInfo);
            Card(icon,name,desc,t,actions);
        }else Card(icon,title??name,desc,t,line);
    }
    void Overview(){
        var stack=new StackPanel{Spacing=8};
        var label=Text("T I D E D O C K     /     WINDOWS 11",11);
        label.Foreground=new SolidColorBrush(Color.FromArgb(255,161,236,233));stack.Children.Add(label);
        summary=Text(overview,20);summary.Foreground=new SolidColorBrush(Microsoft.UI.Colors.White);stack.Children.Add(summary);
        var dock=new StackPanel{Orientation=Orientation.Horizontal,Spacing=20};
        foreach(char c in "\uE80F\uE8B7\uE774\uE8A5\uE8D6\uE713"){
            var g=Glyph(c.ToString(),16);g.Foreground=new SolidColorBrush(Microsoft.UI.Colors.White);dock.Children.Add(g);
        }
        stack.Children.Add(new Border{Child=dock,HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(18,11,18,11),
            Margin=new Thickness(0,7,0,0),CornerRadius=new CornerRadius(24),Background=new SolidColorBrush(Color.FromArgb(90,9,20,29)),
            BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromArgb(76,214,255,255))});
        var bg=new LinearGradientBrush{StartPoint=new Windows.Foundation.Point(0,0),EndPoint=new Windows.Foundation.Point(1,0.5)};
        bg.GradientStops.Add(new GradientStop{Color=Color.FromArgb(255,30,87,97),Offset=0});
        bg.GradientStops.Add(new GradientStop{Color=Color.FromArgb(255,28,39,61),Offset=1});
        page.Children.Add(new Border{Background=bg,Padding=new Thickness(22,19,18,20),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,0,0,4),Child=stack});
    }
    string[] excluded=[];
    StackPanel? rows;
    Button? manager;
    void DrawExclusions(){
        if(rows==null || manager==null)return;
        manager.Content=$"管理 ({excluded.Length})";
        rows.Children.Clear();
        if(excluded.Length==0)rows.Children.Add(Text("暂无自定义排除项",13));
        foreach(string name in excluded){
            var line=new Grid{ColumnSpacing=8};
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var remove=new Button{Content="移除"};Name(remove,"移除 "+name);
            remove.Click+=(_,_)=>Send("include",name);
            Grid.SetColumn(remove,1);line.Children.Add(Text(name,14));line.Children.Add(remove);rows.Children.Add(line);
        }
    }
    void Exclusions(){
        var body=new StackPanel{Spacing=9,Visibility=Visibility.Collapsed};
        manager=new Button{MinWidth=103};
        Name(manager,"管理应用排除名单");
        manager.Click+=(_,_)=>body.Visibility=body.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        body.Children.Add(Text("文档保护：WPS、Office 仅在标题区背后绘制，不改纸张和文字。标准对话框保持原样。",13));
        var tools=new Grid{ColumnSpacing=6};
        tools.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        tools.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        tools.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var entry=new TextBox{PlaceholderText="程序名，如 example.exe",MaxLength=512};
        Name(entry,"排除程序名");
        var add=new Button{Content="添加"};var choose=new Button{Content="选择 EXE"};
        void Exclude(string file){
            string exe=Path.GetFileName(file.Trim().Trim('"'));
            if(exe.Length<5 || exe.Length>255 || !exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
                exe.IndexOfAny(Path.GetInvalidFileNameChars())>=0){saved.Text="请输入有效的 .exe 程序名";return;}
            Send("exclude",exe);entry.Text="";
        }
        add.Click+=(_,_)=>Exclude(entry.Text);
        entry.KeyDown+=(_,e)=>{if(e.Key==Windows.System.VirtualKey.Enter){e.Handled=true;Exclude(entry.Text);}};
        choose.Click+=async (_,_)=>{
            choose.IsEnabled=false;
            try{
                var picker=new Windows.Storage.Pickers.FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
                picker.FileTypeFilter.Add(".exe");
                var file=await picker.PickSingleFileAsync();
                if(!closed && file!=null)Exclude(file.Name);
            }catch{if(!closed)saved.Text="选择器不可用，请直接输入程序名";}
            finally{if(!closed)choose.IsEnabled=true;}
        };
        Grid.SetColumn(add,1);Grid.SetColumn(choose,2);
        tools.Children.Add(entry);tools.Children.Add(add);tools.Children.Add(choose);
        body.Children.Add(tools);rows=new StackPanel{Spacing=6};body.Children.Add(rows);
        Card("\uE71D","应用排除名单","按程序名匹配，优先于全局和逐应用设置。右键坞中的应用可单独开关毛玻璃。",manager,body);
        DrawExclusions();
    }
    void Build(int i){
        updateView=null;
        layoutView=null;
        glassCards.Clear();paintedClassic=null;
        rows=null;manager=null;
        islandInfo=null;toastInfo=null;lyricInfo=null;fontPicker=null;islandButtons.Clear();
        page.Children.Clear();origins.Clear();toggles.Clear();sliders.Clear();summary=null;strip=null;
        if(i==titles.Length+1){TicketPage();Sync();scroll.ChangeView(null,0,null,true);return;}
        if(i==titles.Length){
            heading.Text="关于潮汐桌面";
            sub.Text="Tide Desktop   ·   Windows 11 x64   ·   WinUI 3";
            const string repo="https://github.com/oppenheimerscott22-cyber/TideDock";
            static HyperlinkButton Link(string text,string url)=>new(){Content=text,NavigateUri=new Uri(url)};
            Card("\uE7F4","潮汐桌面  "+ProductVersion,"潮汐坞与顶部智能岛可独立开关，无需 Windhawk。",Link("访问官网","https://oppenheimerscott22-cyber.github.io/TideDock/"));
            if(update.ValueKind==JsonValueKind.Object)Updates();
            else Card("\uE896","应用更新","此版本的更新由 Microsoft Store 管理。",Link("更新说明",repo+"/releases/latest"));
            Card("\uE943","开源项目","MIT 许可证  ·  © 2026 TideDock contributors",Link("查看源码",repo));
            var tickets=new Button{Content="填写工单"};
            tickets.Click+=(_,_)=>nav.SelectedItem=nav.FooterMenuItems[1];
            Card("\uE939","反馈问题","填写问题描述、复现步骤，或跟进已提交的工单。",tickets);
            Sync();scroll.ChangeView(null,0,null,true);
            return;
        }
        heading.Text=titles[i];sub.Text=intros[i].Replace("潮汐桌面 1.0","潮汐桌面 "+ProductVersion);
        switch(i){
        case 0:
            Overview();
            Option("\uE7F4","顶部智能岛","显示时间、性能与任务胶囊。更多选项在「顶部智能岛」。");
            Option("\uE7C4","底部任务栏","关闭后恢复 Windows 任务栏，保留顶部岛。");
            Option("\uE7E8","登录时启动","登录 Windows 时在后台启动，不弹出设置。");
            Option("\uE7F4","副屏自适应","每块屏幕单独排布，只显示本屏运行窗口。");
            Option("\uE91B","托盘玻璃","为隐藏图标面板加上玻璃背景。");
            break;
        case 1:
            Option("\uE71E","独立图标放大","鼠标接近图标时的最大放大比例。","悬停放大","zoom");
            Option("\uE8B9","窗口星群","指针停留多久后显示运行中的窗口。","窗口预览","delay");
            Option("\uE962","液态焦点","让高亮轮廓随指针在相邻图标间移动。");
            Card("\uE777","恢复交互参数","仅将放大比例和等待时间恢复为 20% 和 335 毫秒。",ActionButton("恢复默认","reset"));
            break;
        case 2:
            Option("\uE7F4","副屏自适应","启用时按屏幕分配运行窗口，关闭时各屏展示相同的窗口列表。");
            Option("\uE81E","多屏布局记忆","为每种屏幕组合分别记住桌面图标位置、每块屏幕的应用坞顺序。首次连接不移动图标。");
            LayoutControls();
            Option("\uE71B","应用状态联动","在图标上显示播放、消息和任务活动提示。");
            Option("\uE945","本地智能体状态读取","读取本机 Codex、Claude Code、WorkBuddy 会话日志及可用的 Antigravity 标签，判断任务是否活跃。");
            break;
        case 3:
            Option("\uE91B","托盘玻璃","隐藏图标错位或点击异常时可关闭，不影响底部胶囊。");
            Option("\uE8B7","文件窗口对比度修复","为资源管理器、打开和另存为对话框触发重绘，在深色模式下添加暗衬。");
            Option("\uE790","全局应用毛玻璃","同时处理前后台兼容窗口。右键坞中图标可单独排除，文档正文和自绘的不透明内容保持原样。");
            Option("\uE91B","底栏液态玻璃","开：液态玻璃。关：经典毛玻璃。直接切换内置面板和兼容背景，保留底栏与顶部岛原有材质。");
            Exclusions();
            Option("\uE8EF","弹出与收拢动效","浮窗打开时轻轻上浮，应用最小化时收向图标。跟随系统动画开关。");
            break;
        case 4:
            Card("\uE8B7","文件","坞中左键打开文件面板，Shift + 单击切换原生窗口。",ActionButton("打开","files"));
            Card("\uE80F","开始","搜索应用、打开最近使用的程序。",ActionButton("打开","start"));
            Card("\uE7E7","通知与日历面板","媒体、日历和快捷设置，Win + N 查看原生通知。",ActionButton("打开","notifications"));
            Card("\uE713","Windows 原生设置","点击坞中的网络、音量或电池打开快速设置，再点卡片中的齿轮进入系统设置。",ActionButton("打开","system"));
            Option("\uECA5","双击桌面空白处","双击空白处隐藏或显示图标，双击文件仍由系统打开。");
            Option("\uE8B7","资源管理器","窗口化文件夹跟随底栏玻璃，弹出快速设置时保持原材质。此项不处理打开和另存为对话框。");
            Option("\uE80F","开始与搜索","在原生开始和搜索的可透区域绘制背景，保留系统控件。");
            Option("\uE7E7","通知与日历","调整原生通知与日历的背景。");
            Option("\uE713","潮汐快速设置","底栏液态玻璃开启时，网络、音量和电池使用潮汐面板。关闭此项恢复系统面板。Win + A 始终打开 Windows 原版。");
            Option("\uE713","Windows 设置","液态玻璃开启时，窗口后方使用底栏同款模糊，文字和控件保留高对比度。关闭此项恢复系统默认。");
            break;
        case 6:
            Option("\uE7F4","顶部智能岛","沿用原有玻璃与液态分裂动效。");
            var picker=new ComboBox{Width=198,ItemsSource=new[]{"经典 · MiSans","微软雅黑 UI","Segoe UI","等线","Consolas · 等宽"},SelectedIndex=capsuleFont};
            picker.SelectionChanged+=(_,_)=>{
                if(syncing||picker.SelectedIndex<0||picker.SelectedIndex==capsuleFont)return;
                capsuleFont=picker.SelectedIndex;Send("capsuleFont",value:capsuleFont);
            };
            fontPicker=picker;
            Card("\uE8D2","顶部胶囊字体","主岛与分裂胶囊同步更新。缺少字体时使用微软雅黑。",picker);
            islandInfo=Text("",13);
            var tools=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
            foreach(var pair in new[]{("展开岛","island"),("性能","performance"),("课表","course"),("用量","usage")}){
                var btn=ActionButton(pair.Item1,pair.Item2);
                btn.MinWidth=74;tools.Children.Add(btn);islandButtons.Add(btn);
            }
            Card("\uE9D9","快捷入口","用量页按需统计本地记录。",islandInfo,tools);
            toastInfo=Text("",12);
            var demos=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
            foreach(var pair in new[]{("预览轮播","previewBubble"),("播放控制","mediaBubble"),("通知授权","toastAccess")}){
                var b=ActionButton(pair.Item1,pair.Item2);demos.Children.Add(b);islandButtons.Add(b);
            }
            Card("\uE7E7","动态气泡","消息越密集，轮播越快。悬停暂停，右键收起。",toastInfo,demos);
            Option("\uE8D6","音乐与视频联动","悬停音乐胶囊或歌词，展开切歌、播放和喜欢。播放器未提供喜欢时，仅保存在本机。中键点击主岛可再次呼出。");
            Option("\uE8D2","桌面歌词","接管网易云或 QQ 音乐的桌面歌词，仅在本机识别。关掉此处开关即恢复原歌词。");
            Option("\uE93C","顶边黑胶唱片","沿顶边露出下半圆。播放时合拢旋转，暂停时碎裂，结束会话后消散。单击播放或暂停，右键展开歌词控制。");
            Option("\uE715","Windows 通知气泡","本机临时显示新通知，点击可打开通知中心。默认保留右下角横幅。");
            Option("\uE7E7","仅在智能岛弹出","临时关闭 ChatGPT、聊天、办公、浏览器等已适配应用的系统横幅，保留通知中心和声音。退出或断连时恢复。系统重要提醒和软件自绘弹窗除外。");
            Option("\uE7F4","应用闪烁提醒","任务栏闪烁时显示应用名。点击返回对应窗口，重复闪烁自动合并。");
            Option("\uE896","任务进度气泡","提醒坞检测到的复制、下载进度及 Codex 任务完成。不会把进度消失视为完成。");
            Option("\uE945","本地智能体状态读取","读取本机会话日志，在岛上分裂显示模型、速率和完成摘要，并点亮坞中图标。");
            Option("\uE8BD","微信与 QQ 消息预览","读取本机通知和窗口画面，默认仅在本机识别。预览可能显示消息正文。");
            Option("\uE753","云端截图识别","开启后将微信、QQ 窗口截图发送给 DeepSeek 识别，可能包含聊天内容并产生费用。需自行配置密钥。");
            Option("\uE9CA","云账户余额","使用本机配置向 DeepSeek 和阿里云查询余额，账本只存本机。");
            Option("\uE706","天气服务","联网获取天气。自动模式会通过公网 IP 估计地区，也可在岛内选择城市。");
            break;
        case 5:
            strip=ActionButton("切换 8 秒","strip");
            Card("\uE7C4","临时使用系统任务栏","8 秒后自动返回潮汐桌面。",strip);
            Card("\uECA5","桌面图标","切换 Windows 桌面图标的显示与隐藏，不删除文件。",ActionButton("切换显隐","icons"));
            Card("\uE7E8","退出并恢复 Windows 任务栏","本次退出不改变登录启动设置。",ActionButton("退出潮汐桌面","quit"));
            break;
        }
        Sync();scroll.ChangeView(null,0,null,true);
    }
}
