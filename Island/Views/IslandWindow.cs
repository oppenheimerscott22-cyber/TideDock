using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class IslandWindow : Window
{
	private static IslandWindow? _instance;

	private bool _visible;

	private bool _allowClose;

	private bool _fsHidden;

	private bool _lowRefresh;

	private bool _guardStarted;

	private bool _displaySettingsHooked;

	private HwndSource? _hwndSource;

	private int _displayChangeVersion;

	private int _visibilityVersion;

	private DispatcherTimer? _perfTimer;

	private DispatcherTimer? _blurTimer;

	private Bitmap? _bg;

	private DispatcherTimer? _centerTimer;

	private string _centerFrozen;

	private string _balanceTxt;

	private string _qwenTxt;

	private string _weatherTxt;

	private string _msgTxt;

	private int _centerPhase;

	private volatile bool _blurBusy;

	// ★ 岛文字自动反色：_pendingBg 是后台线程刚抓到的底色(RGB)，_inkArgb 是当前已经刷上去的字色
	private int _pendingBg = -1;

	private int _inkArgb;














	public static void AllowClose()
	{
		if (_instance != null)
		{
			_instance._allowClose = true;
		}
	}

	public void SetBalance(double balance)
	{
		_balanceTxt = $"¥{balance:0.00}";
		_centerFrozen = "";
		SetCenterText();
	}

	public void SetQwenBalance(double balance)
	{
		_qwenTxt = $"¥{balance:0.00}";
		_centerFrozen = "";
		SetCenterText();
	}

	public void SetInfo(string text)
	{
		//IL_001d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0022: Unknown result type (might be due to invalid IL or missing references)
		//IL_0035: Expected O, but got Unknown
		_centerFrozen = text;
		NotifyFlow();
		SetCenterText();
		DispatcherTimer t = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(6L)
		};
		t.Tick += delegate
		{
			t.Stop();
			_centerFrozen = "";
			UpdateCenter();
		};
		t.Start();
	}

	private void WeatherChanged()
	{
		_weatherTxt = WeatherService.Display;
		SetCenterText();
	}

	private void UpdateCenter(bool anim = false)
	{
		if (anim && TxtCenter != null)
		{
			DoubleAnimation doubleAnimation = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(120L));
			doubleAnimation.Completed += delegate
			{
				SetCenterText();
				DoubleAnimation animation = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(220L));
				TxtCenter.BeginAnimation(UIElement.OpacityProperty, animation);
			};
			TxtCenter.BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		}
		else
		{
			SetCenterText();
		}
	}

	private void SetCenterText()
	{
		try
		{
			if (!string.IsNullOrEmpty(_centerFrozen))
			{
				TxtCenter.Text = _centerFrozen;
				return;
			}
			List<string> list = new List<string>();
			if (_balanceTxt != "")
			{
				list.Add("余额 " + _balanceTxt);
			}
			if (_qwenTxt != "")
			{
				list.Add("千问 " + _qwenTxt);
			}
			if (_weatherTxt != "")
			{
				list.Add(_weatherTxt);
			}
			if (_msgTxt != "")
			{
				list.Add(_msgTxt);
			}
			if (list.Count == 0)
			{
				TxtCenter.Text = "";
			}
			else
			{
				TxtCenter.Text = list[_centerPhase % list.Count];
			}
		}
		catch
		{
		}
	}

	public IslandWindow()
	{
		//IL_00bf: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d3: Expected O, but got Unknown
		_visible = true;
		_centerFrozen = "";
		_balanceTxt = "";
		_qwenTxt = "";
		_weatherTxt = "";
		_msgTxt = "";
		InitializeComponent();
		RestoreAnchor();
		_positionTimeout.Tick += (_,_) => { if (!IsMouseCaptured) LockPosition(); };
		Closed += (_,_) => _positionTimeout.Stop();
		PositionHandle.MouseLeftButtonUp += (_,e) => { e.Handled=true; LockPosition(); };
		bool moved=false;
		GlassDrag.Attach(this, () => { moved=true; _freeCenter=Left+ActualWidth/2; _freeTop=Top; PopupPageWindow.CloseSelf(); });
		void CommitAnchor()
		{
			if (!moved || _freeCenter is not double x) return;
			LockPosition();
			try
			{
				Directory.CreateDirectory(System.IO.Path.GetDirectoryName(AnchorFile)!);
				File.WriteAllText(AnchorFile+".tmp", FormattableString.Invariant($"{x:R},{_freeTop:R}"));
				File.Move(AnchorFile+".tmp", AnchorFile, true);
				moved=false;
			}
			catch (Exception ex) { Debug.WriteLine(ex.Message); }
		}
		LostMouseCapture+=(_,e)=>{ if(e.OriginalSource==this) CommitAnchor(); };
		PreviewMouseLeftButtonUp+=(_,_)=>CommitAnchor();
		Closing+=(_,_)=>CommitAnchor();
		SetupFlow();
		CenterOnPrimaryScreen();
		base.Loaded += IslandWindow_Loaded;
		var hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
		hover.Tick += (_, _) =>
		{
			hover.Stop();
			if (!AdjustingPosition && Card.IsMouseOver && !AgentRail.IsMouseOver && IsVisible && !_fsHidden && !PopupPageWindow.IsOpen && !MsgPopupWindow.Showing
				&& System.Windows.Input.Mouse.Captured == null && !PopupPageWindow.PointerDown())
				PopupPageWindow.OpenBelow(this);
		};
		Card.MouseEnter += (_, _) => { if (!PopupPageWindow.IsOpen && !PopupPageWindow.PointerDown()) hover.Start(); };
		Card.MouseLeave += (_, _) => hover.Stop();
		PreviewMouseDown += (_, _) => hover.Stop();
		PreviewMouseDown+=(_,e)=>{
			if(e.ChangedButton!=System.Windows.Input.MouseButton.Middle || AdjustingPosition || _fsHidden || !SuiteLink.Media)return;
			e.Handled=true;
			PopupPageWindow.CloseSelf();
			IslandMedia.Reveal();
		};
		Closed += (_, _) => hover.Stop();
		Root.MouseLeftButtonUp += (_, _) =>
		{
			if (!AdjustingPosition && !_fsHidden && !PopupPageWindow.IsOpen) PopupPageWindow.OpenBelow(this);
		};
		base.Closing += delegate(object? _, CancelEventArgs e)
		{
			if (!_allowClose)
			{
				App.Log("window: close request canceled");
				e.Cancel = true;
			}
			else
			{
				App.Log("window: close allowed");
			}
		};
		MainWindowDelegation.SetToggle(TogglePopup, PerfPanelWindow.Open);
		DispatcherTimer val = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(1L)
		};
		val.Tick += delegate
		{
			TxtTime.Text = DateTime.Now.ToString("HH:mm");
		};
		val.Start();
		Closed += (_,_) => {
			_glassClosed=true;
			_blurTimer?.Stop();
			_perfTimer?.Stop();
			if(!_blurBusy) _bg?.Dispose();
		};
	}

	public static IslandWindow Ensure()
	{
		if (_instance == null)
		{
			_instance = new IslandWindow();
		}
		return _instance;
	}

	private void IslandWindow_Loaded(object sender, RoutedEventArgs e)
	{
		//IL_0075: Unknown result type (might be due to invalid IL or missing references)
		//IL_007a: Unknown result type (might be due to invalid IL or missing references)
		//IL_008d: Expected O, but got Unknown
		//IL_00b1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c5: Expected O, but got Unknown
		//IL_00f3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f8: Unknown result type (might be due to invalid IL or missing references)
		//IL_010c: Expected O, but got Unknown
		//IL_0138: Unknown result type (might be due to invalid IL or missing references)
		//IL_013d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0150: Expected O, but got Unknown
		//IL_0174: Unknown result type (might be due to invalid IL or missing references)
		//IL_0179: Unknown result type (might be due to invalid IL or missing references)
		//IL_0188: Expected O, but got Unknown
		//IL_01f5: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			nint handle = new WindowInteropHelper(this).Handle;
			if (handle != 0)
			{
				Win32.HideFromTaskbar(handle);
				_hwndSource = HwndSource.FromHwnd(handle);
				_hwndSource?.AddHook(OnIslandWindowMessage);
			}
		}
		catch
		{
		}
		CenterOnPrimaryScreen();
		if (!_displaySettingsHooked)
		{
			_displaySettingsHooked = true;
			SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
			base.Closed += delegate
			{
				SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
				_displaySettingsHooked = false;
				_hwndSource?.RemoveHook(OnIslandWindowMessage);
				_hwndSource = null;
			};
		}
		Card.Effect = new DropShadowEffect
		{
			BlurRadius = 26.0,
			ShadowDepth = 0.0,
			Opacity = 0.3
		};
		UpdateBlurAsync();
		_blurTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(100L)
		};
		_blurTimer.Tick += async delegate
		{
			if (_visible && !SystemUiTracker.IsFullscreen)
			{
				await UpdateBlurAsync();
			}
		};
		_blurTimer.Start();
		DispatcherTimer val = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(1L)
		};
		val.Tick += delegate
		{
			SystemUiTracker.RefreshNow();
			ApplyFullscreen(SystemUiTracker.IsFullscreen);
		};
		val.Start();
		_centerTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(30L)
		};
		_centerTimer.Tick += delegate
		{
			_centerPhase++;
			UpdateCenter(anim: true);
		};
		_centerTimer.Start();
		WeatherService.Changed += WeatherChanged;
		Closed += (_, _) => WeatherService.Changed -= WeatherChanged;
		if(SuiteLink.Weather)WeatherService.Start();
		WeatherChanged();
		_perfTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(3L)
		};
		_perfTimer.Tick += delegate
		{
			CheckRefresh();
		};
		_perfTimer.Start();
		DispatcherTimer val2 = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(5L)
		};
		val2.Tick += delegate
		{
			try
			{
				if ((!_visible || !IsVisible) && !SystemUiTracker.IsFullscreen)
				{
					App.Log("guard: island restored after freeze");
					ShowIslandAnimated();
				}
			}
			catch
			{
			}
		};
		if (!_guardStarted)
		{
			_guardStarted = true;
			val2.Start();
		}
		// A detached storyboard must settle at full size, never 86% of the actual panel.
		Card.RenderTransform = new ScaleTransform(1.0, 1.0);
		Card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
		Storyboard storyboard = new Storyboard();
		DoubleAnimation doubleAnimation = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(260L))
		{
			EasingFunction = new CubicEase
			{
				EasingMode = EasingMode.EaseOut
			}
		};
		Storyboard.SetTarget((DependencyObject)(object)doubleAnimation, (DependencyObject)(object)Card.RenderTransform);
		Storyboard.SetTargetProperty((DependencyObject)(object)doubleAnimation, new PropertyPath(ScaleTransform.ScaleXProperty));
		DoubleAnimation doubleAnimation2 = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(260L))
		{
			EasingFunction = new CubicEase
			{
				EasingMode = EasingMode.EaseOut
			}
		};
		Storyboard.SetTarget((DependencyObject)(object)doubleAnimation2, (DependencyObject)(object)Card.RenderTransform);
		Storyboard.SetTargetProperty((DependencyObject)(object)doubleAnimation2, new PropertyPath(ScaleTransform.ScaleYProperty));
		DoubleAnimation doubleAnimation3 = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260L));
		Storyboard.SetTarget((DependencyObject)(object)doubleAnimation3, (DependencyObject)(object)Card);
		Storyboard.SetTargetProperty((DependencyObject)(object)doubleAnimation3, new PropertyPath(UIElement.OpacityProperty));
		storyboard.Children.Add(doubleAnimation);
		storyboard.Children.Add(doubleAnimation2);
		storyboard.Children.Add(doubleAnimation3);
		Card.BeginStoryboard(storyboard);
	}

	private void OnDisplaySettingsChanged(object? sender, EventArgs e)
	{
		QueueDisplayRecenter("SystemEvents.DisplaySettingsChanged");
	}

	private nint OnIslandWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
	{
		// Invisible padding, the seam and the drop shadow must never eat desktop clicks.
		if (message == 0x0084 && Card.IsLoaded && Card.Child.Clip != null)
		{
			int xy = unchecked((int)lParam);
			var point = Card.PointFromScreen(new System.Windows.Point(unchecked((short)xy), xy >> 16));
			if (!Card.Child.Clip.FillContains(point))
			{
				handled = true;
				return new IntPtr(-1);
			}
		}
		if (message == 0x007E)
		{
			QueueDisplayRecenter("WM_DISPLAYCHANGE");
		}
		else if (message == 0x02E0)
		{
			QueueDisplayRecenter("WM_DPICHANGED");
		}
		return nint.Zero;
	}

	private void QueueDisplayRecenter(string source)
	{
		int version = Interlocked.Increment(ref _displayChangeVersion);
		try
		{
			App.Log($"display: {source} received, primary width={Win32.GetSystemMetrics(0)}px");
			Dispatcher.BeginInvoke(new Action(async delegate
			{
				int[] delays = new int[4] { 0, 100, 300, 800 };
				foreach (int delay in delays)
				{
					if (delay > 0)
					{
						await Task.Delay(delay);
					}
					if (version != Volatile.Read(ref _displayChangeVersion) || !IsLoaded)
					{
						return;
					}
					CenterOnPrimaryScreen();
				}
				// 等分辨率、主屏及 DPI 都稳定后再移动已打开的面板，不抢焦点。
				RefreshFlow();
				_rim?.DisplayChanged();
				PerfPanelWindow.FollowPrimaryDisplay();
				SystemUiTracker.RefreshNow();
				Dispatcher.BeginInvoke(new Action(delegate
				{
					if (version != Volatile.Read(ref _displayChangeVersion) || !IsLoaded || SystemUiTracker.IsFullscreen)
					{
						return;
					}
					_fsHidden = false;
					_blurTimer?.Start();
					if (!_visible || !IsVisible)
					{
						App.Log("display: restoring island after display change");
						_visible = false;
						ShowIslandAnimated();
					}
				}), DispatcherPriority.ApplicationIdle);
				_ = UpdateBlurAsync();
			}), DispatcherPriority.Normal);
		}
		catch
		{
		}
	}

	private readonly DispatcherTimer _positionTimeout = new() { Interval=TimeSpan.FromSeconds(30) };
	internal bool AdjustingPosition => PositionHandle.Visibility==Visibility.Visible;
	internal void AdjustPositionOnce()
	{
		PositionHandle.Visibility=Visibility.Visible;
		_positionTimeout.Stop();
		_positionTimeout.Start();
	}
	private void LockPosition()
	{
		_positionTimeout.Stop();
		PositionHandle.Visibility=Visibility.Collapsed;
	}
	private double? _freeCenter;
	private static string AnchorFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","capsule-position.txt");
	private void RestoreAnchor()
	{
		try
		{
			if(!File.Exists(AnchorFile))return;
			var p=File.ReadAllText(AnchorFile).Split(',');
			var culture=System.Globalization.CultureInfo.InvariantCulture;
			if(p.Length==2 && double.TryParse(p[0],System.Globalization.NumberStyles.Float,culture,out var x)
				&& double.TryParse(p[1],System.Globalization.NumberStyles.Float,culture,out var y)
				&& double.IsFinite(x) && double.IsFinite(y))
			{ _freeCenter=x; _freeTop=y; }
		}
		catch(Exception ex){ Debug.WriteLine(ex.Message); }
	}
	private double _freeTop;
	private void CenterOnPrimaryScreen()
	{
		if (_freeCenter is double center)
		{
			var area=SystemParameters.WorkArea;
			Left=Math.Clamp(center-Width/2,area.Left,Math.Max(area.Left,area.Right-Width));
			Top=Math.Clamp(_freeTop,area.Top,Math.Max(area.Top,area.Bottom-Height));
			return;
		}
		double windowWidth = Width;
		double windowHeight = (ActualHeight > 0.0) ? ActualHeight : Height;
		nint hwnd = new WindowInteropHelper(this).Handle;
		int screenWidth = Win32.GetSystemMetrics(0);
		if (hwnd != 0 && screenWidth > 0)
		{
			uint dpi = Win32.PrimaryWorkArea().Dpi;
			int windowWidthPx = (int)Math.Round(windowWidth * (double)dpi / 96.0);
			int windowHeightPx = (int)Math.Round(windowHeight * (double)dpi / 96.0);

			int x = (screenWidth - windowWidthPx) / 2;
			int y = (int)Math.Round(19.0 * (double)dpi / 96.0);
			Left = (double)x * 96.0 / (double)dpi;
			Top = 19.0;
			bool positioned = Win32.SetWindowPos(hwnd, nint.Zero, x, y, windowWidthPx, windowHeightPx, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);

			uint actualDpi = Win32.GetDpiForWindow(hwnd);
			if (actualDpi == 0u)
			{
				actualDpi = dpi;
			}
			if (actualDpi != dpi)
			{
				dpi = actualDpi;
				windowWidthPx = (int)Math.Round(windowWidth * (double)dpi / 96.0);
				windowHeightPx = (int)Math.Round(windowHeight * (double)dpi / 96.0);
			}
			x = (screenWidth - windowWidthPx) / 2;
			y = (int)Math.Round(19.0 * (double)dpi / 96.0);
			Left = (double)x * 96.0 / (double)dpi;
			Top = 19.0;
			if (!Win32.SetWindowPos(hwnd, nint.Zero, x, y, windowWidthPx, windowHeightPx, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE))
			{
				positioned = false;
			}
			if (!positioned)
			{
				App.Log($"display: SetWindowPos failed ({Marshal.GetLastWin32Error()})");
			}
			else if (!Win32.GetWindowRect(hwnd, out Win32.RECT finalRect) || Math.Abs(finalRect.Left - x) > 2 || Math.Abs(finalRect.Top - y) > 2 || Math.Abs((finalRect.Right - finalRect.Left) - windowWidthPx) > 2)
			{
				App.Log($"display: geometry differs; target x={x}px width={windowWidthPx}px primary={screenWidth}px dpi={dpi}");
			}
			else
			{
				App.Log($"display: centered x={x}px width={windowWidthPx}px primary={screenWidth}px dpi={dpi}");
			}
			return;
		}
		Left = (SystemParameters.PrimaryScreenWidth - windowWidth) / 2.0;
		Top = 19.0;
	}

	// One worker at a time. The UI reads pixels only after the copy has completed.
	private byte[] _glassPixels = Array.Empty<byte>();
	private readonly byte[] _lastSamples = new byte[48*8*3];
	private int _lastFrameWidth, _lastFrameHeight;
	private WriteableBitmap? _glassFrame;
	private bool _glassClosed;

	private bool CopyGlass(System.Drawing.Rectangle rect, int x, int y, int width, int height)
	{
		const System.Drawing.Imaging.PixelFormat format = System.Drawing.Imaging.PixelFormat.Format32bppRgb;
		if (_bg == null || _bg.Width != rect.Width || _bg.Height != rect.Height)
		{
			_bg?.Dispose();
			_bg = new Bitmap(rect.Width, rect.Height, format);
			_glassPixels = new byte[rect.Width*rect.Height*4];
		}
		using (Graphics graphics = Graphics.FromImage(_bg))
			graphics.CopyFromScreen(rect.X, rect.Y, 0, 0, rect.Size);
		var data = _bg.LockBits(new System.Drawing.Rectangle(0,0,rect.Width,rect.Height), ImageLockMode.ReadOnly, format);
		try { Marshal.Copy(data.Scan0, _glassPixels, 0, _glassPixels.Length); }
		finally { _bg.UnlockBits(data); }

		// Replace the island's own pixels by an interpolated strip beneath the glass.
		int stride = rect.Width*4;
		int below = y+height;
		int rows = Math.Min(16,rect.Height-below-2);
		int diff=0, k=0, red=0, green=0, blue=0;
		bool resized = _lastFrameWidth!=rect.Width || _lastFrameHeight!=rect.Height;
		for (int j=0;j<8;j++)
		{
			int row = (2*j+1)*rect.Height/16;
			if (row>=y && row<below) row=below+(row-y)*rows/height;
			for(int i=0;i<48;i++)
			{
				int at = row*stride + 4*((2*i+1)*rect.Width/96);
				blue+=_glassPixels[at]; green+=_glassPixels[at+1]; red+=_glassPixels[at+2];
				for(int c=0;c<3;c++,k++){
					int d=Math.Abs(_glassPixels[at+c]-_lastSamples[k]);
					diff+=d;
				}
			}
		}
		if(!resized && diff == 0) return false;
		k=0;
		for(int j=0;j<8;j++)
		{
			int row=(2*j+1)*rect.Height/16;
			if(row>=y && row<below) row=below+(row-y)*rows/height;
			for(int i=0;i<48;i++){
				int at=row*stride+4*((2*i+1)*rect.Width/96);
				for(int c=0;c<3;c++) _lastSamples[k++]=_glassPixels[at+c];
			}
		}
		_pendingBg = ((red/384)<<16) | ((green/384)<<8) | (blue/384);
		for(int i=0;i<height;i++)
		{
			int src=(below+i*rows/height)*stride+x*4;
			Buffer.BlockCopy(_glassPixels,src,_glassPixels,(y+i)*stride+x*4,width*4);
		}
		_lastFrameWidth=rect.Width; _lastFrameHeight=rect.Height;
		return true;
	}

	private async Task UpdateBlurAsync()
	{
		if (_glassClosed || _blurBusy || !_visible || !IsVisible || SystemUiTracker.IsFullscreen) return;
		_blurBusy = true;
		try
		{
			double sc=VisualTreeHelper.GetDpi(this).DpiScaleX;
			int iw=(int)Math.Round(Card.Width*sc);
			int ih=(int)Math.Round(ActualHeight*sc);
			if (iw<=0 || ih<=0) return;
			int ix=(int)Math.Round((Left+(Width-Card.Width)*.5)*sc);
			int iy=(int)Math.Round(Top*sc);
			var rect = new System.Drawing.Rectangle(Math.Max(0,ix-18),Math.Max(0,iy-18),iw+36,ih+36);
			if(ix<rect.X || iy<rect.Y) return;
			bool changed=await Task.Run(()=>CopyGlass(rect,ix-rect.X,iy-rect.Y,iw,ih));
			if(_glassClosed) return;

			if(!changed) return;
			if(_glassFrame==null || _glassFrame.PixelWidth!=rect.Width || _glassFrame.PixelHeight!=rect.Height)
			{
				_glassFrame=new WriteableBitmap(rect.Width,rect.Height,96,96,PixelFormats.Bgr32,null);
				BlurImage.Source=_glassFrame;
			}
			_glassFrame.WritePixels(new Int32Rect(0,0,rect.Width,rect.Height),_glassPixels,rect.Width*4,0);
			UpdateInkFromBackground(_pendingBg);
		}
		catch (Exception ex) { _lastFrameWidth=0; App.Log("glass: "+ex.GetType().Name); }
		finally
		{
			_blurBusy=false;
			if(_glassClosed) _bg?.Dispose();
			else TuneGlass();
		}
	}

	private void TuneGlass()
	{
		if (_blurTimer == null) return;
		int delay = _lowRefresh ? 350 : 100;
		var interval=TimeSpan.FromMilliseconds(delay);
		if (_blurTimer.Interval != interval) _blurTimer.Interval=interval;
	}

	private void CheckRefresh()
	{
		double mem=PerfService.MemoryLoad() ?? 0;
		// Only reuse fresh GPU/VRAM data from a user-opened performance panel.
		var snap = Environment.TickCount64-PerfPanelWindow.LastSampleTick<6000 ? PerfPanelWindow.LastSnapshot : null;
		double gpu=snap?.GpuPct ?? 0, vram=snap?.GpuMemPct ?? 0;
		if(mem>=92 || vram>=95 || gpu>=96) _lowRefresh=true;
		else if(mem<88 && gpu<88 && vram<88) _lowRefresh=false;
		TuneGlass();
	}

	public void ApplyFullscreen(bool fullscreen)
	{
		if (fullscreen)
		{
			if (!_fsHidden)
			{
				App.Log("fullscreen: hiding island");
				_fsHidden = true;
				SyncRecord();
				MsgPopupWindow.StopAll();
				PopupPageWindow.CloseSelf();
				_blurTimer?.Stop();
				HideIslandAnimated();
			}
		}
		else if (_fsHidden)
		{
			App.Log("fullscreen: restoring island");
			_fsHidden = false;
			ShowIslandAnimated();
			SyncRecord();

			_blurTimer?.Start();
			_ = UpdateBlurAsync();
		}
	}

	private void HideIslandAnimated()
	{
		if (_visible)
		{
			_visible = false;
			int version = ++_visibilityVersion;
			DoubleAnimation doubleAnimation = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(180L));
			doubleAnimation.Completed += delegate
			{
				if (version == _visibilityVersion && !_visible && _fsHidden)
				{
					Hide();
				}
			};
			Card.BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		}
	}

	private void ShowIslandAnimated()
	{
		//IL_0059: Unknown result type (might be due to invalid IL or missing references)
		if (!_visible || !IsVisible)
		{
			++_visibilityVersion;
			_visible = true;
			Card.BeginAnimation(UIElement.OpacityProperty, null);
			Show();
			Card.RenderTransform = new ScaleTransform(1.0, 1.0);
			Card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
			DoubleAnimation doubleAnimation = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(260L));
			doubleAnimation.Completed += delegate
			{
				Card.RenderTransform = null;
			};
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, doubleAnimation);
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, doubleAnimation);
			DoubleAnimation animation = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260L));
			Card.BeginAnimation(UIElement.OpacityProperty, animation);
		}
	}

	// ===== 岛文字自动反色 =====
	// 玻璃罩(半透白雾)在中段大约会把底色提亮这么多，取色时先算进去，不然判深浅会偏暗。
	private const double GlassVeil = 0.1;

	/// <summary>
	/// 岛盖住的屏幕一变色，就把三段字改成"跟底色反着来"的颜色。
	/// 取反色(255-底色)之后按 WCAG 对比度校验：不够清楚就往纯黑/纯白拉，保证一定看得见。
	/// </summary>
	private void UpdateInkFromBackground(int bgArgb)
	{
		if (bgArgb < 0)
		{
			return;
		}
		byte br = (byte)((bgArgb >> 16) & 0xFF);
		byte bgc = (byte)((bgArgb >> 8) & 0xFF);
		byte bb = (byte)(bgArgb & 0xFF);
		System.Windows.Media.Color bg = System.Windows.Media.Color.FromRgb(
			(byte)(br * (1.0 - GlassVeil) + 255.0 * GlassVeil),
			(byte)(bgc * (1.0 - GlassVeil) + 255.0 * GlassVeil),
			(byte)(bb * (1.0 - GlassVeil) + 255.0 * GlassVeil));
		double lum=RelLum(bg);
		bool useWhite=lum<(_inkArgb==0?.21:(_inkArgb & 255)>128?.26:.16);
		System.Windows.Media.Color ink = useWhite ? Colors.White : System.Windows.Media.Color.FromRgb(10,13,21);
		if (_inkArgb != 0 && TextRow.Effect != null)
		{
			// 底色一直在轻微抖动，差别不大就别重刷，免得文字闪
			int or = (_inkArgb >> 16) & 0xFF;
			int og = (_inkArgb >> 8) & 0xFF;
			int ob = _inkArgb & 0xFF;
			if (Math.Abs(or - ink.R) + Math.Abs(og - ink.G) + Math.Abs(ob - ink.B) < 12)
			{
				return;
			}
		}
		_inkArgb = (1 << 24) | (ink.R << 16) | (ink.G << 8) | ink.B;
		ReadVeil.Fill = new SolidColorBrush(useWhite
			? System.Windows.Media.Color.FromArgb(88,5,9,17)
			: System.Windows.Media.Color.FromArgb(92,255,255,255));
		SolidColorBrush brush = new SolidColorBrush(ink);
		((Freezable)brush).Freeze();
		TxtTime.Foreground = brush;
		TxtCenter.Foreground = brush;
		TxtRight.Foreground = brush;
		// 一圈反向描边：底色半亮半暗/花里胡哨时字形也咬得住
		System.Windows.Media.Color halo = System.Windows.Media.Color.FromRgb(
			(byte)(255 - ink.R), (byte)(255 - ink.G), (byte)(255 - ink.B));
		TextRow.Effect = new DropShadowEffect
		{
			Color = halo,
			BlurRadius = 2,
			ShadowDepth = 0.0,
			Opacity = 0.72,
			Direction = 0.0
		};
	}

	/// <summary>尽可能保留反色；中间调优先选择实际对比度更高的端点。</summary>
	private static System.Windows.Media.Color PickInk(System.Windows.Media.Color bg)
	{
		double lb = RelLum(bg);
		System.Windows.Media.Color inv = System.Windows.Media.Color.FromRgb(
			(byte)(255 - bg.R), (byte)(255 - bg.G), (byte)(255 - bg.B));
		System.Windows.Media.Color far = Contrast(lb, 0.0) >= Contrast(lb, 1.0) ? Colors.Black : Colors.White;
		for (double t = 0.0; t <= 1.0001; t += 0.1)
		{
			System.Windows.Media.Color c = Mix(inv, far, t);
			if (Contrast(RelLum(c), lb) >= 7.0)
			{
				return c;
			}
		}
		return far;
	}

	private static System.Windows.Media.Color Mix(System.Windows.Media.Color a, System.Windows.Media.Color b, double t)
	{
		return System.Windows.Media.Color.FromRgb(
			(byte)(a.R + (b.R - a.R) * t),
			(byte)(a.G + (b.G - a.G) * t),
			(byte)(a.B + (b.B - a.B) * t));
	}

	/// <summary>sRGB 相对亮度 0..1</summary>
	private static double RelLum(System.Windows.Media.Color c)
	{
		return 0.2126 * Lin(c.R / 255.0) + 0.7152 * Lin(c.G / 255.0) + 0.0722 * Lin(c.B / 255.0);
	}

	private static double Lin(double v)
	{
		if (v <= 0.03928)
		{
			return v / 12.92;
		}
		return Math.Pow((v + 0.055) / 1.055, 2.4);
	}

	/// <summary>WCAG 对比度 1..21</summary>
	private static double Contrast(double l1, double l2)
	{
		double hi = Math.Max(l1, l2);
		double lo = Math.Min(l1, l2);
		return (hi + 0.05) / (lo + 0.05);
	}

	public void TogglePopup()
	{
		if (PopupPageWindow.IsOpen)
		{
			PopupPageWindow.CloseSelf();
		}
		else
		{
			PopupPageWindow.OpenBelow(this);
		}
	}

	
	}
