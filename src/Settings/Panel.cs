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
        if(!args.Contains("--dock")&&!args.Contains("--space-glass")){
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
        if(Environment.GetCommandLineArgs().Contains("--space-glass")){AcrylicServer.Run();return;}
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
        var version=Text(DisplayVersion,12);version.Opacity=.68;brand.Children.Add(version);
        nav.PaneHeader=brand;
        string[] glyphs=["\uE713","\uE962","\uE7F4","\uE790","\uE781","\uE90F","\uE7F4"];
        for(int i=0;i<titles.Length;i++)nav.MenuItems.Add(new NavigationViewItem{Icon=Glyph(glyphs[i]),Content=titles[i],Tag=i});
        nav.MenuItems.Add(accountsPage);
        Activated+=(_,a)=>AccountActivation(a.WindowActivationState);
        if(System.IO.File.Exists(WakeExe))
            nav.MenuItems.Add(new NavigationViewItem{Icon=Glyph("\uE8EA"),Content="潮汐互联",Tag=titles.Length+2});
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
        // Keep native WinUI touch, keyboard and high-contrast templates.
        foreach(var theme in new[]{"Light","Dark"}){
            var rails=new ResourceDictionary();
            byte c=theme=="Dark"?(byte)255:(byte)16;
            void Fill(string key,byte alpha)=>rails[key]=new SolidColorBrush(Windows.UI.Color.FromArgb(alpha,c,c,c));
            Fill("ScrollBarTrackFill",17);
            Fill("ScrollBarTrackFillPointerOver",17);
            Fill("ScrollBarThumbFill",92);
            Fill("ScrollBarThumbFillPointerOver",140);
            Fill("ScrollBarThumbFillPressed",191);
            foreach(var state in new[]{"","PointerOver","Pressed"}){
                Fill("SliderTrackFill"+state,35);
                Fill("SliderThumbBackground"+state,state==""?(byte)50:(byte)75);
                Fill("SliderTrackValueFill"+state,state==""?(byte)140:(byte)191);
            }
            shell.Resources.ThemeDictionaries[theme]=rails;
        }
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
        if(m.TryGetProperty("planStates",out var ps))planStates=ps.GetString()??"";
        if(m.TryGetProperty("showAccounts",out var ac) && ac.GetBoolean())ShowAccounts();
        if(m.TryGetProperty("update",out var release))update=release;
        layoutReady=m.TryGetProperty("layoutReady",out var canLayout) && canLayout.GetBoolean();
        layoutStatus=m.TryGetProperty("layoutStatus",out var lsText)?lsText.GetString()??"":"";
        if(m.TryGetProperty("managePhone",out var manage) && manage.GetBoolean()){
            foreach(var item in nav.MenuItems.OfType<NavigationViewItem>())
                if(item.Tag is int tag && tag==titles.Length+2){nav.SelectedItem=item;break;}
            scroll.ChangeView(null,0,null,true);
        }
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
            accountView?.Invoke();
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
    static readonly string WakeHome=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake");
    static readonly string WakeExe=System.IO.Path.Combine(WakeHome,"app","TideWake.exe");
    void WakePage(){
        heading.Text="潮汐互联";
        sub.Text="首次扫码配对，以后可一键重连。文件和智能体权限单独管理。";
        string linkDir=System.IO.Path.Combine(WakeHome,"Link");
        string LinkFile(string leaf)=>System.IO.Path.Combine(linkDir,leaf);
        string SessionId()=>AI_Island.Services.LinkSession.Device();
        bool LinkValid(string leaf,string id,int minutes)=>AI_Island.Services.LinkSession.Valid(leaf,id,minutes);
        var pairFile=System.IO.Path.Combine(WakeHome,"phone.pair");
        var keepFile=System.IO.Path.Combine(WakeHome,"remember.enabled");
        var autoFile=System.IO.Path.Combine(WakeHome,"restore.enabled");
        var pauseFile=System.IO.Path.Combine(WakeHome,"connection.paused");
        var linkHealth=System.IO.Path.Combine(WakeHome,"connection.state");
        string? route=ReadConnectionOrigin(); // null means invalid, never silently fall back
        bool relayBusy=false;
        var shortFile=System.IO.Path.Combine(WakeHome,"short.enabled");
        var agentFile=LinkFile("agent-allow");
        var fullFile=LinkFile("agent-native");
        var historyDevice=LinkFile("history-device");
        var pairButton=new Button{Content="一键连接",MinWidth=104};
        var replacePhone=new Button{Content="更换手机"};
        var unpair=new Button{Content="解除配对",Visibility=Visibility.Collapsed};
        var open=ActionButton("文件互传","tideLink");
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        actions.Children.Add(open);actions.Children.Add(replacePhone);actions.Children.Add(unpair);
        var linkState=Text("尚未配对",13);
        var networkLine=Text("",12.5);
        var qrImage=new Microsoft.UI.Xaml.Controls.Image{Width=256,Height=256,Visibility=Visibility.Collapsed};
        var qrHint=Text("",13);
        var progress=new ProgressBar{IsIndeterminate=true,Visibility=Visibility.Collapsed};
        var remember=new CheckBox{Content="记住这台手机，登录后随潮汐自动重连",IsChecked=System.IO.File.Exists(keepFile)&&System.IO.File.Exists(autoFile)};
        var qrStack=new StackPanel{Spacing=7};
        foreach(var item in new UIElement[]{linkState,networkLine,actions,remember,progress,qrImage,qrHint})qrStack.Children.Add(item);
        Card("\uE8C8","我的手机","首次用手机潮汐扫码。重新连接不会换绑或重置权限。",pairButton,qrStack);
        var changeRoute=new Button{Content="更改",MinWidth=78};
        Name(changeRoute,"更改公网连接方式");
        var routeEditor=new StackPanel{Visibility=Visibility.Collapsed,Spacing=9};
        Card("\uE774","连接方式","",changeRoute,routeEditor);
        var routeSummary=glassCards[^1].Description;
        var grant=new Button{Content="允许调用",MinWidth=94};
        var trustHistory=new Button{Content="开启同步",MinWidth=94};
        var grantState=Text("",13);
        var syncNote=Text("",13);
        var accessStack=new StackPanel{Spacing=4};
        var grantFull=new CheckBox{Content="完全权限 · 跟随电脑原会话",MinHeight=36,HorizontalAlignment=HorizontalAlignment.Left};
        Name(grantFull,"完全权限 · 跟随电脑原会话");
        var nativeNote=Text("",12.5);nativeNote.TextWrapping=TextWrapping.Wrap;
        accessStack.Children.Add(grantState);accessStack.Children.Add(grantFull);accessStack.Children.Add(nativeNote);
        Card("\uE72E","调用智能体","仅对当前配对的手机生效。",grant,accessStack);
        var agentCard=page.Children.Last();
        Card("\uE81C","对话同步","按需读取电脑上的会话，不会打开文件共享。",trustHistory,syncNote);
        var syncCard=page.Children.Last();
        long TrustedUntil(string id){
            try{
                if(id==""||!System.IO.File.Exists(agentFile)||System.IO.File.GetAttributes(agentFile).HasFlag(System.IO.FileAttributes.ReparsePoint))return 0;
                var t=System.IO.File.ReadAllText(agentFile).Split(':');
                if(t.Length==2&&t[0]==id&&long.TryParse(t[1],out long until)&&until>DateTimeOffset.UtcNow.ToUnixTimeSeconds())return until;
            }catch{}
            return 0;
        }
        bool SyncAllowed(string id){
            try{return id!=""&&System.IO.File.Exists(historyDevice)&&!System.IO.File.GetAttributes(historyDevice).HasFlag(System.IO.FileAttributes.ReparsePoint)&&System.IO.File.ReadAllText(historyDevice)==id;}catch{return false;}
        }
        // Remember an explicit desktop choice for this pairing and both grants.
        // Existing direct-invocation grants never silently become native-write grants.
        string FullStamp(string id){
            try{
                if(id.Length!=64||TrustedUntil(id)==0||!SyncAllowed(id))return "";
                long agentAt=System.IO.File.GetLastWriteTimeUtc(agentFile).Ticks;
                long historyAt=System.IO.File.GetLastWriteTimeUtc(historyDevice).Ticks;
                return FormattableString.Invariant($"{id}:{agentAt}:{historyAt}");
            }catch{return "";}
        }
        bool IsFull(string stamp){
            try{
                var f=new System.IO.FileInfo(fullFile);
                return stamp!=""&&f.Exists&&f.Length<=128&&!f.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint)&&
                    System.IO.File.ReadAllText(fullFile)==stamp;
            }catch{return false;}
        }
        void Authorize(string path,string id,string data){
            if(string.IsNullOrEmpty(id)||id!=SessionId())throw new InvalidOperationException();
            System.IO.Directory.CreateDirectory(linkDir);
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".new";
            try{
                System.IO.File.WriteAllText(tmp,data);
                if(id!=SessionId())throw new InvalidOperationException();
                System.IO.File.Move(tmp,path,true);
            }finally{if(System.IO.File.Exists(tmp))System.IO.File.Delete(tmp);}
        }
        long qrEnd=0;
        string issued="";
        bool editing=false;
        string displayed="";
        void ShowRelay(){
            var id=SessionId();bool paired=id.Length>0;
            var onlyPaired=paired?Visibility.Visible:Visibility.Collapsed;
            actions.Visibility=agentCard.Visibility=syncCard.Visibility=onlyPaired;
            remember.Visibility=!paired?Visibility.Visible:Visibility.Collapsed;
            unpair.Visibility=onlyPaired;
            if(qrEnd==0&&progress.Visibility!=Visibility.Visible)pairButton.Content="一键连接";
            replacePhone.IsEnabled=!relayBusy&&!editing&&qrEnd==0;
            qrHint.Visibility=qrEnd>0||qrHint.Text!=""?Visibility.Visible:Visibility.Collapsed;
            linkState.Text=DeviceSummary(InstanceStamp(),paired)+(!paired?"":LinkValid("accepted",id,480)?" · 文件互传已授权":LinkValid("request",id,2)?" · 手机请求传输文件":LinkValid("invite",id,2)?" · 等待手机接受文件邀请":"");
            networkLine.Text=(System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()?"网络适配器已连接":"未连接网络")+HealthNote();
            long until=TrustedUntil(id);
            bool shared=SyncAllowed(id);
            string stamp=FullStamp(id);
            grantFull.IsEnabled=!editing&&!relayBusy&&stamp!="";
            grantFull.IsChecked=IsFull(stamp);
            nativeNote.Text=stamp==""?"先允许调用并开启对话同步。":
                grantFull.IsChecked==true?"已开启 · 重启后保留。手机可免确认续聊电脑已打开的 Codex 会话，沿用原模型、项目及工具权限。取消勾选即可停止。":
                "开启后，手机也可在电脑已打开的 Codex 会话中发消息，沿用原模型和项目权限，不再逐次确认。";
            grant.IsEnabled=trustHistory.IsEnabled=paired&&!editing&&!relayBusy;
            grant.Content=until>0?"停止免确认":"允许调用";
            trustHistory.Content=shared?"关闭同步":"开启同步";
            grantState.Text=until==0?"未授权直接调用":until==long.MaxValue?"已允许 · 仅在本次配对有效期间":"已允许至 "+DateTimeOffset.FromUnixTimeSeconds(Math.Min(until,253402214400L)).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
            syncNote.Text=shared?"同步已开启 · 仅此手机":"同步已关闭";
            displayed=id;
        }
        async System.Threading.Tasks.Task ChangeGrant(bool history){
            var id=SessionId();
            if(editing||id==""||displayed!=id){ShowRelay();return;}
            editing=true;ShowRelay();
            string file=history?historyDevice:agentFile;
            try{
                if(history?SyncAllowed(id):TrustedUntil(id)>0){
                    if(SessionId()!=id)return;
                    System.IO.File.Delete(fullFile);
                    System.IO.File.Delete(file);
                    if(!history)AI_Island.Services.LinkSession.ForgetWindows();
                    return;
                }
                var dialog=new ContentDialog{XamlRoot=grant.XamlRoot,Title=history?"开启对话同步？":"允许这台手机调用电脑智能体？",
                    Content=history?"这部手机可以查看已接入的智能体会话列表，并在打开时读取正文。可随时关闭。":
                        "本次配对有效期间，手机可以直接发起任务并接收回答。智能体可使用它获准的工具。文件传输、项目写入和敏感操作不会因此自动获准。",
                    PrimaryButtonText=history?"开启同步":"允许调用",CloseButtonText="取消",DefaultButton=ContentDialogButton.Close};
                if(await dialog.ShowAsync()!=ContentDialogResult.Primary||SessionId()!=id)return;
                Authorize(file,id,history?id:id+":"+long.MaxValue);
            }catch{qrHint.Text="权限更新失败，请检查设备连接。";}
            finally{editing=false;ShowRelay();}
        }
        grant.Click+=async (_,_)=>await ChangeGrant(false);
        grantFull.Click+=(_,_)=>{
            var id=SessionId();var stamp=FullStamp(id);
            if(editing||id==""||id!=displayed||stamp==""){ShowRelay();return;}
            try{
                if(grantFull.IsChecked==true)Authorize(fullFile,id,stamp);
                else System.IO.File.Delete(fullFile);
            }catch{qrHint.Text="完全权限未更新，请检查配对状态。";}
            finally{ShowRelay();}
        };
        trustHistory.Click+=async (_,_)=>await ChangeGrant(true);
        ShowRelay();
        var more=new Button{Content="展开"};
        Card("\uE713","连接维护","服务状态与开机重连",more);
        int advancedStart=page.Children.Count;
        var status=Text("正在检查本机服务…",13);
        var switcher=new Button{Content="检查中",IsEnabled=false};
        Process? FindWake()=>Process.GetProcessesByName("TideWake").FirstOrDefault(p=>{
            try{return string.Equals(p.MainModule?.FileName,WakeExe,StringComparison.OrdinalIgnoreCase);}catch{return false;}
        });
        string WakeId(Process p)=>p.Id+":"+p.StartTime.ToUniversalTime().Ticks;
        string InstanceStamp(){
            try{using var p=FindWake();return p==null?"":WakeId(p);}catch{return "";}
        }
        string HealthNote(){
            try{
                if(route==null)return " · 请检查固定地址配置";
                bool named=route!="";
                if(!named&&(!System.IO.File.Exists(autoFile)||!System.IO.File.Exists(keepFile)))return "";
                using var wake=FindWake();
                if(wake==null)return " · 本机服务未启动";
                string id=WakeId(wake);
                if(!named&&System.IO.File.Exists(pauseFile)&&System.IO.File.ReadAllText(pauseFile).Trim()==id)return " · 外网已暂停";
                var f=new System.IO.FileInfo(linkHealth);
                if(!f.Exists||f.Length>512||f.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint))return " · 正在恢复连接";
                var fields=System.IO.File.ReadAllText(linkHealth).Trim().Split('|');
                if(fields.Length!=3||fields[0]!=id||!long.TryParse(fields[2],out long at)||
                   DateTimeOffset.UtcNow.ToUnixTimeSeconds()-at is < -60 or > 240)return " · 正在恢复连接";
                if(named)return fields[1] switch{
                    "fixed-online"=>" · 固定入口已验证",
                    "fixed-pending"=>" · 固定入口已验证，已发送地址通知",
                    "fixed-idle" or "fixed-ready" or "fixed-unpaired"=>" · 固定入口已验证",
                    "fixed-offline"=>" · 等待固定入口恢复",
                    "fixed-backup"=>" · 固定入口离线，临时备用就绪，恢复后自动回切",
                    "fixed-invalid"=>" · 请检查固定地址配置",
                    "network"=>" · 等待网络",
                    _=>" · 正在验证固定入口"
                };
                return fields[1] switch{
                    "online"=>" · 外网已验证",
                    "network"=>" · 等待网络，联网后自动重连",
                    "checking"=>" · 正在核对连接",
                    "publishing"=>" · 正在同步新地址",
                    "component"=>" · 请检查互联组件",
                    "off"=>"",
                    _=>" · 正在自动重连"
                };
            }catch{return "";}
        }
        var tunnelPath=System.IO.Path.Combine(WakeHome,"cloudflared.exe");
        var tunnelLog=System.IO.Path.Combine(WakeHome,"phone-tunnel.log");
        var tunnelButton=new Button{Content="开启临时穿透"};
        var address=new TextBlock{TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true};
        string currentLink="",qrOrigin="";
        bool connected=false;
        Process? Tunnel()=>Process.GetProcessesByName("cloudflared").FirstOrDefault(p=>{
            try{return string.Equals(p.MainModule?.FileName,tunnelPath,StringComparison.OrdinalIgnoreCase);}catch{return false;}
        });
        void UpdateLink(){
            if(route!=""){
                currentLink=route??"";connected=false;
                address.Text=route==null?"配置无效，请在「连接方式」重新设置。":route+HealthNote();
                return;
            }
            using var tunnel=Tunnel();
            currentLink="";connected=false;
            tunnelButton.Content=tunnel==null?"开启临时穿透":"关闭穿透";
            address.Text=tunnel==null?"未开启"+HealthNote():"正在申请地址…";
            if(tunnel!=null)try{
                using var stream=new System.IO.FileStream(tunnelLog,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite|System.IO.FileShare.Delete);
                using var reader=new System.IO.StreamReader(stream);
                var buffer=new char[(int)Math.Min(stream.Length,96*1024)];
                var log=new string(buffer,0,reader.ReadBlock(buffer,0,buffer.Length));
                var results=System.Text.RegularExpressions.Regex.Matches(log,@"https://[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.z1)?\.trycloudflare\.com(?=[""'\s|/]|$)");
                if(results.Count>0){
                    currentLink=results[^1].Value;
                    connected=log.Contains("Registered tunnel connection");
                    address.Text=currentLink+"\n"+(connected?"已建立连接"+HealthNote():"已分配地址，正在连接网络。");
                }
            }catch(System.IO.IOException){}
        }
        void StopTunnel(){
            if(route!=""||ReadConnectionOrigin()!="")return;
            // Stopping the current connection never revokes the pairing. The
            // automatic recovery switch controls subsequent sign-ins.
            using var wake=FindWake();
            if(wake!=null&&System.IO.File.Exists(autoFile)){
                var tmp=pauseFile+"."+Guid.NewGuid().ToString("N")+".stage";
                try{System.IO.File.WriteAllText(tmp,WakeId(wake));System.IO.File.Move(tmp,pauseFile,true);}
                finally{if(System.IO.File.Exists(tmp))System.IO.File.Delete(tmp);}
            }
            using var t=Tunnel();
            if(t!=null){
                var owner=new System.IO.FileInfo(System.IO.Path.Combine(WakeHome,"connection.owner"));
                if(!owner.Exists||owner.Length>100||owner.Attributes.HasFlag(FileAttributes.ReparsePoint)||
                   System.IO.File.ReadAllText(owner.FullName).Trim()!=WakeId(t))throw new InvalidOperationException();
                t.Kill();if(!t.WaitForExit(1500))throw new TimeoutException();
            }
            UpdateLink();
        }
        async System.Threading.Tasks.Task StartService(){
            using var existing=FindWake();
            if(existing!=null)return;
            await global::Tide.Desktop.LinkStarter.StartAsync(WakeHome,false);
        }
        async System.Threading.Tasks.Task StartTunnel(string? previous="",Action? commit=null,CancellationToken ct=default){
            ct.ThrowIfCancellationRequested();
            if(ReadConnectionOrigin()!=previous)throw new InvalidOperationException();
            if(commit==null)System.IO.File.Delete(pauseFile);
            using var existing=Tunnel();
            if(existing!=null){commit?.Invoke();return;}
            using var bin=System.IO.File.OpenRead(tunnelPath);
            if(Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(bin,ct))!="6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264")
                throw new InvalidOperationException("穿透组件校验不匹配");
            ct.ThrowIfCancellationRequested();
            using var guard=new System.IO.FileStream(System.IO.Path.Combine(WakeHome,"connection.starting"),System.IO.FileMode.OpenOrCreate,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None);
            using var concurrent=Tunnel();
            if(ReadConnectionOrigin()!=previous)throw new InvalidOperationException();
            if(concurrent!=null){commit?.Invoke();return;}
            System.IO.File.WriteAllText(tunnelLog,"");
            using var child=Process.Start(new ProcessStartInfo(tunnelPath){
                CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=WakeHome,
                ArgumentList={"tunnel","--no-autoupdate","--protocol","http2","--logfile",tunnelLog,"--url","http://127.0.0.1:48176"}});
            if(child==null||child.HasExited)throw new InvalidOperationException("连接组件未能启动");
            // Only mark the exact verified child we launched under connection.starting.
            // Recovery must never assume that an arbitrary existing process is ours.
            var ownerPath=System.IO.Path.Combine(WakeHome,"connection.owner");
            var stage=ownerPath+"."+Guid.NewGuid().ToString("N")+".stage";
            try{
                System.IO.File.WriteAllText(stage,WakeId(child));
                System.IO.File.Move(stage,ownerPath,true);
                ct.ThrowIfCancellationRequested();
                if(child.HasExited)throw new InvalidOperationException();
                commit?.Invoke();
            }catch{
                // This exact provisional process was just created here, not by a user.
                if(!child.HasExited)child.Kill();
                throw;
            }finally{if(System.IO.File.Exists(stage))System.IO.File.Delete(stage);}
            if(commit==null)UpdateLink();
        }
        var restore=new ToggleSwitch{IsOn=System.IO.File.Exists(autoFile)};
        var fastPath=System.IO.Path.Combine(WakeHome,"fast-reconnect.enabled");
        var fastState=System.IO.Path.Combine(WakeHome,"standby.state");
        var fast=new ToggleSwitch{MinWidth=0,OnContent="开",OffContent="关",VerticalAlignment=VerticalAlignment.Center};
        Name(fast,"免注册公网热备");
        int refreshId=0;
        void RelayBusy(bool busy){
            relayBusy=busy;
            if(busy)refreshId++;
            switcher.IsEnabled=tunnelButton.IsEnabled=pairButton.IsEnabled=remember.IsEnabled=
                unpair.IsEnabled=restore.IsEnabled=changeRoute.IsEnabled=more.IsEnabled=!busy;
            fast.IsEnabled=!busy;
            ShowRelay();
        }
        tunnelButton.Click+=async (_,_)=>{
            if(relayBusy||route!=""||ReadConnectionOrigin()!="")return;
            RelayBusy(true);
            try{
                using var t=Tunnel();
                if(t!=null){StopTunnel();return;}
                await StartService();
                await StartTunnel();
                await RefreshWake();
            }catch{address.Text="启动或关闭穿透失败，请检查组件和权限。";}
            finally{RelayBusy(false);}
        };
        async System.Threading.Tasks.Task RefreshWake(){
            var request=++refreshId;
            UpdateLink();
            using var p=FindWake();
            switcher.Content=p==null?"启动":"停止";
            switcher.IsEnabled=!relayBusy;
            if(p==null){status.Text="本机服务已停止";return;}
            try{
                using var http=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(3)};
                http.DefaultRequestHeaders.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",System.IO.File.ReadAllText(System.IO.Path.Combine(WakeHome,"phone.key")).Trim());
                using var doc=JsonDocument.Parse(await http.GetStringAsync("http://127.0.0.1:48176/status"));
                if(request==refreshId)status.Text="本机在线\n"+string.Join("\n",doc.RootElement.EnumerateObject().Select(x=>x.Value.GetProperty("label").GetString()+"   "+x.Value.GetProperty("status").GetString()));
            }catch{if(request==refreshId)status.Text="服务未就绪，请稍后刷新";}
        }
        switcher.Click+=async (_,_)=>{
            if(relayBusy)return;
            RelayBusy(true);
            try{
                using var p=FindWake();
                if(p!=null){
                    StopTunnel();p.Kill();await p.WaitForExitAsync();
                    if(ManagedOrigin(route))NamedLink.Stop(WakeHome);
                    HideQr("本机服务已停止。");
                }
                else await StartService();
                await RefreshWake();
            }catch{status.Text="操作失败，请检查本机服务权限";}
            finally{RelayBusy(false);}
        };
        Card("\uE8EA","手机唤起服务","独立运行，关闭设置不会中断服务。停止后手机将无法访问。",switcher,status);
        Card("\uE774","外网连接","关闭后本次暂停。下次登录是否恢复，由下方开关决定。",tunnelButton,address);
        var tunnelHelp=glassCards[^1].Description;
        Card("\uE72C","随潮汐恢复服务","登录后自动连接已记住的手机，网络恢复后自动重试。",restore);
        var restoreHelp=glassCards[^1].Description;
        var fastMessage=Text("",13);
        Card("\uE774","临时公网热备","记住手机并开启自动恢复后，额外运行一个备用连接。已设置固定地址时优先走固定公网，仅在故障时使用临时入口，验证恢复后自动回切，不删除绑定。",fast,fastMessage);
        bool changingFast=false;
        bool FastMarker(){
            var dir=new System.IO.DirectoryInfo(WakeHome);
            var f=new System.IO.FileInfo(fastPath);
            if(dir.LinkTarget!=null||dir.Exists&&dir.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint)||
               f.LinkTarget!=null||System.IO.Directory.Exists(fastPath)||
               f.Exists&&f.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint))
                throw new System.IO.IOException();
            if(!f.Exists)return false;
            if(f.Length!=1||System.IO.File.ReadAllBytes(fastPath) is not [49])throw new System.IO.InvalidDataException();
            return true;
        }
        string FastStatus(){
            if(route==null)return "固定地址配置无效，请先检查连接方式。";
            if(SessionId()==""||!System.IO.File.Exists(keepFile))return "等待配对并记住手机。";
            if(!System.IO.File.Exists(autoFile))return "请开启「随潮汐恢复服务」。";
            using var wake=FindWake();
            if(wake==null)return "手机唤起服务未运行。";
            string stamp=WakeId(wake);
            var pause=new System.IO.FileInfo(pauseFile);
            if(pause.Exists&&pause.Length<=100&&!pause.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint)&&
               System.IO.File.ReadAllText(pauseFile).Trim()==stamp)return "外网已暂停。";
            const string pending="等待备用入口状态…";
            var stateFile=new System.IO.FileInfo(fastState);
            if(!stateFile.Exists||stateFile.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint)||
               stateFile.Length is <1 or >256)return pending;
            var parts=System.IO.File.ReadAllText(fastState).Trim().Split('|');
            if(parts.Length!=3||parts[0]!=stamp||!long.TryParse(parts[2],out var at)||
               DateTimeOffset.UtcNow.ToUnixTimeSeconds()-at is < -60 or > 240||
               stateFile.LastWriteTimeUtc<System.IO.File.GetLastWriteTimeUtc(fastPath))return pending;
            return parts[1] switch {
                "ready"=>route==""?"备用入口已就绪。":"固定公网优先 · 临时备用已就绪。",
                "checking"=>"正在验证备用入口，等待域名生效。",
                "starting"=>"正在启动备用入口…",
                "retry"=>"备用入口暂不可用，正在重试。",
                "network"=>"等待网络恢复。",
                "off"=>"备用入口未运行。",
                _=>pending
            };
        }
        void ShowFast(){
            changingFast=true;
            try{
                fast.IsOn=FastMarker();
                fast.IsEnabled=!relayBusy;
                fastMessage.Text=fast.IsOn?FastStatus():"已关闭，仅使用当前入口。";
            }catch{
                fast.IsEnabled=false;
                fastMessage.Text="热备状态暂不可读，请检查服务和本机配置。";
            }finally{changingFast=false;}
        }
        fast.Toggled+=(_,_)=>{
            if(changingFast)return;
            if(relayBusy){ShowFast();return;}
            bool on=fast.IsOn;
            try{
                if(on!=FastMarker()){
                    if(on){
                        System.IO.Directory.CreateDirectory(WakeHome);
                        if(!FastMarker()){
                            using var marker=System.IO.File.Open(fastPath,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.None);
                            marker.WriteByte((byte)'1');
                        }
                    }else System.IO.File.Delete(fastPath);
                }
                ShowFast();
            }catch{ShowFast();fastMessage.Text="热备设置未保存，请检查本机配置和目录权限。";}
        };
        void RenderRoute(string? value){
            route=value;
            bool managed=ManagedOrigin(route);
            routeSummary.Text=route switch{
                null=>"固定地址配置无效 · 请重新选择",
                ""=>"自动 · 免账号公网（推荐）。每台电脑独立连接，地址变化后自动查找。",
                _=>"优先使用已配置的固定地址 · "+(managed?"内置连接 · ":"外部连接 · ")+route
            };
            tunnelButton.Visibility=route==""?Visibility.Visible:Visibility.Collapsed;
            tunnelHelp.Text=route==""?"关闭后本次暂停。下次登录是否恢复，由下方开关决定。":
                managed?"潮汐管理这条固定连接。要更换隧道令牌或切回临时地址，请打开「连接方式」。":
                "固定隧道由 Cloudflare 管理。要停用外部入口，请在控制台移除对应路由。";
            restoreHelp.Text=route==""?"登录后自动连接已记住的手机，网络恢复后自动重试。":managed?
                "登录后随潮汐自动启动内置隧道。网络恢复后自动重连，无需另装服务。":
                "登录时恢复潮汐服务。固定隧道由独立的 Windows 服务启动，不受这个开关控制。";
        }
        RenderRoute(route);
        void HideQr(string note){
            qrEnd=0;qrImage.Source=null;qrImage.Visibility=Visibility.Collapsed;qrHint.Text=note;
            try{
                if(issued!=""&&System.IO.File.Exists(pairFile)){
                    using var guard=DeviceVault.Acquire(WakeHome);
                    if(System.IO.File.ReadAllText(PathOptions.Safe(WakeHome,"phone.pair"))==issued)System.IO.File.Delete(pairFile);
                }
            }catch{}
            issued="";
        }
        void Flag(string path,bool enabled){
            if(enabled)System.IO.File.WriteAllText(path,"1");else System.IO.File.Delete(path);
        }
        remember.Click+=(_,_)=>{
            try{
                bool enabled=remember.IsChecked==true;
                Flag(keepFile,enabled);Flag(shortFile,false);
                if(enabled){Flag(autoFile,true);restore.IsOn=true;}
                HideQr(enabled?"扫码后将保持配对。":"本次配对仅保留到电脑重启。");
            }
            catch{remember.IsChecked=System.IO.File.Exists(keepFile);qrHint.Text="设置未保存";}
        };
        restore.Toggled+=(_,_)=>{
            try{if(restore.IsOn&&route=="")System.IO.File.Delete(pauseFile);Flag(autoFile,restore.IsOn);ShowRelay();}catch{qrHint.Text="自动恢复设置保存失败";}
        };
        unpair.Click+=(_,_)=>{
            if(displayed==""||displayed!=SessionId()){ShowRelay();return;}
            try{
                HideQr("已解除配对");
                DeviceVault.Revoke(WakeHome,displayed,()=>{
                    foreach(var leaf in new[]{"agent-native","agent-allow","history-device","history-allow","accepted","request","invite"})System.IO.File.Delete(LinkFile(leaf));
                    AI_Island.Services.LinkSession.ForgetWindows();
                });
                if(route=="")StopTunnel();
            }catch{qrHint.Text="解除配对未完成，请重试。";}
            finally{ShowRelay();}
        };
        bool expanded=false;
        var lifetime=new CancellationTokenSource();
        var refreshPaths=AddPathOptions(lifetime.Token,InstanceStamp);
        async Task EnsureReady(CancellationToken ct){
            await StartService();
            using var probe=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{
                UseProxy=false,AllowAutoRedirect=false,UseCookies=false
            }){Timeout=TimeSpan.FromSeconds(2),MaxResponseContentBufferSize=131072};
            for(int i=0;;i++){
                ct.ThrowIfCancellationRequested();
                try{
                    using var response=await probe.GetAsync("http://127.0.0.1:48176/",ct);
                    if(response.IsSuccessStatusCode&&(await response.Content.ReadAsStringAsync(ct)).Contains("/pair"))return;
                }catch(System.Net.Http.HttpRequestException){}
                if(i>=15)throw new TimeoutException();
                await Task.Delay(400,ct);
            }
        }
        async Task<string> ApplyConnection(string? before,string next,NamedLink? preview,CancellationToken ct){
            if(editing||relayBusy)return "正在更新连接，请稍后重试。";
            if(before!=ReadConnectionOrigin())return "连接方式已变更，请收起后重新打开。";
            var device=SessionId();
            RelayBusy(true);
            try{
                await EnsureReady(ct);
                if(next!=""){
                    var issue=await FixedLink.VerifyAsync(next,ct);
                    // The first IPv6 edge can time out before cloudflared tries IPv4.
                    // Keep this trial alive across edge registration, never change the
                    // saved route until an independent nonce matches this PC.
                    if(preview!=null&&WorkerSetup.IsWorker(next)){
                        long until=Environment.TickCount64+90000;
                        for(int retry=1;issue!=""&&preview.Running;retry++){
                            if(!(issue.StartsWith("入口返回 5",StringComparison.Ordinal)||
                                 issue.StartsWith("公网验证超时",StringComparison.Ordinal)||
                                 issue.StartsWith("公网连接失败",StringComparison.Ordinal)||
                                 issue.StartsWith("连接中断",StringComparison.Ordinal)))break;
                            int pause=Math.Min(retry*1500,6000);
                            if(Environment.TickCount64+pause>until)break;
                            await Task.Delay(pause,ct);
                            if(!preview.Running||before!=ReadConnectionOrigin()||SessionId()!=device)break;
                            issue=await FixedLink.VerifyAsync(next,ct);
                        }
                    }
                    if(issue!="")return issue;
                }
                ct.ThrowIfCancellationRequested();
                if(changeRoute.XamlRoot==null||before!=ReadConnectionOrigin()||SessionId()!=device)
                    return "配对或入口已变更，请重新打开连接方式。";
                if(preview!=null){
                    if(next==""||!preview.Running)return "试连已结束，请重新连接隧道。";
                    preview.Commit(next);
                }else if(next==""&&device!=""){
                    // Launch before replacing a working named route and its protected token.
                    try{
                        await StartTunnel(before,()=>{
                            if(SessionId()!=device)throw new InvalidOperationException();
                            System.IO.File.Delete(pauseFile);
                            FixedLink.Save(WakeHome,"");
                        },ct);
                    }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
                    catch{return "临时连接未能启动，未切换连接方式。";}
                }else FixedLink.Save(WakeHome,next);
                if(next!=""&&(ReadConnectionOrigin()!=next||preview!=null&&!ManagedOrigin(next)))
                    return "固定地址写入后复核失败，请保留配对并重新验证。";
                string note=(next==""?"":"固定入口已验证并保存。")+(device==""?"已更新连接方式，请用手机扫码配对。":
                    "已保留配对和权限。若短期配对已离线，可能需重新扫码。");
                if(next!=""&&!restore.IsOn)note+=" 未开启自动恢复，下次登录需在连接维护中手动启动服务。";
                HideQr(note);
                return "";
            }finally{
                RenderRoute(ReadConnectionOrigin());
                RelayBusy(false);
                if(expanded&&pairButton.XamlRoot!=null)_=RefreshWake();
            }
        }
        ConfigureConnectionEditor(changeRoute,routeEditor,ApplyConnection,lifetime.Token);
        async Task Connect(bool replace){
            if(relayBusy||editing||lifetime.IsCancellationRequested)return;
            var device=SessionId();
            if(replace&&device=="")return;
            if(device!=displayed){HideQr("配对已变更，请再点一次。");ShowRelay();return;}
            if(routeEditor.Visibility==Visibility.Visible){
                HideQr("请先应用或收起下方的连接方式。");ShowRelay();return;
            }
            RenderRoute(ReadConnectionOrigin());
            var selected=route;
            if(selected==null){HideQr("请先在「连接方式」修复固定地址。");ShowRelay();return;}
            RelayBusy(true);
            progress.Visibility=Visibility.Visible;
            pairButton.Content="连接中…";
            HideQr("正在启动电脑端服务…");
            string failure="电脑端服务未响应，请检查互联组件。";
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var ct=timeout.Token;
            try{
                if(!File.Exists(WakeExe)||((selected==""||ManagedOrigin(selected))&&!File.Exists(tunnelPath))){
                    HideQr("未找到互联组件，请用完整版安装包修复。");return;
                }
                await EnsureReady(ct);
                failure=selected==""?"公网连接尚未就绪，请稍后重试。现有配对不受影响。":
                    "固定地址尚未连到本机。原配置已保留，可在「连接方式」切回免账号公网。";
                (string Origin,bool Live) Inspect(){UpdateLink();return(currentLink,connected);}
                bool Alive(){using var t=Tunnel();return t!=null;}
                var origin=await SmartConnect.ReadyAsync(selected,()=>StartTunnel(ct:ct),Inspect,Alive,
                    msg=>qrHint.Text=msg,ct);
                if(origin==""){HideQr(failure);return;}
                var choice=SmartConnect.AfterProof(selected,ReadConnectionOrigin(),device,SessionId(),replace,origin,currentLink);
                if(choice==SmartConnect.Decision.Retry){HideQr("配对或入口已变化，请重新连接。");return;}
                if(choice==SmartConnect.Decision.Reconnected){
                    HideQr("公网已验证，原手机可直接连接。无需重新扫码。");return;
                }
                qrOrigin=origin;
                qrHint.Text="正在生成配对码…";
                failure="生成二维码失败，请重试。";
                string code=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                using var data=QRCoder.QRCodeGenerator.GenerateQrCode(origin+"#pair="+code,QRCoder.QRCodeGenerator.ECCLevel.M);
                using var png=new QRCoder.PngByteQRCode(data);
                using var buffer=new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using var writer=new Windows.Storage.Streams.DataWriter(buffer);
                writer.WriteBytes(png.GetGraphic(8));
                await writer.StoreAsync();writer.DetachStream();buffer.Seek(0);
                var bmp=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                await bmp.SetSourceAsync(buffer);
                if(pairButton.XamlRoot==null||lifetime.IsCancellationRequested)return;
                UpdateLink();
                if(SmartConnect.AfterProof(selected,ReadConnectionOrigin(),device,SessionId(),replace,origin,currentLink)!=SmartConnect.Decision.Pair){
                    HideQr("配对或入口已变化，请重新连接。");return;
                }
                qrEnd=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+120;
                issued=qrEnd+":"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(code)));
                bool keep=device!=""?File.Exists(keepFile):remember.IsChecked==true;
                if(!keep&&!System.IO.File.Exists(shortFile))issued+=":boot";
                if(keep)issued+=":keep";
                using(var guard=DeviceVault.Acquire(WakeHome)){
                    if(device!=SessionId()){HideQr("设备已变化，请重新生成二维码。");return;}
                    DeviceVault.IssueLocked(WakeHome,issued);
                }
                qrImage.Source=bmp;qrImage.Visibility=Visibility.Visible;
                qrHint.Text=replace?"扫码后会替换原手机 · 120 秒有效":"用手机潮汐扫码 · 120 秒有效";
                qrImage.StartBringIntoView(new BringIntoViewOptions{VerticalAlignmentRatio=.5,AnimationDesired=true});
            }catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
            catch{HideQr(failure);}
            finally{
                progress.Visibility=Visibility.Collapsed;
                pairButton.Content=qrEnd>0?"换一个码":"一键连接";
                RelayBusy(false);
                if(expanded&&pairButton.XamlRoot!=null)_=RefreshWake();
            }
        }
        pairButton.Click+=async (_,_)=>await Connect(qrEnd>0&&SessionId()!="");
        replacePhone.Click+=async (_,_)=>await Connect(true);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
        timer.Tick+=(_,_)=>{
            if(pairButton.XamlRoot==null){timer.Stop();return;}
            if(!relayBusy){
                var latest=ReadConnectionOrigin();
                if(latest!=route)RenderRoute(latest);
            }
            ShowRelay();
            if(expanded){ShowFast();refreshPaths();}
            if(qrEnd>0||expanded)UpdateLink();
            if(qrEnd>0){
                long left=qrEnd-DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if(!System.IO.File.Exists(pairFile)){HideQr("二维码已使用，请在手机查看连接结果。");ShowRelay();}
                else if(currentLink!=qrOrigin||left<=0){HideQr("二维码已失效，请重新连接。");ShowRelay();}
                else qrHint.Text=(displayed==""?"打开手机潮汐扫码":"扫码后会替换原手机")+" · 剩余 "+left+" 秒";
            }
        };
        pairButton.Loaded+=(_,_)=>timer.Start();
        void CancelConnection(object sender,WindowEventArgs args)=>lifetime.Cancel();
        Closed+=CancelConnection;
        pairButton.Unloaded+=(_,_)=>{Closed-=CancelConnection;timer.Stop();lifetime.Cancel();HideQr("");};
        var extras=page.Children.Skip(advancedStart).ToArray();
        foreach(var entry in extras)entry.Visibility=Visibility.Collapsed;
        more.Click+=(_,_)=>{
            expanded=!expanded;
            if(expanded){ShowFast();refreshPaths();_=RefreshWake();}
            foreach(var entry in extras)entry.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            more.Content=expanded?"收起":"展开";
        };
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
            var songs=new ListView{MaxHeight=216,SelectionMode=ListViewSelectionMode.Multiple,Visibility=Visibility.Collapsed};
            var origin=new ComboBox{Width=139};
            var search=new TextBox{PlaceholderText="搜索歌曲、歌手"};
            var remove=new Button{Content="移除选中",IsEnabled=false};
            var tools=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,Visibility=Visibility.Collapsed};
            tools.Children.Add(origin);tools.Children.Add(remove);
            search.Visibility=Visibility.Collapsed;
            var hint=Text("",12);
            TideMusic.LocalHearts.Song[] all=[],visible=[];
            void Filter(){
                visible=all.Where(x=>(origin.SelectedIndex<=0||x.Player==origin.SelectedItem as string)&&
                    (x.Title+" "+x.Artist).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
                songs.SelectedItems.Clear();
                songs.ItemsSource=visible.Select(x=>x.Title+"  —  "+x.Artist+"   ·   "+x.Player).ToArray();
                hint.Text=$"共 {visible.Length} 首 · 只管理本地喜欢，不影响播放器账号";
            }
            origin.SelectionChanged+=(_,_)=>Filter();
            search.TextChanged+=(_,_)=>Filter();
            songs.SelectionChanged+=(_,_)=>remove.IsEnabled=songs.SelectedItems.Count>0;
            remove.Click+=async (_,_)=>{
                var picked=songs.SelectedRanges.SelectMany(r=>Enumerable.Range(r.FirstIndex,(int)r.Length)).Select(i=>visible[i]).ToArray();
                if(picked.Length==0)return;
                var ask=new ContentDialog{XamlRoot=library.XamlRoot,Title=$"移除 {picked.Length} 首本地喜欢？",Content="不会取消音乐软件里的红心。",PrimaryButtonText="移除",CloseButtonText="取消"};
                if(await ask.ShowAsync()!=ContentDialogResult.Primary)return;
                show.IsEnabled=songs.IsEnabled=origin.IsEnabled=search.IsEnabled=remove.IsEnabled=false;
                try{
                    var db=TideMusic.LocalHearts.Library;
                    all=await Task.Run(()=>{db.Remove(picked);return db.Read().ToArray();});
                    if(!closed)Filter();
                }catch{if(!closed)hint.Text="移除失败，请重新打开列表";}
                finally{if(!closed){show.IsEnabled=songs.IsEnabled=origin.IsEnabled=search.IsEnabled=true;remove.IsEnabled=songs.SelectedItems.Count>0;}}
            };
            int generation=0;
            show.Click+=async (_,_)=>{
                int ticket=++generation;
                if(songs.Visibility==Visibility.Visible){
                    show.Content="本地喜欢";songs.Visibility=tools.Visibility=search.Visibility=Visibility.Collapsed;songs.ItemsSource=null;hint.Text="";return;
                }
                show.Content="收起本地喜欢";songs.Visibility=Visibility.Visible;
                try{
                    var items=await Task.Run(()=>TideMusic.LocalHearts.Library.Read().ToArray());
                    if(closed||generation!=ticket)return;
                    all=items;origin.ItemsSource=new[]{"全部来源"}.Concat(all.Select(x=>x.Player).Distinct().Order()).ToArray();
                    origin.SelectedIndex=0;search.Text="";tools.Visibility=search.Visibility=Visibility.Visible;Filter();
                }catch{if(!closed&&generation==ticket)hint.Text="读取失败，已保留原文件。";}
            };
            library.Children.Add(show);library.Children.Add(tools);library.Children.Add(search);library.Children.Add(hint);library.Children.Add(songs);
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
        accountView=null;
        pendingLogin=null;
        updateView=null;
        layoutView=null;
        glassCards.Clear();paintedClassic=null;
        rows=null;manager=null;
        islandInfo=null;toastInfo=null;lyricInfo=null;fontPicker=null;islandButtons.Clear();
        page.Children.Clear();origins.Clear();toggles.Clear();sliders.Clear();summary=null;strip=null;
        if(i==titles.Length+3){Accounts();Sync();scroll.ChangeView(null,0,null,true);return;}
        if(i==titles.Length+1){TicketPage();Sync();scroll.ChangeView(null,0,null,true);return;}
        if(i==titles.Length+2){WakePage();scroll.ChangeView(null,0,null,true);return;}
        if(i==titles.Length){
            heading.Text="关于潮汐桌面";
            sub.Text="Tide Desktop   ·   Windows 11 x64   ·   WinUI 3";
            const string repo="https://github.com/oppenheimerscott22-cyber/TideDock";
            static HyperlinkButton Link(string text,string url)=>new(){Content=text,NavigateUri=new Uri(url)};
            Card("\uE7F4","潮汐桌面  "+DisplayVersion,"潮汐坞与顶部智能岛可独立开关，无需 Windhawk。",Link("访问官网","https://oppenheimerscott22-cyber.github.io/TideDock/"));
            if(update.ValueKind==JsonValueKind.Object)Updates();
            else Card("\uE896","应用更新","此版本的更新由 Microsoft Store 管理。",Link("更新说明",repo+"/releases/latest"));
            Card("\uE943","开源项目","MIT 许可证  ·  © 2026 TideDock contributors",Link("查看源码",repo));
            var tickets=new Button{Content="填写工单"};
            tickets.Click+=(_,_)=>nav.SelectedItem=nav.FooterMenuItems[1];
            Card("\uE939","反馈问题","填写问题描述、复现步骤，或跟进已提交的工单。",tickets);
            Sync();scroll.ChangeView(null,0,null,true);
            return;
        }
        heading.Text=titles[i];sub.Text=intros[i].Replace("潮汐桌面 1.0","潮汐桌面 "+DisplayVersion);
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
            Option("\uE7F4","多屏窗口自适应","插拔屏幕后，按缩放比例调整普通窗口。接回原屏时恢复本次运行中记住的位置和大小。");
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
            Card("\uECA5","潮汐栖境","桌面收纳、组件分组与工作场景。先预览，原桌面布局保持不变。",ActionButton("管理组件","tideSpace"));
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
            Option("\uE8D6","音乐与视频联动","悬停音乐胶囊或歌词，展开切歌、播放和喜欢。播放器红心与本地喜欢独立操作，未开放时不会自动转存。中键点击主岛可再次呼出。");
            Option("\uE8D2","桌面歌词","接管网易云或 QQ 音乐的桌面歌词，仅在本机识别。关掉此处开关即恢复原歌词。");
            Option("\uE93C","顶边黑胶唱片","沿顶边露出下半圆。播放时合拢旋转，暂停时碎裂，结束会话后消散。单击播放或暂停，右键展开歌词控制。");
            Option("\uE715","Windows 通知气泡","本机临时显示新通知，点击可打开通知中心。默认保留右下角横幅。");
            Option("\uE72E","消息隐私模式","悬停再显示正文。点顶部未读数或底栏时钟回看本次运行的提醒；中键固定，滚轮翻阅同一联系人，右键或横甩确认。记录仅留在内存。");
            Option("\uE7E7","仅在智能岛弹出","临时关闭 ChatGPT、聊天、办公、浏览器等已适配应用的系统横幅，保留通知中心和声音。退出或断连时恢复。系统重要提醒和软件自绘弹窗除外。");
            Option("\uE7F4","应用闪烁提醒","任务栏闪烁时显示应用名。点击返回对应窗口，重复闪烁自动合并。");
            Option("\uE896","任务进度气泡","提醒坞检测到的复制、下载进度及 Codex 任务完成。不会把进度消失视为完成。");
            Option("\uE945","本地智能体状态读取","读取本机会话日志，在岛上分裂显示模型、速率和完成摘要，并点亮坞中图标。");
            Option("\uE8BD","微信与 QQ 消息预览","读取本机通知和窗口画面，默认仅在本机识别。预览可能显示消息正文。");
            Option("\uE753","云端截图识别","开启后将微信、QQ 窗口截图发送给 DeepSeek 识别，可能包含聊天内容并产生费用。需自行配置密钥。");
            Option("\uE9CA","云账户余额","仅在开启时自动查询已启用的账户。消费账本保存在本机。");
            var accountLink=new Button{Content="打开账户中心"};
            accountLink.Click+=(_,_)=>ShowAccounts();
            Card("\uE77B","账户管理中心","连接智能体套餐和云账户，设置首页余额栏及提醒。",accountLink);
            Option("\uE706","天气服务","联网获取天气。自动模式会通过公网 IP 估计地区，也可在岛内选择城市。");
            break;
        case 5:
            DiskManager();
            strip=ActionButton("切换 8 秒","strip");
            Card("\uE7C4","临时使用系统任务栏","8 秒后自动返回潮汐桌面。",strip);
            Card("\uECA5","桌面图标","切换 Windows 桌面图标的显示与隐藏，不删除文件。",ActionButton("切换显隐","icons"));
            Card("\uE7E8","退出并恢复 Windows 任务栏","本次退出不改变登录启动设置。",ActionButton("退出潮汐桌面","quit"));
            break;
        }
        Sync();scroll.ChangeView(null,0,null,true);
    }
}
