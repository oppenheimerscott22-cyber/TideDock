using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AI_Island.Native;
using AI_Island.Services;
using AI_Island.Views;
using Microsoft.Win32;

namespace AI_Island;

public partial class IslandTheme : ResourceDictionary {
    public IslandTheme()=>InitializeComponent();
	private void PopupTipOpened(object sender, RoutedEventArgs args)
	{
		if (sender is not System.Windows.Controls.ToolTip tip ||
			tip.ReadLocalValue(System.Windows.Controls.Control.TemplateProperty) != DependencyProperty.UnsetValue) return;
		var target = tip.PlacementTarget ?? System.Windows.Input.Mouse.DirectlyOver as UIElement;
		if (target == null || Window.GetWindow(target) is not { } owner) return;
		tip.BorderBrush = IslandGlass.Rim;
		if (owner.Resources["TipMaterial"] is System.Windows.Media.Brush material)
		{
			tip.Background = material;
			tip.Foreground = owner.Foreground;
		}
	}


}
public partial class App : Application
{
	private Mutex? _singleInstance;

	public static Action<string>? LogSink;

	public static bool ShuttingDown;

	protected override void OnStartup(StartupEventArgs e)
	{
        if(e.Args.Length==1 && e.Args[0] is "--buddy-plan-cn" or "--buddy-plan-global"){
            Environment.Exit(BuddySettings.RunReader(e.Args[0]=="--buddy-plan-global"));
            return;
        }






		if (e.Args.Length >= 2 && e.Args[0] == "--import-timetable")
		{
			TimetableData timetableData = TimetableService.ReadFile(e.Args[1]);
			if (timetableData != null && timetableData.Courses.Count > 0)
			{
				TimetableService.Save(timetableData);
				Log($"timetable cli import ok: {timetableData.Courses.Count} courses");
			}
			else
			{
				Log("timetable cli import failed");
			}
			try
			{
				Shutdown();
			}
			catch
			{
			}
			Environment.Exit(0);
			return;
		}
		base.ShutdownMode = ShutdownMode.OnExplicitShutdown;
		base.SessionEnding += delegate
		{
			IslandWindow.AllowClose();
		};
		DispatcherUnhandledException+=(_,ev)=>Log("UI: "+ev.Exception.GetType().Name);
        AppDomain.CurrentDomain.UnhandledException+=(_,ev)=>Log("App: "+ev.ExceptionObject.GetType().Name);
		bool flag = Environment.GetCommandLineArgs().Contains("--open-course");
		bool openPerf = e.Args.Contains("--open-perf");
		bool createdNew = true;
		if (!flag)
		{
			_singleInstance = new Mutex(initiallyOwned: true, "AI-Island-SingleInstance", out createdNew);
		}
		if (!createdNew)
		{
			_singleInstance?.Dispose();
			_singleInstance = null;
			if(SuiteLink.Managed){Shutdown(17);return;}
            MainWindowDelegation.SignalExisting(openPerf,e.Args.Contains("--usage"));
			try
			{
				Shutdown();
			}
			catch
			{
			}
			Environment.Exit(0);
			return;
		}
		
		
		Launch(e.Args,openPerf);
    }

    static Mutex? embeddedMutex;
    // Same-process, demand-only projection. The card is captured on the UI thread,
    // so transport controls stay bound to what was rendered, not a later session.
    public static (string,string,string,string,bool,System.Windows.Media.ImageSource?,Func<int,Task<bool>>?) SpaceNow(){
        var track=Services.IslandMedia.LyricTrack;
        var sky=Services.WeatherService.Current;
        return (Services.WeatherService.Display,sky==null?"":sky.Details+"\n"+sky.Explanation,
            track?.Title??"",track?.Artist??"",track?.Playing==true,track?.Cover,
            track==null?null:step=>Services.IslandMedia.Control(track,step));
    }
    public static Action<long,string> ConnectNotices(Action<(long Id,string App,string Title,string Body,string Clock,bool Unread,bool Important,bool Masked)[]> publish,Action open,Func<string,bool> activate)=>
        Views.MsgPopupWindow.ConnectNotices(publish,open,activate);

    public static Action<string> Connect(Action<string> emit,bool agents,bool welcome,bool linked){
        var app=Application.Current;
        app.Dispatcher.VerifyAccess();
        var theme=new IslandTheme();
        embeddedMutex=new Mutex(true,"AI-Island-SingleInstance",out var created);
        if(!created){embeddedMutex.Dispose();embeddedMutex=null;throw new InvalidOperationException("Island already active");}
        try{
            app.Resources.MergedDictionaries.Add(theme);
            SuiteLink.Managed=true;
            SuiteLink.Agents=agents;
            SuiteLink.Local=emit;
            Launch(welcome?[linked?"--arrival-linked":"--arrival-solo"]:[],false);
            app.SessionEnding+=(_,_)=>IslandWindow.AllowClose();
            return command=>{
                if(command=="host:exit"){
                    SuiteLink.Local=null;
                    IslandWindow.AllowClose();
                    StopServices();
                    embeddedMutex?.Dispose();embeddedMutex=null;
                }else SuiteLink.Command(IslandWindow.Ensure(),command);
            };
        }catch{
            app.Resources.MergedDictionaries.Remove(theme);
            embeddedMutex.Dispose();embeddedMutex=null;
            throw;
        }
    }

