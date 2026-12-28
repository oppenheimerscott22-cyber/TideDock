using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class PerfPanelWindow : Window
{
	private static PerfPanelWindow? _instance;

	// 诊断:上一次渲染到界面的硬盘温度文本,变化时才打日志(避免每秒刷屏)
	private static string? _lastDiskLog;

	// 诊断:CPU 功耗"有值/无值"上次的显示状态(数值本身每秒都变,只记翻转)
	private static bool? _lastCpuPowerShown;

	private readonly DispatcherTimer _timer;
	private readonly PerfService _sampler = new();

	private readonly Size _normalSize;
	private bool _refreshing;
	private bool _closing;

	private bool _pressing;

	private int _taps;

	private DateTime _lastTap;

	private readonly List<double> _trendCpu;

	private readonly List<double> _trendGpu;

	private readonly List<double> _trendMem;

	public static PerfSnapshot LastSnapshot = new PerfSnapshot();
	internal static long LastSampleTick { get; private set; } = -10000;

	private DateTime _lastClick;

	private int _clickSeq;


























	private PerfPanelWindow()
	{
		//IL_007b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0080: Unknown result type (might be due to invalid IL or missing references)
		//IL_0093: Expected O, but got Unknown
		_trendCpu = new List<double>();
		_trendGpu = new List<double>();
		_trendMem = new List<double>();
		_lastClick = DateTime.MinValue;
		InitializeComponent();
		GlassDrag.Attach(this);
		_normalSize = new Size(Width, Height);
		AddHandler(Mouse.PreviewMouseDownEvent, (MouseButtonEventHandler)delegate(object s2, MouseButtonEventArgs e)
		{
			if (e.ChangedButton == MouseButton.Left)
			{
				DateTime now = DateTime.Now;
				if ((now - _lastClick).TotalMilliseconds < 450.0)
				{
					_clickSeq++;
				}
				else
				{
					_clickSeq = 1;
				}
				_lastClick = now;
				if (_clickSeq >= 3 || e.ClickCount >= 3)
				{
					_clickSeq = 0;
					Retract();
				}
			}
		}, handledEventsToo: true);
		_timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(2L)
		};
		Closed += delegate
		{
			_closing = true;
			_timer.Stop();
			_ = Task.Run(_sampler.Dispose);
			if (ReferenceEquals(_instance, this)) _instance = null;
		};
		_timer.Tick += async delegate
		{
			await Refresh();
		};
	}

	public static void Open()
	{
		if (_instance is { _closing: false } existing)
		{
			if (existing.WindowState == WindowState.Minimized)
				existing.WindowState = WindowState.Normal;
			if (!existing.IsVisible) existing.Show();
			existing.DockToPrimary();
			existing.Activate();
			return;
		}
		var panel = _instance = new PerfPanelWindow { Opacity = 0, ShowActivated = false };
		panel.Show();
		panel.DockToPrimary();
		panel._timer.Start();
		// 等 WPF 布局完成后在 UI 调度器里启动首次采样，异步返回也在 UI 线程更新控件。
		_ = panel.Dispatcher.InvokeAsync(panel.Refresh, DispatcherPriority.Loaded);

		// 只动画卡片，避免 Left 的 HoldEnd 长期占用窗口坐标，妨碍跨屏和拖动。
		var slide = new TranslateTransform();
		panel.Card.RenderTransform = slide;
		slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(52, 0, TimeSpan.FromMilliseconds(300))
		{
			EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
			FillBehavior = FillBehavior.Stop
		});
		panel.Opacity = 1;
		panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
		{
			FillBehavior = FillBehavior.Stop
		});
	}

	internal static void FollowPrimaryDisplay()
	{
		if (_instance is { _closing: false, IsVisible: true, WindowState: WindowState.Normal } panel)
			panel.DockToPrimary();
	}

	// work 与返回值均为物理像素；只有卡片尺寸、留白和偏移量来自 DIP。
	internal static Win32.RECT PanelBounds(Win32.RECT work, uint dpi, Size normal)
	{
		int Pixels(double dip) => (int)Math.Round(dip * dpi / 96.0);
		int w = Math.Max(1, work.Right - work.Left);
		int h = Math.Max(1, work.Bottom - work.Top);
		int pad = Math.Min(Pixels(12), (Math.Min(w, h) - 1) / 2);
		int width = Math.Min(Pixels(normal.Width), w - 2 * pad);
		int height = Math.Min(Pixels(normal.Height), h - 2 * pad);
		int right = work.Right - pad;
		int top = work.Top + Math.Max(pad, (h - height) / 2 - Pixels(20));
		return new Win32.RECT { Left = right - width, Top = top, Right = right, Bottom = top + height };
	}

	private void DockToPrimary()
	{
		nint hwnd = new WindowInteropHelper(this).Handle;
		if (hwnd == 0) return;
		var (work, dpi) = Win32.PrimaryWorkArea();
		if (work.Right <= work.Left || work.Bottom <= work.Top) return;
		var target = PanelBounds(work, dpi, _normalSize);
		int width = target.Right - target.Left, height = target.Bottom - target.Top;
		Width = width * 96.0 / dpi;
		Height = height * 96.0 / dpi;
		// 跨屏时第一次移动可能触发 WM_DPICHANGED，由 WPF 再改一次大小。
		// 在实际坐标上复核，必要时再定位一次。
		Win32.RECT r = default;
		for (int pass = 0; pass < 2; pass++)
		{
			if (!Win32.SetWindowPos(hwnd, 0, target.Left, target.Top, width, height,
				Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE)) break;
			if (Win32.GetWindowRect(hwnd, out r) && r.Equals(target))
			{
				App.Log($"perf-panel: positioned {r.Left},{r.Top}..{r.Right},{r.Bottom} work={work.Left},{work.Top}..{work.Right},{work.Bottom} dpi={dpi}");
				return;
			}
		}
		Left = target.Left * 96.0 / dpi;
		Top = target.Top * 96.0 / dpi;
		App.Log($"perf-panel: position fallback rect={r.Left},{r.Top}..{r.Right},{r.Bottom} dpi={dpi}");
	}

	private async Task Refresh()
	{
		if (_closing || _refreshing || !IsVisible || WindowState == WindowState.Minimized) return;
		_refreshing = true;
		try
		{
			// 显示器断开时即使错过显示变更通知，也能在下一次采样时找回整窗。
			nint hwnd = new WindowInteropHelper(this).Handle;
			if (IsVisible && WindowState == WindowState.Normal && hwnd != 0 &&
				Win32.GetWindowRect(hwnd, out var r) &&
				Win32.MonitorFromPoint(new Win32.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 }, 0) == 0)
				DockToPrimary();
			var snap = await Task.Run(_sampler.Snapshot);
			if (_closing || !IsVisible || WindowState == WindowState.Minimized) return;
			LastSnapshot = snap;
			LastSampleTick = Environment.TickCount64;
			TxtCpu.Text = (snap.CpuPct.HasValue ? $"{snap.CpuPct:0.#}%" : "—");
			TxtCpuFreq.Text = (snap.CpuFreqGhz.HasValue ? $"{snap.CpuFreqGhz:0.00} GHz" : "频率 —");
			TxtGpu.Text = (snap.GpuPct.HasValue ? $"{snap.GpuPct:0.#}%" : "—");
			TxtGpu.ToolTip = TxtGpuMem.ToolTip = snap.GpuName;
			TxtGpuMem.Text = (snap.GpuMemTotalGb.HasValue ? $"{(snap.GpuMemUsedGb.HasValue ? snap.GpuMemUsedGb.Value.ToString("0.0") : "?")}/{snap.GpuMemTotalGb.Value:0.0} GB" : (snap.GpuMemUsedGb.HasValue ? $"{snap.GpuMemUsedGb.Value:0.0} GB" : "显存 —"));
			SetText(TxtMem, snap.MemPct.HasValue ? $"{snap.MemPct:0.#}% · {snap.MemUsedGb:0.0}/{snap.MemTotalGb:0.0} GB" : "内存 —");
			SetText(TxtVram, snap.GpuMemPct.HasValue ? $"显存 {snap.GpuMemPct:0.#}% · {((snap.GpuMemUsedGb.HasValue && snap.GpuMemTotalGb.HasValue) ? $"{snap.GpuMemUsedGb.Value:0.#}/{snap.GpuMemTotalGb.Value:0.#} GB" : "")}" : (snap.GpuMemUsedGb.HasValue ? $"显存 {snap.GpuMemUsedGb.Value:0.#} GB" : "显存 —"));
			if (snap.SharedGpuMemory) TxtVram.Text = TxtVram.Text.Replace("显存", "共享显存");
			TxtVram.ToolTip = snap.GpuName;
			SetBar(MemBar, snap.MemPct, 70, 90);
			SetBar(VramBar, snap.GpuMemPct, 70, 90);
			SetText(TxtGpuTemp, snap.GpuTemp.HasValue ? $"GPU 温度 {snap.GpuTemp:0}°C" : "GPU 温度 —");
			SetText(TxtCpuTemp, snap.CpuTemp.HasValue ? $"CPU 热区 {snap.CpuTemp:0}°C" :
				snap.SystemZoneTemp.HasValue ? $"系统热区 {snap.SystemZoneTemp:0}°C" : "温度 —");
			SetText(TxtGpuPower, snap.GpuPower.HasValue ? $"GPU 功耗 {snap.GpuPower:0} W" :
				snap.GpuPowerPercent.HasValue ? $"GPU 相对功耗 {snap.GpuPowerPercent:0.#}%" : "GPU 功耗 —");
			SetText(TxtCpuPower, snap.CpuPower.HasValue ? $"CPU 功耗 {snap.CpuPower:0} W" : "CPU 功耗 —");
			TxtCpuPower.ToolTip = "Windows Energy Meter · CPU 封装功耗";
			TxtGpuTemp.Visibility = snap.GpuTemp.HasValue ? Visibility.Visible : Visibility.Collapsed;
			TxtCpuTemp.Visibility = (snap.CpuTemp ?? snap.SystemZoneTemp).HasValue ? Visibility.Visible : Visibility.Collapsed;
			TxtGpuPower.Visibility = (snap.GpuPower ?? snap.GpuPowerPercent).HasValue ? Visibility.Visible : Visibility.Collapsed;
			TxtCpuPower.Visibility = snap.CpuPower.HasValue ? Visibility.Visible : Visibility.Collapsed;
			TxtBat.Visibility = snap.BatteryPct.HasValue ? Visibility.Visible : Visibility.Collapsed;
			TxtSmart.Visibility = snap.SmartLifePct.HasValue ? Visibility.Visible : Visibility.Collapsed;
			TxtDiskTemp.Visibility = snap.SmartDisks.Any(d => d.tempC.HasValue) ? Visibility.Visible : Visibility.Collapsed;
			DiskPanel.ToolTip = snap.SmartStatus;
			SetText(TxtNet, snap.NetDownKbs.HasValue ? $"网速 ↓{snap.NetDownKbs:0} ↑{snap.NetUpKbs:0} KB/s" : "网速 —");
			SetText(TxtBat, snap.BatteryPct.HasValue ? $"电池 {((snap.BatteryOnAc == true) ? "\ud83d\udd0c" : "\ud83d\udd0b")}{snap.BatteryPct:0}%" : ((snap.BatteryOnAc == true) ? "电池 充电中" : "电池 —"));
			int disksWithLife = snap.SmartDisks.Count(d => d.lifePct.HasValue);
			SetText(TxtSmart, snap.SmartLifePct.HasValue
				? ((disksWithLife > 1) ? $"硬盘寿命 {snap.SmartLifePct:0}%(最差/{disksWithLife}块)" : $"硬盘寿命 {snap.SmartLifePct:0}%")
				: "硬盘寿命 —");
			TxtSmart.ToolTip = snap.SmartStatus;
			// 硬盘温度监测：多块盘时取最高的那块，并按温度着色（凉绿 / 温橙 / 热红）
			double? diskMaxTemp = MaxDiskTemp(snap);
			int disksWithTemperature = snap.SmartDisks.Count(d => d.tempC.HasValue);
			if (diskMaxTemp.HasValue)
			{
				SetText(TxtDiskTemp, (disksWithTemperature > 1)
					? $"硬盘温度 {diskMaxTemp.Value:0}°C（{disksWithTemperature}块中最高）"
					: $"硬盘温度 {diskMaxTemp.Value:0}°C");
				TxtDiskTemp.ToolTip = snap.SmartStatus;
				TxtDiskTemp.Foreground = TempBrush(diskMaxTemp.Value);
			}
			else
			{
				SetText(TxtDiskTemp, "硬盘温度 —");
				TxtDiskTemp.ToolTip = snap.SmartStatus;
				TxtDiskTemp.Foreground = Res(InkTheme.KeyDim, Color.FromRgb(44, 44, 46));
			}
			// 诊断:把实际渲染出来的硬盘温度文本写进日志,便于核对界面显示
			string diskLine = TxtDiskTemp.Text;
			if (diskLine != _lastDiskLog)
			{
				_lastDiskLog = diskLine;
				List<string> perDisk = new List<string>();
				foreach ((string label, double? lifePct, double? tempC, int? pohH) d in snap.SmartDisks)
				{
					perDisk.Add(d.label + "=" + (d.lifePct.HasValue ? d.lifePct.Value.ToString("0") + "%" : "寿命未知") + "/" + (d.tempC.HasValue ? d.tempC.Value.ToString("0") + "°C" : "无温度"));
				}
				AI_Island.App.Log($"perf-panel: {diskLine} | 逐盘 {string.Join("|", perDisk)}");
			}
			// 诊断:CPU 功耗在面板上的显示由"无值/有值"翻转时记一次,便于核对是否真的接通
			bool cpuPowerShown = snap.CpuPower.HasValue;
			if (_lastCpuPowerShown != cpuPowerShown)
			{
				_lastCpuPowerShown = cpuPowerShown;
				AI_Island.App.Log($"perf-panel: {TxtCpuPower.Text}");
			}
			RenderDisks(snap);
			RenderSmartDisks(snap);
			RenderTopApps(snap);
			PushTrend(snap.CpuPct ?? (-1.0), snap.GpuPct ?? (-1.0), snap.MemPct ?? (-1.0));
			List<string> alerts = CheckAlerts(snap);
			TxtAlert.Text = string.Join(" · ", alerts);
		}
		catch (Exception ex)
		{
			App.Log($"perf-panel: refresh failed ({ex.GetType().Name})");
			TxtAlert.Text = "数据刷新失败，正在重试";
		}
		finally
		{
			_refreshing = false;
		}
		TxtRefresh.Text = DateTime.Now.ToString("HH:mm:ss");
	}

	private void SetText(TextBlock t, string s)
	{
		if (t != null)
		{
			t.Text = s;
		}
	}

	private void SetBar(ProgressBar bar, double? v, int warn, int danger)
	{
		if (!v.HasValue)
		{
			bar.Value = 0.0;
			return;
		}
		bar.Value = Math.Max(0.0, Math.Min(100.0, v.Value));
		string value = ((v.Value >= (double)danger) ? "#FF6B6B" : ((v.Value >= (double)warn) ? "#FFB84D" : "#2FD06F"));
		bar.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
	}

	private void RenderDisks(PerfSnapshot snap)
	{
		DiskPanel.Children.Clear();
		foreach (var disk in snap.Disks)
		{
			string item = disk.disk;
			double item2 = disk.usedPct;
			double item3 = disk.freeTextGb;
			Grid grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(34.0)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(74.0)
			});
			TextBlock element = new TextBlock
			{
				Text = item,
				FontSize = 10.5,
				Foreground = Res(InkTheme.KeyText, Color.FromRgb(29, 29, 31))
			};
			ProgressBar element2 = new ProgressBar
			{
				Height = 5.0,
				Minimum = 0.0,
				Maximum = 100.0,
				Value = item2,
				Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString((item2 >= 90.0) ? "#FF6B6B" : ((item2 >= 75.0) ? "#FFB84D" : "#2FD06F"))),
				Background = InkTheme.Res(this, "PaneFill", Colors.Transparent)
			};
			TextBlock element3 = new TextBlock
			{
				Text = $"{item2:0}% · 剩 {item3:0}G",
				FontSize = 9.5,
				Foreground = Res(InkTheme.KeyFaint, Color.FromRgb(110, 110, 115)),
				HorizontalAlignment = HorizontalAlignment.Right
			};
			grid.Children.Add(element);
			grid.Children.Add(element2);
			grid.Children.Add(element3);
			Grid.SetColumn(element2, 1);
			Grid.SetColumn(element3, 2);
			DiskPanel.Children.Add(grid);
		}
		if (snap.Disks.Count == 0)
		{
			DiskPanel.Children.Add(new TextBlock
			{
				Text = "磁盘 —",
				FontSize = 10.5,
				Foreground = Res(InkTheme.KeyText, Color.FromRgb(29, 29, 31))
			});
		}
	}

	private void RenderSmartDisks(PerfSnapshot snap)
	{
		SmartDiskPanel.Children.Clear();
		if (snap.SmartDisks.Count == 0)
		{
			return;
		}
		SmartDiskPanel.Children.Add(new TextBlock
		{
			Text = "各盘寿命 / 温度(SMART)",
			FontSize = 10.0,
			Foreground = Res(InkTheme.KeyFaint, Color.FromRgb(110, 110, 115))
		});
		foreach (var d in snap.SmartDisks)
		{
			string label = d.label;
			double? life = d.lifePct;
			double? temp = d.tempC;
			int? poh = d.pohH;
			Grid grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			// 温度单独一列，才能按冷热着色（同一段文本里混色得拆 Run，不划算）
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(52.0)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(62.0)
			});
			TextBlock element = new TextBlock
			{
				Text = label,
				FontSize = 10.0,
				Foreground = Res(InkTheme.KeyText, Color.FromRgb(29, 29, 31)),
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			TextBlock tempTb = new TextBlock
			{
				Text = (temp.HasValue ? $"{temp.Value:0}°C" : "—"),
				FontSize = 10.0,
				Foreground = (temp.HasValue
					? TempBrush(temp.Value)
					: Res(InkTheme.KeyFaint, Color.FromRgb(110, 110, 115))),
				HorizontalAlignment = HorizontalAlignment.Right,
				Margin = new Thickness(6.0, 0.0, 6.0, 0.0),
				ToolTip = (temp.HasValue ? $"硬盘温度 {temp.Value:0}°C" : "该盘未报告温度")
			};
			TextBlock element2 = new TextBlock
			{
				Text = (life.HasValue ? $"{life.Value:0}%" : "寿命 —") + (poh.HasValue ? $" · {poh}h" : ""),
				FontSize = 10.0,
				Foreground = life.HasValue
					? Res(life.Value < 20 ? "InkWarn" : life.Value < 50 ? "DataOrange" : "InkPositive", Colors.Gray)
					: Res(InkTheme.KeyFaint, Color.FromRgb(110, 110, 115)),
				HorizontalAlignment = HorizontalAlignment.Right
			};
			grid.Children.Add(element);
			grid.Children.Add(tempTb);
			grid.Children.Add(element2);
			Grid.SetColumn(tempTb, 1);
			Grid.SetColumn(element2, 2);
			SmartDiskPanel.Children.Add(grid);
		}
	}

	private void RenderTopApps(PerfSnapshot snap)
	{
		TopAppsPanel.Children.Clear();
		if (snap.TopApps.Count == 0)
		{
			return;
		}
		TopAppsPanel.Children.Add(new TextBlock
		{
			Text = "占用最高的进程",
			FontSize = 10.0,
			Foreground = Res(InkTheme.KeyFaint, Color.FromRgb(110, 110, 115))
		});
		foreach (var topApp in snap.TopApps)
		{
			string item = topApp.name;
			double item2 = topApp.pct;
			Grid grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(46.0)
			});
			TextBlock element = new TextBlock
			{
				Text = item,
				FontSize = 10.0,
				Foreground = Res(InkTheme.KeyText, Color.FromRgb(29, 29, 31)),
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			TextBlock element2 = new TextBlock
			{
				Text = $"{(int)item2}%",
				FontSize = 10.0,
				Foreground = Res(InkTheme.KeyFaint, Color.FromRgb(110, 110, 115)),
				HorizontalAlignment = HorizontalAlignment.Right
			};
			grid.Children.Add(element);
			grid.Children.Add(element2);
			Grid.SetColumn(element2, 1);
			TopAppsPanel.Children.Add(grid);
		}
	}

	private List<string> CheckAlerts(PerfSnapshot snap)
	{
		List<string> list = new List<string>();
		if (snap.CpuPct.HasValue && snap.CpuPct.Value >= 90.0)
		{
			list.Add($"CPU {snap.CpuPct.Value:0.#}%");
		}
		if (snap.MemPct.HasValue && snap.MemPct.Value >= 90.0)
		{
			list.Add($"内存 {snap.MemPct.Value:0.#}%");
		}
		if (snap.GpuPct.HasValue && snap.GpuPct.Value >= 95.0)
		{
			list.Add($"GPU {snap.GpuPct.Value:0.#}%");
		}
		if (snap.GpuTemp.HasValue && snap.GpuTemp.Value >= 85.0)
		{
			list.Add($"GPU温度 {snap.GpuTemp.Value:0}°C");
		}
		// 硬盘超温告警（60°C 起）
		double? diskTemp = MaxDiskTemp(snap);
		if (diskTemp.HasValue && diskTemp.Value >= 60.0)
		{
			list.Add($"硬盘温度 {diskTemp.Value:0}°C");
		}
		foreach (var (value, num, value2) in snap.Disks)
		{
			if (num >= 92.0)
			{
				list.Add($"{value}盘 剩余{value2:0}G");
			}
		}
		return list;
	}

	/// <summary>取当前窗口算好的反色文字刷；取不到就退回给定色（DynamicResource 的窗口级资源由 InkTheme 写入）。</summary>
	private SolidColorBrush Res(string key, Color fallback)
	{
		return InkTheme.Res(this, key, fallback);
	}

	/// <summary>所有物理盘里最高的温度（没有一块报温度就返回 null）。</summary>
	private static double? MaxDiskTemp(PerfSnapshot snap)
	{
		double? max = null;
		foreach (var d in snap.SmartDisks)
		{
			if (d.tempC.HasValue && (!max.HasValue || d.tempC.Value > max.Value))
			{
				max = d.tempC.Value;
			}
		}
		return max;
	}

	/// <summary>硬盘温度配色：凉(&lt;45℃)绿 / 温(&lt;60℃)橙 / 热(≥60℃)红。</summary>
	private SolidColorBrush TempBrush(double temperature) =>
		Res(temperature < 45 ? "InkPositive" : temperature < 60 ? "DataOrange" : "InkWarn", Colors.Gray);

	private void Drag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		try
		{
			nint handle = new WindowInteropHelper(this).Handle;
			if (handle != 0)
			{
				Win32.ReleaseCapture();
				Win32.SendMessageW(handle, 161u, 2, 0);
			}
		}
		catch
		{
		}
	}

	private void Drag_MouseMove(object sender, MouseEventArgs e)
	{
	}

	private void Drag_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		_pressing = false;
	}

	private void Wnd_MouseMove(object sender, MouseEventArgs e)
	{
	}

	private void Wnd_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		if (e.ClickCount >= 3)
		{
			Retract();
		}
	}

	private void Wnd_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		if (e.ClickCount >= 3)
		{
			Retract();
		}
	}

	private void PushTrend(double cpu, double gpu, double mem)
	{
		_trendCpu.Add(cpu);
		_trendGpu.Add(gpu);
		_trendMem.Add(mem);
		if (_trendCpu.Count > 30)
		{
			_trendCpu.RemoveAt(0);
		}
		if (_trendGpu.Count > 30)
		{
			_trendGpu.RemoveAt(0);
		}
		if (_trendMem.Count > 30)
		{
			_trendMem.RemoveAt(0);
		}
		DrawTrend(TrendCpu, _trendCpu);
		DrawTrend(TrendGpu, _trendGpu);
		DrawTrend(TrendMem, _trendMem);
	}

	private void DrawTrend(Polyline line, List<double> data)
	{
		//IL_00a2: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			line.Points.Clear();
			int count = data.Count;
			if (count >= 2)
			{
				double num = Math.Max(40.0, TrendHost.ActualWidth);
				double num2 = Math.Max(40.0, TrendHost.ActualHeight);
				for (int i = 0; i < count; i++)
				{
					double num3 = Math.Max(0.0, Math.Min(100.0, data[i]));
					line.Points.Add(new System.Windows.Point((double)i * num / (double)(count - 1), num2 - num3 / 100.0 * num2));
				}
			}
		}
		catch
		{
		}
	}

	private void Retract()
	{
		//IL_00c1: Unknown result type (might be due to invalid IL or missing references)
		if (!_closing)
		{
			_closing = true;
			_timer.Stop();
			DoubleAnimation doubleAnimation = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(180L));
			doubleAnimation.Completed += delegate
			{
				Close();
			};
			DoubleAnimation animation = new DoubleAnimation(1.0, 0.94, TimeSpan.FromMilliseconds(180L));
			Card.RenderTransform = new ScaleTransform(1.0, 1.0);
			Card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
			BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		}
	}

	
	}
