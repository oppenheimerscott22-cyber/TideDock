using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TideDock.Services;
using TideDock.Views;
using Forms=System.Windows.Forms;
using Gdi=System.Drawing;

namespace TideDock;

internal sealed class App : Application {
    const string Single=@"Local\TideDock.2026";
    const string StartupKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static readonly string Home=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","data"));
    static readonly string Config=Path.Combine(Home,"settings.json");
    sealed class Settings {
        public bool Focus {get;set;}=true;
        public bool Lens {get;set;}=true;
        public bool Windows {get;set;}=true;
        public bool Links {get;set;}=true;
        public bool Adaptive {get;set;}=true;
        public bool FileRepair {get;set;}=true;
        public bool TrayMaterial {get;set;}=true;
    }
    Settings prefs=new();
    Forms.NotifyIcon? tray;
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
        if(!first || cmd is "--quit" or "--pause" or "--resume" or "--tray"){
            if(EventWaitHandle.TryOpenExisting(Single+(cmd switch{"--quit"=>".exit","--pause"=>".pause","--resume"=>".resume","--tray"=>".tray","--strip"=>".strip",_=>".menu"}),out var ev)){
                using(ev)ev.Set();
            }
            return;
        }
        try{new App{ShutdownMode=ShutdownMode.OnExplicitShutdown}.Run();}
        catch(Exception e){Log("startup "+e.GetType().Name);}
        finally{singleton.ReleaseMutex();}
    }
    [DllImport("user32.dll")]static extern bool DestroyIcon(nint h);
    static Gdi.Icon Logo(){
        using var b=new Gdi.Bitmap(40,40);
        using(var g=Gdi.Graphics.FromImage(b)){
            g.SmoothingMode=Gdi.Drawing2D.SmoothingMode.AntiAlias;
            using var baseFill=new Gdi.SolidBrush(Gdi.Color.FromArgb(242,27,38,53));
            g.FillEllipse(baseFill,1,1,38,38);
            using var p=new Gdi.Pen(Gdi.Color.FromArgb(134,232,246),4){StartCap=Gdi.Drawing2D.LineCap.Round,EndCap=Gdi.Drawing2D.LineCap.Round};
            g.DrawBezier(p,7,22,13,5,24,34,33,15);
            g.FillEllipse(Gdi.Brushes.White,16,25,7,7);
        }
        nint handle=b.GetHicon();
        try{using var native=Gdi.Icon.FromHandle(handle);return (Gdi.Icon)native.Clone();}
        finally{DestroyIcon(handle);}
    }
    void Command(string suffix,Action callback){
        var sync=new EventWaitHandle(false,EventResetMode.AutoReset,Single+suffix);
        var reg=ThreadPool.RegisterWaitForSingleObject(sync,(_,_)=>{if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(callback);},null,-1,false);
        commands.Add((sync,reg));
    }
    void Save(){
        try{Directory.CreateDirectory(Home);File.WriteAllText(Config,JsonSerializer.Serialize(prefs,new JsonSerializerOptions{WriteIndented=true}));}
        catch(Exception e){Log("save "+e.GetType().Name);}
    }
    void Apply(){
        if(dock==null)return;
        dock.Focus=prefs.Focus;dock.Previews=prefs.Windows;dock.Links=prefs.Links;
        dock.Lens=prefs.Lens;dock.Adaptive=prefs.Adaptive;
        dock.FileRepair=prefs.FileRepair;
        TrayGlass.Enabled=prefs.TrayMaterial;
        if(!prefs.TrayMaterial)TrayGlass.Close();
        dock.Invalidate();
    }
    void Toggle(string caption,Func<bool> get,Action<bool> set){
        var item=new Forms.ToolStripMenuItem(caption){Checked=get(),Tag=true};
        item.Click+=(_,_)=>{
            try{set(!get());item.Checked=get();Save();Apply();}
            catch(Exception ex){Log("toggle "+ex.GetType().Name);}
        };
        menu.Items.Add(item);
    }
    static bool Automatic(){
        using var k=Registry.CurrentUser.OpenSubKey(StartupKey);
        return k?.GetValue("TideDock") is string s && s.Contains(Environment.ProcessPath!,StringComparison.OrdinalIgnoreCase);
    }
    static void SetStartup(bool opt){
        using var k=Registry.CurrentUser.CreateSubKey(StartupKey);
        if(opt)k.SetValue("TideDock","\""+Environment.ProcessPath+"\"");
        else if(Automatic())k.DeleteValue("TideDock",false);
    }
    protected override void OnStartup(StartupEventArgs e){
        base.OnStartup(e);
        try{if(File.Exists(Config))prefs=JsonSerializer.Deserialize<Settings>(File.ReadAllText(Config))??new();}catch(JsonException){Log("using default settings");}
        icon=Logo();
        menu.ShowImageMargin=false;menu.ShowCheckMargin=true;
        var info=new Forms.ToolStripMenuItem("潮汐坞  ·  正在识别屏幕"){Enabled=false};
        var pause=new Forms.ToolStripMenuItem("暂停动效");
        pause.Click+=(_,_)=>{if(dock==null)StartDock();else PauseDock();};
        prepareMenu=()=>{
            info.Text=dock==null?"潮汐坞  ·  已暂停":$"潮汐坞  ·  {dock.Monitors} 屏  /  {dock.Groups} 组窗口";
            pause.Text=dock==null?"恢复运行":"暂停全部";
        };
        menu.Items.Add(info);menu.Items.Add(new Forms.ToolStripSeparator());
        Toggle("液态焦点",()=>prefs.Focus,v=>prefs.Focus=v);
        Toggle("独立图标放大",()=>prefs.Lens,v=>prefs.Lens=v);
        Toggle("窗口星群",()=>prefs.Windows,v=>prefs.Windows=v);
        Toggle("应用状态联动",()=>prefs.Links,v=>prefs.Links=v);
        Toggle("副屏自适应",()=>prefs.Adaptive,v=>prefs.Adaptive=v);
        Toggle("托盘玻璃",()=>prefs.TrayMaterial,v=>prefs.TrayMaterial=v);
        Toggle("文件窗口对比度修复",()=>prefs.FileRepair,v=>prefs.FileRepair=v);
        menu.Items.Add("切换到 Windows 任务栏 8 秒",null,(_,_)=>dock?.ShowStrip());
        menu.Items.Add(new Forms.ToolStripSeparator());
        Toggle("登录时启动",Automatic,SetStartup);menu.Items.Add(pause);
        menu.Items.Add("退出并恢复 Windows 任务栏",null,(_,_)=>Quit());
        tray=new Forms.NotifyIcon{Icon=icon,Text="潮汐坞 · TideDock",Visible=true};
        tray.MouseClick+=(_,a)=>{if(a.Button is Forms.MouseButtons.Left or Forms.MouseButtons.Right)OpenMenu();};
        Command(".strip",OpenMenu);
        Command(".tray",()=>dock?.OpenTray());
        Command(".menu",OpenMenu);Command(".exit",Quit);Command(".pause",PauseDock);Command(".resume",StartDock);
        SystemEvents.DisplaySettingsChanged+=Display;
        timer.Tick+=(_,_)=>Report();timer.Start();
        StartDock();
        Log("started");
    }
    void OpenMenu(){
        try{prepareMenu?.Invoke();GlassMenu.Show(menu);}
        catch(Exception ex){GlassMenu.Dismiss();Log("menu fallback "+ex.Message);menu.Show(Forms.Cursor.Position);}
    }
    void Display(object? s,EventArgs e){if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>dock?.Invalidate()));}
    void Report(){
        string value=dock==null?"paused":$"monitors={dock.Monitors} slots={dock.Slots} groups={dock.Groups} agents={dock.Working} preview={dock.PreviewOpen} {dock.Report}";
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
    void StartDock(){
        if(dock!=null)return;
        running=new();
        var token=running.Token;
        dock=new TideDesktop(OpenMenu,PauseDock);Apply();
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
        GlassMenu.Dismiss();
        running?.Cancel();running=null;
        dock?.Dispose();dock=null;codex=agy=false;others=[];Report();
    }
    protected override void OnExit(ExitEventArgs e){
        timer.Stop();SystemEvents.DisplaySettingsChanged-=Display;
        foreach(var c in commands){c.Reg.Unregister(null);c.Signal.Dispose();}
        PauseDock();
        if(tray!=null){tray.Visible=false;tray.Dispose();}
        menu.Dispose();icon?.Dispose();
        Log("exited");base.OnExit(e);
    }
}
