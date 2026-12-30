using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TideDock.Services;
using TideDock.Native;
using TideDock.Views;
using Forms=System.Windows.Forms;
using Gdi=System.Drawing;

namespace TideDock;

internal sealed partial class App : Application {
    const string Single=@"Local\TideDock.2026";
#if TIDE_STORE
    internal static string Home => global::Windows.Storage.ApplicationData.Current.LocalFolder.Path;
#else
    const string StartupKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static readonly string Home=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","data"));
#endif
    static readonly string Config=Path.Combine(Home,"settings.json");
    System.Diagnostics.Process? panel;
    readonly Dictionary<string,(Forms.ToolStripMenuItem Item, Action<bool> Set)> switches=new();
    internal sealed class Settings {
        public string ReleaseChannel {get;set;}="auto";
        public bool CheckAtStartup {get;set;}=true;
        public string IgnoredRelease {get;set;}="";
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string,JsonElement>? Additional {get;set;}
        public int CapsuleFont {get;set;}
        public int ZoomPercent {get;set;}=20;
        public int PreviewDelay {get;set;}=335;
        public void Normalize(){
            CapsuleFont=Math.Clamp(CapsuleFont,0,4);
            ZoomPercent=Math.Clamp(ZoomPercent,5,35);
            PreviewDelay=Math.Clamp(PreviewDelay,150,900);
        }
        public bool Focus {get;set;}=true;
        public bool Lens {get;set;}=true;
        public bool Windows {get;set;}=true;
        public bool Links {get;set;}=true;
        public bool Adaptive {get;set;}=true;
        public bool RememberScreenLayouts {get;set;}=true;
        public bool FitWindows {get;set;}=true;
        public bool FileRepair {get;set;}=false;
        public bool ShellGlass {get;set;}
        public bool DesktopDoubleClick {get;set;}
        public bool ExplorerSurface {get;set;}
        public bool NativeExplorer {get;set;}
        public string[] MediaSources {get;set;}=[];
        public string[] InboxSources {get;set;}=[];
        public bool StartSurface {get;set;}
        public bool NoticeSurface {get;set;}
        public bool TideQuickSettings {get;set;}=true;
        public bool SettingsSurface {get;set;}
        public bool Motion {get;set;}=true;
        public string[] FrostApps {get;set;}=[];
        public bool GlobalFrost {get;set;}
        public bool LiquidGlass {get;set;}=true;
        public string[] FrostExcluded {get;set;}=[];
        public bool AgentFeed {get;set;}
        public bool IslandEnabled {get;set;}=true;
        public bool DockEnabled {get;set;}=true;
        public bool IslandMessages {get;set;}
        public bool PrivateCards {get;set;}=true;
        public bool IslandMedia {get;set;}=true;
        public bool IslandLyrics {get;set;}
        public bool EdgeRecord {get;set;}=true;
        public bool IslandTasks {get;set;}=true;
        public bool IslandFlashes {get;set;}=true;
        public bool IslandNotifications {get;set;}
        public bool IslandOnlyBanners {get;set;}
        public bool IslandCloud {get;set;}
        public bool IslandWeather {get;set;}
        public bool IslandBalances {get;set;}
        public bool TrayMaterial {get;set;}=true;
    }
    Settings prefs=new();
    IslandHost? island;
    bool shared;
    void IslandChanged(){
        bool next=island?.Ready==true;
        if(next!=shared){
            shared=next;
            StopFeeds();
            if(dock!=null)StartFeeds();
        }
        SendOptions();
        NotifyRelease();
        SyncPanel();
    }
    void SendOptions(){
        if(island?.Ready!=true)return;
        island.Send("font:"+prefs.CapsuleFont);
        island.Send("options:"+string.Join(",",prefs.IslandMessages?"messages":"",
                prefs.PrivateCards?"private-cards":"",
                prefs.IslandCloud&&prefs.IslandMessages?"cloud":"",
                prefs.IslandWeather?"weather":"",prefs.IslandBalances?"balances":"",
                prefs.IslandMedia?"media":"",prefs.IslandTasks?"tasks":"",
                prefs.IslandLyrics && prefs.IslandMedia?"lyrics":"",
                prefs.EdgeRecord?"":"record-off",
                prefs.IslandFlashes?"flashes":"",prefs.IslandNotifications?"toasts":"",
                prefs.IslandNotifications && prefs.IslandOnlyBanners?"island-banners":""));
    }
    void IslandCommand(string command){
        if(island?.Ready!=true || !island.Send(command))Notice("请先开启顶部智能岛并等待连接。",true);
    }
    Forms.NotifyIcon? tray;
    Space.SpaceHost? habitat;
    internal static TideDesktop? SpaceDock=>(Current as App)?.dock;
    Space.SpaceHost Habitat=>habitat??=new Space.SpaceHost(Home,()=>island?.Ready==true?island.SpaceNow?.Invoke()??default:default,
        IslandCommand,active=>island?.Send(active?"files:drag":"files:end"),
        path=>{if(Present(0))surfaces[0]?.SpaceFolder(path);});
    internal static void OpenSpace(){
        if(Current is not App a)return;
        DismissPanels();GlassMenu.Dismiss();
        a.Habitat.Open();
    }
    internal static void OpenOrbit(){
        if(Current is App a){GlassMenu.Dismiss();a.Habitat.ShowRing();}
    }
    Forms.ContextMenuStrip menu=new();
    Action? prepareMenu;
    Gdi.Icon? icon;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly List<(EventWaitHandle Signal, RegisteredWaitHandle Reg)> commands=new();
    CancellationTokenSource? running;
    TideDesktop? dock;
    AgentSample[] others=[];
    bool codex,agy;
    string state="";
    public static void Log(string s){
        try{
            Directory.CreateDirectory(Home);
            var p=Path.Combine(Home,"dock.log");
            if(new FileInfo(p) is {Exists:true,Length:>98304})File.WriteAllText(p,"");
            File.AppendAllText(p,$"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {s}\r\n");
        }catch{}
    }
    [STAThread]
    public static void Main(string[] args){
        string cmd=args.FirstOrDefault()??"";
        using var singleton=new Mutex(true,Single,out bool first);
        if(cmd=="--login"){
            // A manual launch may have beaten the login trigger. Never open settings twice.
            if(!first)return;
            WaitForShell();
        }
        if(!first || cmd is "--quit" or "--pause" or "--resume" or "--tray" or "--replay-intro"){
            if(cmd=="--space-file"&&args.Length==2){Space.SpaceShell.Send(args[1]);return;}
            if(EventWaitHandle.TryOpenExisting(Single+(Array.IndexOf(PageArgs,cmd)>=0?cmd:(cmd switch{"--cards"=>".cards","--orbit"=>".orbit","--space"=>".space","--quit"=>".exit","--pause"=>".pause","--resume"=>".resume","--tray"=>".tray","--strip"=>".strip","--replay-intro"=>".intro",_=>".menu"})),out var ev)){
                using(ev)ev.Set();
            }
            return;
        }
        TideNotices.BannerLease.Recover(0);
        try{new App{ShutdownMode=ShutdownMode.OnExplicitShutdown}.Run();}
        catch(Exception e){Log("startup "+e.GetType().Name);}
        finally{singleton.ReleaseMutex();}
    }
    static Gdi.Icon Logo(){
        try{return new Gdi.Icon(Path.Combine(AppContext.BaseDirectory,"TideDock.ico"),32,32);}
        catch{return Gdi.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??(Gdi.Icon)Gdi.SystemIcons.Application.Clone();}
    }
    void Command(string suffix,Action callback){
        var sync=new EventWaitHandle(false,EventResetMode.AutoReset,Single+suffix);
        var reg=ThreadPool.RegisterWaitForSingleObject(sync,(_,_)=>{if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(callback);},null,-1,false);
        commands.Add((sync,reg));
    }
    readonly DispatcherTimer deferred=new(){Interval=TimeSpan.FromMilliseconds(250)};
    void Save(){
        deferred.Stop();
        try{
            Directory.CreateDirectory(Home);
            File.WriteAllText(Config+".tmp",JsonSerializer.Serialize(prefs,new JsonSerializerOptions{WriteIndented=true}));
            File.Move(Config+".tmp",Config,true);
            Notice("更改已保存");
        }catch(Exception e){Log("save "+e.GetType().Name);Notice("保存失败 · 请检查目录权限或磁盘空间",true);}
    }
    int RequestedSurfaces=>(prefs.ExplorerSurface?1:0)|(prefs.StartSurface?2:0)|(prefs.NoticeSurface?4:0)|(prefs.SettingsSurface?8:0);
    long nextBridge;
    void RefreshThemes(){
        if(!ShellThemes.Current.Refresh() || dock==null)return;
        dock.Surfaces=RequestedSurfaces & ~ShellThemes.Current.Blocked;
        dock.Invalidate();
    }
    void Apply(){
        foreach(var panel in surfaces)if(panel!=null){panel.LiquidGlass=prefs.LiquidGlass;panel.MotionEnabled=prefs.Motion;}
        GlassMenu.Motion=prefs.Motion;
        GlassMenu.Liquid=TrayGlass.Liquid=prefs.LiquidGlass;
        habitat?.ThemeChanged();
        TideQuick.Enabled=prefs.TideQuickSettings;
        if(!TideQuick.Available)TideQuick.Release();
        if(dock==null)return;
        dock.LiquidGlass=prefs.LiquidGlass;
        dock.ZoomPercent=prefs.ZoomPercent;dock.PreviewDelay=prefs.PreviewDelay;
        dock.Focus=prefs.Focus;dock.Previews=prefs.Windows;dock.Links=prefs.Links;
        dock.TaskBubbles=prefs.IslandEnabled&&prefs.IslandTasks;
        dock.AlertBubbles=prefs.IslandEnabled&&prefs.IslandFlashes;
        dock.Lens=prefs.Lens;dock.Adaptive=prefs.Adaptive;
        dock.Layouts.Enabled=prefs.RememberScreenLayouts;
        dock.WindowFit.Enabled=prefs.FitWindows;
        dock.Frost.SetPolicy(prefs.GlobalFrost,prefs.FrostApps??[],prefs.FrostExcluded??[]);
        dock.FileRepair=prefs.FileRepair;dock.Motion=prefs.Motion;
        dock.DesktopDoubleClick=prefs.DesktopDoubleClick;
        dock.Surfaces=RequestedSurfaces & ~ShellThemes.Current.Blocked;
        TrayGlass.Enabled=prefs.TrayMaterial;
        if(!prefs.TrayMaterial)TrayGlass.Close();
        dock.Invalidate();
    }
    internal static void FrostOption(Forms.ContextMenuStrip model,nint h){
        if(Current is not App app || AppFrost.Identify(h) is not string path)return;
        var exe=Path.GetFileName(path);
        if(!app.prefs.LiquidGlass && exe.Equals("Notepad.exe",StringComparison.OrdinalIgnoreCase)){
            model.Items.Add(new Forms.ToolStripMenuItem("经典模式 · 记事本保留原生背景"){Enabled=false});
            return;
        }
        bool global=app.prefs.GlobalFrost;
        var excluded=app.prefs.FrostExcluded??[];
        if(excluded.Contains(exe,StringComparer.OrdinalIgnoreCase)){
            model.Items.Add(new Forms.ToolStripMenuItem("毛玻璃已排除 · 在设置中管理"){Enabled=false});
            return;
        }
        var item=new Forms.ToolStripMenuItem("此应用毛玻璃"){
            Checked=global||(app.prefs.FrostApps??[]).Contains(path,StringComparer.OrdinalIgnoreCase),Tag=true};
        item.Click+=(_,_)=>{
            if(!string.Equals(AppFrost.Identify(h),path,StringComparison.OrdinalIgnoreCase)||global!=app.prefs.GlobalFrost)return;
            if(global){app.EditExclusion(exe,true);return;}
            var set=new HashSet<string>(app.prefs.FrostApps??[],StringComparer.OrdinalIgnoreCase);
            if(!set.Remove(path))set.Add(path);
            app.prefs.FrostApps=set.ToArray();app.Save();app.Apply();
        };
        model.Items.Add(item);
    }
    void EditExclusion(string input,bool add){
        var name=Path.GetFileName(input.Trim().Trim('"'));
        if(name.Length<5 || name.Length>255 || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
           !name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){
            Notice("请填写程序名，例如 example.exe",true);return;
        }
        var names=new SortedSet<string>(prefs.FrostExcluded??[],StringComparer.OrdinalIgnoreCase);
        if(add)names.Add(name);else names.Remove(name);
        prefs.FrostExcluded=names.ToArray();
        Apply();Save();
    }
    void Toggle(string caption,Func<bool> get,Action<bool> set){
        var item=new Forms.ToolStripMenuItem(caption){Checked=get(),Tag=true};
        void Change(bool value){
            try{set(value);item.Checked=get();Save();Apply();}
            catch(Exception ex){Log("toggle "+ex.GetType().Name);Notice("更改失败 · 请检查系统权限",true);}
            SyncPanel();
        }
        item.Click+=(_,_)=>Change(!get());
        switches.Add(caption,(item, Change));
        menu.Items.Add(item);
    }
#if TIDE_STORE
    global::Windows.ApplicationModel.StartupTask? startup;
    bool Automatic()=>startup?.State is global::Windows.ApplicationModel.StartupTaskState.Enabled or global::Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
    async void SetStartup(bool enabled)=>await UpdateStoreStartup(enabled);
    async System.Threading.Tasks.Task UpdateStoreStartup(bool? enable){
        try{
            startup??=await global::Windows.ApplicationModel.StartupTask.GetAsync("TideStartup");
            if(enable==true && !Automatic())await startup.RequestEnableAsync();
            if(enable==false && Automatic())startup.Disable();
            if(enable.HasValue && Automatic()!=enable.Value)Notice("请在 Windows 设置 → 应用 → 启动中检查权限。",true);
        }catch(Exception ex){Log("startup task: "+ex.GetType().Name);}
        if(!Dispatcher.HasShutdownStarted && switches.TryGetValue("登录时启动",out var toggle)){
            toggle.Item.Checked=Automatic();SyncPanel();
        }
    }
#else
    static bool Automatic(){
#if TIDE_DEVELOPMENT
        if(LoginTask(null,Environment.ProcessPath!) is bool state)return state;
#endif
        using var k=Registry.CurrentUser.OpenSubKey(StartupKey);
        return k?.GetValue("TideDock") is string s && s.Contains(Environment.ProcessPath!,StringComparison.OrdinalIgnoreCase);
    }
    static void SetStartup(bool opt){
#if TIDE_DEVELOPMENT
        if(LoginTask(opt,Environment.ProcessPath!)!=null)return;
#endif
        using var k=Registry.CurrentUser.CreateSubKey(StartupKey);
        if(opt)k.SetValue("TideDock","\""+Environment.ProcessPath+"\"");
        else if(Automatic())k.DeleteValue("TideDock",false);
    }
#endif
    protected override void OnStartup(StartupEventArgs e){
        base.OnStartup(e);
        try{if(File.Exists(Config))prefs=JsonSerializer.Deserialize<Settings>(File.ReadAllText(Config))??new();}catch(JsonException){Log("using default settings");}
        deferred.Tick+=(_,_)=>Save();
        prefs.Normalize();
        if(prefs.ShellGlass){
            prefs.ExplorerSurface=prefs.StartSurface=prefs.NoticeSurface=prefs.SettingsSurface=true;
            prefs.ShellGlass=false;
        }
        island=new IslandHost(Dispatcher,IslandChanged,(active,done,rows)=>{
            if(!prefs.AgentFeed)return;
            codex=active;others=rows;Changed(done);
        });
        island.ManagePhone=()=>OpenSettingsPanel(false,true);
        island.OpenUpdates=()=>OpenSettingsPanel(true);
        island.OpenAccounts=()=>OpenSettingsPanel(false,showAccounts:true);
        island.AccountsChanged=()=>SyncPanel();
        island.Notices=UpdateNotices;
        island.OpenNotices=()=>{if(!Present(2))DockSystemZone.NativeNotification();};
        island.DragHint=kinds=>dock?.DragHint(kinds);
        icon=Logo();
        menu.ShowImageMargin=false;menu.ShowCheckMargin=true;
        var info=new Forms.ToolStripMenuItem("潮汐坞  ·  正在识别屏幕"){Enabled=false};
        var pause=new Forms.ToolStripMenuItem("暂停动效");
        var replay=new Forms.ToolStripMenuItem("预览上下联动入场");
        replay.Click+=(_,_)=>ReplayEntrance();
        pause.Click+=(_,_)=>{if(dock==null)StartDock();else PauseDock();};
        var icons=new Forms.ToolStripMenuItem();
        icons.Click+=(_,_)=>TideDock.Native.ShellAdapter.ToggleIcons();
        prepareMenu=()=>{
            icons.Text=TideDock.Native.ShellAdapter.IconsVisible()?"隐藏桌面图标":"显示桌面图标";
            info.Text=dock==null?"潮汐坞  ·  已暂停":$"潮汐坞  ·  {dock.Monitors} 屏  /  {dock.Groups} 组窗口";
            pause.Text=dock==null?"恢复底部坞":"暂停底部坞";
            replay.Enabled=(dock!=null || island?.Ready==true) && CanWelcome;
        };
        menu.Items.Add(info);menu.Items.Add("打开设置中心",null,(_,_)=>ShowSettings());menu.Items.Add(new Forms.ToolStripSeparator());
        string[] pages=["文件","开始与搜索","通知与日历","Windows 设置"];
        menu.Items.Add("潮汐栖境 · 桌面组件",null,(_,_)=>OpenSpace());
        Command(".space",OpenSpace);
        Space.SpaceShell.Listen(p=>Dispatcher.InvokeAsync(()=>Habitat.Quick([p])),Dispatcher);
        Command(".orbit",OpenOrbit);
        Command(".cards",()=>Habitat.RestoreCardsNow());
        for(int i=0;i<pages.Length;i++){
            int index=i;
            menu.Items.Add(pages[i],null,(_,_)=>Present(index));
            Command(PageArgs[i],()=>Present(index));
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        Toggle("顶部智能岛",()=>prefs.IslandEnabled,v=>{
            prefs.IslandEnabled=v;island.Configure(v,prefs.AgentFeed);
        });
        Toggle("底部任务栏",()=>prefs.DockEnabled,v=>{
            prefs.DockEnabled=v;
            if(v)StartDock();else PauseDock();
        });
        int privateOptions=menu.Items.Count;
        Toggle("音乐与视频联动",()=>prefs.IslandMedia,v=>{prefs.IslandMedia=v;SendOptions();});
        Toggle("桌面歌词",()=>prefs.IslandLyrics,v=>{prefs.IslandLyrics=v;SendOptions();});
        Toggle("顶边黑胶唱片",()=>prefs.EdgeRecord,v=>{prefs.EdgeRecord=v;SendOptions();});
        Toggle("任务进度气泡",()=>prefs.IslandTasks,v=>{prefs.IslandTasks=v;SendOptions();});
        Toggle("应用闪烁提醒",()=>prefs.IslandFlashes,v=>{prefs.IslandFlashes=v;SendOptions();});
        Toggle("Windows 通知气泡",()=>prefs.IslandNotifications,v=>{prefs.IslandNotifications=v;SendOptions();});
        Toggle("消息隐私模式",()=>prefs.PrivateCards,v=>{prefs.PrivateCards=v;SendOptions();});
        Toggle("仅在智能岛弹出",()=>prefs.IslandOnlyBanners,v=>{prefs.IslandOnlyBanners=v;SendOptions();});
        Toggle("微信与 QQ 消息预览",()=>prefs.IslandMessages,v=>{
            prefs.IslandMessages=v;
            if(!v){prefs.IslandCloud=false;switches["云端截图识别"].Item.Checked=false;}
            SendOptions();
        });
        Toggle("云端截图识别",()=>prefs.IslandCloud,v=>{prefs.IslandCloud=prefs.IslandMessages&&v;SendOptions();});
        Toggle("天气服务",()=>prefs.IslandWeather,v=>{prefs.IslandWeather=v;SendOptions();});
        Toggle("云账户余额",()=>prefs.IslandBalances,v=>{prefs.IslandBalances=v;SendOptions();});
        for(int k=privateOptions;k<menu.Items.Count;k++)menu.Items[k].Available=false;
        Toggle("液态焦点",()=>prefs.Focus,v=>prefs.Focus=v);
        Toggle("独立图标放大",()=>prefs.Lens,v=>prefs.Lens=v);
        Toggle("窗口星群",()=>prefs.Windows,v=>prefs.Windows=v);
        Toggle("应用状态联动",()=>prefs.Links,v=>prefs.Links=v);
        Toggle("副屏自适应",()=>prefs.Adaptive,v=>prefs.Adaptive=v);
        Toggle("多屏布局记忆",()=>prefs.RememberScreenLayouts,v=>prefs.RememberScreenLayouts=v);
        Toggle("多屏窗口自适应",()=>prefs.FitWindows,v=>prefs.FitWindows=v);
        Toggle("全局应用毛玻璃",()=>prefs.GlobalFrost,v=>prefs.GlobalFrost=v);
        Toggle("底栏液态玻璃",()=>prefs.LiquidGlass,v=>prefs.LiquidGlass=v);
        Toggle("托盘玻璃",()=>prefs.TrayMaterial,v=>prefs.TrayMaterial=v);
        Toggle("文件窗口对比度修复",()=>prefs.FileRepair,v=>prefs.FileRepair=v);
        Toggle("双击桌面空白处",()=>prefs.DesktopDoubleClick,v=>prefs.DesktopDoubleClick=v);
        int firstSurface=menu.Items.Count;
        Toggle("资源管理器",()=>prefs.ExplorerSurface,v=>prefs.ExplorerSurface=v);
        Toggle("开始与搜索",()=>prefs.StartSurface,v=>prefs.StartSurface=v);
        Toggle("通知与日历",()=>prefs.NoticeSurface,v=>prefs.NoticeSurface=v);
        Toggle("潮汐快速设置",()=>prefs.TideQuickSettings,v=>prefs.TideQuickSettings=v);
        Toggle("Windows 设置",()=>prefs.SettingsSurface,v=>prefs.SettingsSurface=v);
        for(int i=firstSurface;i<menu.Items.Count;i++)menu.Items[i].Available=false;
        Toggle("弹出与收拢动效",()=>prefs.Motion,v=>{
            prefs.Motion=v;
            if(!v)CueIsland(0,false);
        });
        menu.Items.Add(replay);
        Toggle("本地智能体状态读取",()=>prefs.AgentFeed,v=>{
            prefs.AgentFeed=v;
            island.Configure(prefs.IslandEnabled,v);
            StopFeeds();if(dock!=null)StartFeeds();
        });
        menu.Items.Add(icons);
        menu.Items.Add("切换到 Windows 任务栏 8 秒",null,(_,_)=>dock?.ShowStrip());
        menu.Items.Add(new Forms.ToolStripSeparator());
#if TIDE_DEVELOPMENT
        // A launch from our own login task is already proof it was enabled.
        // Do not synchronously activate the scheduler COM server at sign-in.
        bool loginLaunch=e.Args.Contains("--login");
        Toggle("登录时启动",()=>loginLaunch || Automatic(),SetStartup);
        loginLaunch=false;
#else
        Toggle("登录时启动",Automatic,SetStartup);
#endif
        menu.Items.Add(pause);
#if !TIDE_STORE
#if !TIDE_DEVELOPMENT
        Toggle("启动时检查更新",()=>prefs.CheckAtStartup,SetAutomaticCheck);
#endif
#endif
#if TIDE_STORE
        _=UpdateStoreStartup(null);
#endif
        menu.Items.Add("退出潮汐桌面并恢复任务栏",null,(_,_)=>Quit());
        tray=new Forms.NotifyIcon{Icon=icon,Text="潮汐桌面 · Tide Desktop",Visible=true};
        tray.MouseClick+=(_,a)=>{if(a.Button==Forms.MouseButtons.Left)ShowSettings();else if(a.Button==Forms.MouseButtons.Right)OpenMenu();};
        Command(".strip",OpenMenu);
        Command(".tray",()=>dock?.OpenTray());
        Command(".intro",ReplayEntrance);
        Command(".menu",ShowSettings);Command(".exit",Quit);Command(".pause",PauseDock);Command(".resume",StartDock);
        SystemEvents.DisplaySettingsChanged+=Display;
        timer.Tick+=(_,_)=>Report();timer.Start();
        island.Configure(prefs.IslandEnabled,prefs.AgentFeed,CanWelcome,prefs.DockEnabled);
        if(prefs.DockEnabled)StartDock(true);else Report();
        Log("started");
        LogStartup("host ready");
        StartUpdateCheck();
        if(e.Args.Contains("--settings"))ShowSettings();
        if(e.Args is ["--space-file",var pickup]&&Space.SpaceShell.Valid(pickup))Habitat.Quick([pickup]);
        else if(e.Args.Contains("--orbit"))OpenOrbit();
        else if(e.Args.Contains("--cards"))Habitat.RestoreCardsNow();
        else if(e.Args.Contains("--space"))OpenSpace();
        else if(File.Exists(Path.Combine(Home,"TideSpace","workspace.json")))Habitat.Restore();
        // TideWake owns the tunnel. A single login launch must not race a manual
        // connection, reopen a revoked device, or depend on the network being ready.
        _=System.Threading.Tasks.Task.Run(async ()=>{
            var home=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake");
            string Local(string name)=>System.IO.Path.Combine(home,name);
            var expected=Local(@"app\TideWake.exe");
            bool Running(){
                foreach(var p in System.Diagnostics.Process.GetProcessesByName("TideWake")){
                    using(p)try{
                        if(!p.HasExited&&string.Equals(p.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase))return true;
                    }catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}
                }
                return false;
            }
            foreach(int delay in new[]{0,2,6,15,30}){
                if(!System.IO.File.Exists(Local("restore.enabled"))||!System.IO.File.Exists(expected))return;
                if(delay>0)await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(delay));
                try{
                    if(!System.IO.File.Exists(Local("restore.enabled"))||Running())return;
                    await global::Tide.Desktop.LinkStarter.StartAsync(home,true);
                    await System.Threading.Tasks.Task.Delay(700);
                    if(Running())return;
                }catch(Exception e){System.Diagnostics.Trace.WriteLine(e.GetType().Name);}
            }
            Log("Link service unavailable at sign-in. Check Tide Link settings.");
        });
        int page=Array.IndexOf(PageArgs,e.Args.FirstOrDefault());
        if(page>=0)Present(page);
    }
    static readonly string[] PageArgs=["--files","--start","--notifications","--system"];
    // Keep --system for existing shortcuts. It has no custom window slot.
    readonly Panels.DesktopPanel?[] surfaces=new Panels.DesktopPanel?[3];
    readonly nint[] surfaceMonitors=new nint[3];
    internal static Panels.DesktopPanel? VisiblePanel(int index,Desk screen)=>
        Current is App a && (uint)index<a.surfaces.Length && a.surfaceMonitors[index]==screen.Monitor &&
        a.surfaces[index] is {IsVisible:true,IsDismissing:false} menu ? menu:null;
    internal static void DismissPanels(int except=-1){
        if(Current is not App a)return;
        for(int i=0;i<a.surfaces.Length;i++)if(i!=except)a.surfaces[i]?.Dismiss();
    }
    internal static bool PreferExplorer=>Current is App a && a.prefs.NativeExplorer;
    internal static void FlipExplorer(){
        if(Current is App a){a.prefs.NativeExplorer=!a.prefs.NativeExplorer;a.Save();}
    }
    static long lastSettingsRequest;
    internal static void SuperSearch(){
        if(Current is App a && Present(0))a.surfaces[0]?.OpenOmni();
    }
    static bool OpenSettingsUri(){
        try{
            var app=Current as App;
            var anchor=app?.dock?.SettingsAnchor();
            GlassMenu.Dismiss();
            DismissPanels();
            long now=Environment.TickCount64;
            if(lastSettingsRequest!=0 && now-lastSettingsRequest<350)return true;
            var origin=Win32.GetForegroundWindow();
            using var request=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:"){UseShellExecute=true});
            lastSettingsRequest=now;
            if(anchor is {} at)ShellAdapter.AnchorSettings(at.Screen,at.X,at.BarY,origin,app?.prefs.Motion==true);
            return true;
        }catch(Exception ex){Log("Windows settings: "+ex.GetType().Name);return false;}
    }
    internal static bool Present(int index,(Desk Screen,int X,int BarY)? anchor=null,Int32Rect? startButton=null,bool passive=false){
        if(passive && TideQuick.Showing)return true;
        TideQuick.Close();
        if(index==3)return OpenSettingsUri();
        if(Current is not App a || (a.dock==null && index!=2) || (uint)index>=a.surfaces.Length)return false;
        try{
            GlassMenu.Dismiss();
            Desk d;
            if(anchor.HasValue)d=anchor.Value.Screen;
            else{
                var pt=Forms.Cursor.Position;
                var list=Desk.List();
                d=list.FirstOrDefault(x=>pt.X>=x.X&&pt.X<x.Right&&pt.Y>=x.Top&&pt.Y<x.Bottom,list[0]);
            }
            var panel=a.surfaces[index];
            if(panel==null){
                panel=new Panels.DesktopPanel(index,()=>DockSystemZone.NativeNotification(),destination=>Present(destination)){LiquidGlass=a.prefs.LiquidGlass};
                if(index==0){
                    panel.FileDragChanged=active=>a.island?.Send(active?"files:drag":"files:end");
                    panel.ShowTideSpace=OpenSpace;
                    panel.CollectInSpace=paths=>{DismissPanels();a.Habitat.Quick(paths);};
                    panel.MediaSources=a.prefs.MediaSources??[];
                    panel.SourcesChanged=paths=>{a.prefs.MediaSources=paths;a.Save();};
                    panel.InboxSources=a.prefs.InboxSources??[];
                    panel.InboxChanged=paths=>{a.prefs.InboxSources=paths;a.Save();};
                    panel.ConfigureWorkspace(Home);
                }
                panel.Closed+=(_,_)=>{if(a.surfaces[index]==panel)a.surfaces[index]=null;};
                a.surfaces[index]=panel;
            }
            DismissPanels(index);
            if(index==2)panel.SetNotices(a.messages,a.ActOnNotice);
            a.surfaceMonitors[index]=d.Monitor;
            panel.MotionEnabled=a.prefs.Motion;
            panel.Present(d.X,d.Top,d.Width,d.Bottom-d.Top,d.Scale,anchor?.X,anchor?.BarY,startButton,passive);
            return true;
        }catch(Exception ex){Log("desktop panel "+ex);a.surfaces[index]?.Close();a.surfaces[index]=null;return false;}
    }
    string lastFrame="",notice="设置自动保存到本机";
    bool noticeError;
    int acknowledged;
    void Notice(string message,bool error=false){notice=message;noticeError=error;SyncPanel();}
    Task panelWrite=Task.CompletedTask;
    static async Task SendFrame(Task prior,System.Diagnostics.Process proc,string frame){
        try{await prior.ConfigureAwait(false);await proc.StandardInput.WriteLineAsync(frame).ConfigureAwait(false);}
        catch(Exception ex){Log("settings send "+ex.GetType().Name);}
    }
    void SyncPanel(bool activate=false,bool showUpdates=false,bool managePhone=false,bool showAccounts=false){
        if(panel is not {HasExited:false} proc)return;
        string frame=JsonSerializer.Serialize(new {
            showUpdates,managePhone,showAccounts,planStates=island?.Ready==true?island.PlanStates:"",update=UpdateFrame(),
            layoutStatus=dock?.Layouts.Status??"启用底部任务栏后可管理布局",layoutReady=dock?.Layouts.Ready==true,
            activate,notice,noticeError,acknowledged,islandReady=island?.Ready==true,islandState=island?.State,paused=dock==null,excluded=prefs.FrostExcluded??[],
            toastState=island?.ToastState??"",
            lyricState=island?.LyricState??"",
            monitors=dock?.Monitors??0,slots=dock?.Slots??0,groups=dock?.Groups??0,
            capsuleFont=prefs.CapsuleFont,zoom=prefs.ZoomPercent,delay=prefs.PreviewDelay,
            shell=ShellThemes.Current.Counts,blocked=ShellThemes.Current.Blocked,
            switches=switches.ToDictionary(x=>x.Key,x=>x.Value.Item.Checked)
        });
        if(frame==lastFrame&&!activate)return;
        lastFrame=frame;
        panelWrite=SendFrame(panelWrite,proc,frame);
    }
    void PanelCommand(string line){
        try{
            using var doc=JsonDocument.Parse(line);
            var m=doc.RootElement;
            acknowledged=m.GetProperty("id").GetInt32();
            switch(m.GetProperty("op").GetString()){
#if !TIDE_STORE
            case "releaseChannel":
                if(!checking && !installing && m.GetProperty("name").GetString() is string channel && channel is "auto" or "cn" or "github"){
                    prefs.ReleaseChannel=channel;Save();offer=null;island?.Send("release:");SyncPanel();_=CheckRelease(true);
                }
                break;
            case "checkRelease":_=CheckRelease(true);break;
            case "ignoreRelease":IgnoreRelease(m.GetProperty("name").GetString());break;
            case "installRelease":_=InstallRelease(m.GetProperty("name").GetString());break;
            case "cancelRelease":downloadCancel?.Cancel();break;
#endif
            case "set":
                string key=m.GetProperty("name").GetString()??"";
                if(ShellThemes.Bit(key)!=0){
                    RefreshThemes();
                    if((ShellThemes.Current.Blocked & ShellThemes.Bit(key))!=0 && m.GetProperty("value").GetBoolean()){
                        Notice("原主题仍在接管，已阻止重复叠加。",true);break;
                    }
                }
                if(switches.TryGetValue(key,out var sw)
                    && sw.Item.Checked!=m.GetProperty("value").GetBoolean())sw.Set(m.GetProperty("value").GetBoolean());
                break;
            case "capsuleFont":
                prefs.CapsuleFont=Math.Clamp(m.GetProperty("value").GetInt32(),0,4);
                if(island?.Ready==true)island.Send("font:"+prefs.CapsuleFont);
                Save();break;
            case "zoom":case "delay":case "reset":
                if(m.GetProperty("op").GetString()=="zoom")prefs.ZoomPercent=m.GetProperty("value").GetInt32();
                else if(m.GetProperty("op").GetString()=="delay")prefs.PreviewDelay=m.GetProperty("value").GetInt32();
                else {prefs.ZoomPercent=20;prefs.PreviewDelay=335;}
                prefs.Normalize();Apply();deferred.Stop();deferred.Start();
                break;
            case "saveLayout":dock?.Layouts.Command(false);break;
            case "restoreLayout":dock?.Layouts.Command(true);break;
            case "pause":if(dock==null)StartDock();else PauseDock();break;
            case "exclude":case "include":
                EditExclusion(m.GetProperty("name").GetString()??"",m.GetProperty("op").GetString()=="exclude");break;
            case "island":IslandCommand("popup");break;
            case "tideLink":IslandCommand("tideLink");break;
            case "previewBubble":IslandCommand("previewBubble");break;
            case "previewLyrics":IslandCommand("previewLyrics");break;
            case "chooseLyrics":IslandCommand("chooseLyrics");break;
            case "mediaBubble":IslandCommand("mediaBubble");break;
            case "toastAccess":IslandCommand("toastAccess");break;
            case "performance":IslandCommand("perf");break;
            case "usage":IslandCommand("usage");break;
            case "plans":IslandCommand("plans");break;
            case "planView":case "planCheck":case "accountSaved":
                var provider=m.GetProperty("name").GetString();
                if(island?.Ready==true && provider is {Length:>0 and <=24} && provider.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))
                    IslandCommand(m.GetProperty("op").GetString()+":"+provider);
                break;
            case "course":IslandCommand("course");break;
            case "files":Present(0);break;
            case "tideSpace":OpenSpace();break;
            case "start":Present(1);break;
            case "notifications":Present(2);break;
            case "system":Present(3);break;
            case "icons":TideDock.Native.ShellAdapter.ToggleIcons();break;
            case "strip":dock?.ShowStrip();break;
            case "quit":Quit();return;
            }
            SyncPanel();
        }catch(Exception ex){Log("settings command "+ex.GetType().Name);}
    }
    void ShowSettings()=>OpenSettingsPanel(false);
    void OpenSettingsPanel(bool showUpdates,bool managePhone=false,bool showAccounts=false){
        try{
            GlassMenu.Dismiss();
            RefreshThemes();
            switches["登录时启动"].Item.Checked=Automatic();
            if(panel is {HasExited:false}){SyncPanel(true,showUpdates,managePhone,showAccounts);return;}
            var dir=Path.Combine(AppContext.BaseDirectory,"Settings");
            var utf8=new System.Text.UTF8Encoding(false);
            var proc=new System.Diagnostics.Process{
                StartInfo=new System.Diagnostics.ProcessStartInfo(Path.Combine(dir,"TideDock.Settings.exe"),"--dock"){
                    WorkingDirectory=dir,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
                    StandardInputEncoding=utf8,StandardOutputEncoding=utf8,CreateNoWindow=true
                },EnableRaisingEvents=true
            };
            proc.OutputDataReceived+=(_,e)=>{
                if(e.Data is string line&&!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(()=>{if(panel==proc)PanelCommand(line);}));
            };
            proc.Exited+=(_,_)=>{
                if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{
                    if(panel==proc){
                        panel=null;
                        if(deferred.IsEnabled)Save();
                        if(proc.ExitCode!=0){Log("WinUI exited "+proc.ExitCode);OpenMenu();}
                    }
                    proc.Dispose();
                }));
            };
            proc.Start();panel=proc;acknowledged=0;panelWrite=Task.CompletedTask;
            proc.BeginOutputReadLine();
            SyncPanel(true,showUpdates,managePhone,showAccounts);
        }catch(Exception ex){Log("settings "+ex);OpenMenu();}
    }
    void OpenMenu(){
        try{prepareMenu?.Invoke();GlassMenu.Show(menu);}
        catch(Exception ex){GlassMenu.Dismiss();Log("menu fallback "+ex.Message);menu.Show(Forms.Cursor.Position);}
    }
    void Display(object? s,EventArgs e){if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{
        dock?.WindowFit.Changing();dock?.Layouts.DisplayChanging();dock?.Invalidate();
        habitat?.DisplayChanged();
    }));}
    void Report(){
        if((panel!=null || RequestedSurfaces!=0) && Environment.TickCount64>=nextBridge){
            nextBridge=Environment.TickCount64+3500;
            RefreshThemes();
        }
        SyncPanel();
        string value=dock==null?"paused":$"monitors={dock.Monitors} slots={dock.Slots} groups={dock.Groups} agents={dock.Working} globalFrost={prefs.GlobalFrost} frostMode={dock.Frost.Mode} motion={dock.MotionAttached} pop={WindowCue.Openings}/{WindowCue.Closings} panels=integrated preview={dock.PreviewOpen} gesture={dock.GestureActive} surfaces={dock.Surfaces} guarded={ShellThemes.Current.Blocked} {dock.Report}";
        value+=$" island={island?.State} sharedFeed={shared&&prefs.AgentFeed} glass={(prefs.LiquidGlass?"liquid":"classic")} backdrops={dock?.Frost.Count??0} classicAccent={dock?.Frost.ClassicCount??0}";
        if(prefs.IslandMedia && prefs.EdgeRecord)value+=" record="+(island?.RecordState??"off");
        if(prefs.IslandLyrics)value+=" lyrics="+(island?.LyricMode??"off");
        if(prefs.IslandEnabled)value+=" downloads="+(island?.ShelfState??"off");
        if(prefs.IslandNotifications)value+=" toasts="+(island?.ToastState??"");
        if(state!=value){
            state=value;
            try{
                Directory.CreateDirectory(Home);
                File.WriteAllText(Path.Combine(Home,"status.txt"),$"{DateTime.Now:s}  {value}");
            }catch{}
        }
        if(tray!=null)tray.Text=dock==null?"潮汐坞 · 已暂停":$"潮汐坞 · {dock.Monitors} 屏 / {dock.Groups} 组窗口";
    }
    void Changed(bool done=false){
        AgentSample[] rows=agy?[..others,new AgentSample("Antigravity","",default,-1)]:others;
        dock?.Activity(codex,done,rows);
    }
    bool CanWelcome=>DockArrival.Allowed(prefs.Motion,SystemParameters.ClientAreaAnimation,SystemParameters.HighContrast);
    void CueIsland(long stamp,bool startup){
        if(startup && stamp!=0)LogStartup("first frame");
        // The redirected input is available as soon as the child starts, even
        // when its WPF tree is still loading. The dock never waits for the island.
        if(prefs.IslandEnabled)island?.Send($"arrival:{(startup?"boot":"preview")}:{stamp}");
    }
    void ReplayEntrance(){
        if(!CanWelcome)return;
        if(dock!=null)dock.ReplayArrival();
        else if(island?.Ready==true)CueIsland(System.Diagnostics.Stopwatch.GetTimestamp(),false);
    }
    void StartDock()=>StartDock(false);
    void StartDock(bool startup){
        if(dock!=null)return;
        dock=new TideDesktop(OpenMenu,PauseDock,startup){ArrivalCue=CueIsland};
        if(habitat?.Model?.DoubleSpace==true)habitat.Gesture();
        dock.BubbleEvent=signal=>{if(island?.Ready==true)island.Send(signal);};
        Apply();
        PrimeAfterArrival(dock);
        StartFeeds();Report();
    }
    async void PrimeAfterArrival(TideDesktop owner){
        await Task.Delay(1650);
        if(dock!=owner || Dispatcher.HasShutdownStarted)return;
        _=Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,
            new Action(()=>{if(dock==owner)TideQuick.Prime();}));
    }
    void StopFeeds(){
        running?.Cancel();running=null;codex=agy=false;others=[];Changed();
    }
    void StartFeeds(){
        if(!prefs.AgentFeed)return;
        if(shared){Changed();return;}
        running=new();
        var token=running.Token;
        void OnUI(Action action){
            if(token.IsCancellationRequested || Dispatcher.HasShutdownStarted)return;
            Dispatcher.BeginInvoke(new Action(()=>{if(!token.IsCancellationRequested)action();}));
        }
        _=Task.Run(()=>new IslandTaskFeed().Watch(data=>OnUI(()=>{
            codex=data.Running.Length!=0;Changed(data.Finished.Length>0);
        }),token),token);
        _=Task.Run(()=>new AgentActivityFeed().Watch(data=>OnUI(()=>{others=data;Changed();}),token),token);
        // The existing Antigravity notification belongs to the island. Read its
        // published app tag only; do not claim its pipe or change global hooks.
        _=Task.Run(async ()=>{
            try{
                while(!token.IsCancellationRequested){
                    bool on=DockLayout.AntigravityTag();
                    OnUI(()=>{if(agy!=on){agy=on;Changed();}});
                    await Task.Delay(on?1150:2400,token);
                }
            }catch(OperationCanceledException){}
        },token);
        Report();
    }
    void Quit(){try{PauseDock();}finally{Shutdown();}}
    void PauseDock(){
        TideQuick.Release();
        GlassMenu.Dismiss();
        foreach(var window in surfaces)window?.Close();
        Array.Clear(surfaces);
        StopFeeds();
        dock?.Dispose();dock=null;codex=agy=false;others=[];Report();
    }
    protected override void OnExit(ExitEventArgs e){
        habitat?.Dispose();
        updateLifetime.Cancel();
        if(deferred.IsEnabled)Save();
        try{
            if(panel is {HasExited:false} settings){
                settings.StandardInput.Close();
                if(!settings.WaitForExit(4000))Log("settings exit pending");
            }
        }catch(Exception ex){Log("settings shutdown "+ex.GetType().Name);}
        island?.Dispose();
        timer.Stop();SystemEvents.DisplaySettingsChanged-=Display;
        foreach(var c in commands){c.Reg.Unregister(null);c.Signal.Dispose();}
        PauseDock();
        if(tray!=null){tray.Visible=false;tray.Dispose();}
        menu.Dispose();icon?.Dispose();
        Log("exited");base.OnExit(e);
    }
}