    static void Launch(string[] args,bool openPerf){
        Log("wpf island started");
		IslandWindow island = IslandWindow.Ensure();
		MsgPopupWindow.Attach(island);
		bool linked=args.Contains("--arrival-linked");
		if(linked || args.Contains("--arrival-solo") || !SuiteLink.Managed)
			island.PrepareArrival(linked);
		if (openPerf) island.ShowActivated = false;
		island.Show();
		if (args.Contains("--usage")) island.Dispatcher.InvokeAsync(TokenWindow.Open, DispatcherPriority.Loaded);
		if (openPerf) island.Dispatcher.InvokeAsync(PerfPanelWindow.Open, DispatcherPriority.Loaded);
		ScheduleService.All();
		SuiteLink.Attach(island);
		SystemUiTracker.Start();
        // Keep public notices and previously tracked accounts current without
        // requiring a calendar click after each restart.
        island.Dispatcher.InvokeAsync(() => {
            if (ShuttingDown || !island.IsLoaded) return;
            ResetCalendarService.Start();
            AntigravityResetService.Start();
            AccountResetService.StartKnownAccounts();
            ResetWake.Start();
            ResetAlerts.Start();
        }, DispatcherPriority.ApplicationIdle);
		SystemUiTracker.FullscreenChanged += delegate(bool fs)
		{
			((DispatcherObject)island).Dispatcher.BeginInvoke((Delegate)(Action)delegate
			{
				if(fs!=SystemUiTracker.IsFullscreen)return;
				island.ApplyFullscreen(fs);
				NoticeRelay.Surface();
			}, Array.Empty<object>());
		};
		if (Environment.GetCommandLineArgs().Contains("--open-course"))
		{
			DispatcherTimer t = new DispatcherTimer
			{
				Interval = TimeSpan.FromSeconds(2L)
			};
			t.Tick += delegate
			{
				t.Stop();
				CourseWindow.Open();
			};
			t.Start();
		}
		UIBridge.ImAlert = delegate(string label, string text)
		{
			((DispatcherObject)island).Dispatcher.BeginInvoke(new Action(delegate
			{
				if(!SuiteLink.Messages)return;
				MsgPopupWindow.ShowQueued(label, text);
			}), DispatcherPriority.Normal);
		};
		UIBridge.BalanceChanged = delegate(double balance)
		{
			((DispatcherObject)island).Dispatcher.BeginInvoke((Delegate)(Action)delegate
			{
				island.SetBalance(balance);
			}, Array.Empty<object>());
		};
		UIBridge.QwenBalanceChanged = delegate(double balance)
		{
			((DispatcherObject)island).Dispatcher.BeginInvoke((Delegate)(Action)delegate
			{
				island.SetQwenBalance(balance);
			}, Array.Empty<object>());
		};
		UIBridge.BalanceNotice = delegate(double balance, bool isLow)		{
			MsgPopupWindow.Show("DeepSeek余额", isLow ? $"余额不足 ¥{balance:0.00},建议充值以继续使用" : $"当前余额 ¥{balance:0.00}", 15, isLow, delegate
			{
				try
				{
					Process.Start(new ProcessStartInfo("msedge.exe", "https://platform.deepseek.com/top_up")
					{
						UseShellExecute = false
					});
				}
				catch
				{
				}
			});
		};
	}

	public static void OpenEdge(string url)
	{
		try
		{
			string[] array = new string[2] { "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe", "C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe" };
			foreach (string text in array)
			{
				if (File.Exists(text))
				{
					Process.Start(new ProcessStartInfo(text, url)
					{
						UseShellExecute = false
					});
					return;
				}
			}
			Process.Start(new ProcessStartInfo(url)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			Log("open url failed: " + ex.Message);
		}
	}

	public static void Log(string msg)
	{
		LogSink?.Invoke(msg);
        if(!Environment.GetCommandLineArgs().Contains("--diagnostics"))return;
		try
		{
			string text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island");
			Directory.CreateDirectory(text);
			File.AppendAllText(Path.Combine(text, "debug.log"), DateTime.Now.ToString("HH:mm:ss.fff  ") + msg + Environment.NewLine);
		}
		catch
		{
		}
	}

	protected override void OnExit(ExitEventArgs e)
	{
		Log("app: exiting, code=" + e.ApplicationExitCode);
		StopServices();
        base.OnExit(e);
    }
    static void StopServices(){
        ShuttingDown = true;
		NoticeRelay.Shutdown();
		TideLyrics.LyricLease.Release();
		IslandMedia.Configure(false);
		WeatherService.Stop();
        ResetAlerts.Stop();
        ResetWake.Stop();
		ResetCalendarService.Stop();
		AntigravityResetService.Stop();
		AccountResetService.Stop();
	}

	
	}
