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

	private bool _guardStarted;

	private bool _displaySettingsHooked;

	private HwndSource? _hwndSource;

	private int _displayChangeVersion;

	private int _visibilityVersion;

	private DispatcherTimer? _perfTimer;

	private GlassCadence? _blurTimer;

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
		_balanceTxt = double.IsNaN(balance) ? "" : $"¥{balance:0.00}";
		_centerFrozen = "";
		SetCenterText();
	}

	public void SetQwenBalance(double balance)
	{
		_qwenTxt = double.IsNaN(balance) ? "" : $"¥{balance:0.00}";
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
		TxtTime.Text=DateTime.Now.ToString("HH:mm");
		Closed+=(_,_)=>EndArrival(false);
		PreviewMouseDown+=(_,_)=>EndArrival(false);
		RestoreAnchor(IslandScreen.Primary());
		DpiChanged+=(_,_)=>QueueDisplayRecenter("WPF.DpiChanged");
		_positionTimeout.Tick += (_,_) => { if (!IsMouseCaptured) LockPosition(); };
		Closed += (_,_) => _positionTimeout.Stop();
		PositionHandle.MouseLeftButtonUp += (_,e) => { e.Handled=true; LockPosition(); };
		bool moved=false;
		GlassDrag.Attach(this, () => {
			var screen=IslandScreen.Primary();
			if (_anchorProfile!=screen.Profile || !Win32.GetWindowRect(new WindowInteropHelper(this).Handle,out var box))return;
			_anchor=screen.Fraction((box.Left+box.Right)*.5,box.Top);
			moved=true; PopupPageWindow.CloseSelf();
		});
		void CommitAnchor()
		{
			if (!moved) return;
			moved=false;
			LockPosition();
			if(_anchorProfile==IslandScreen.Primary().Profile)SaveAnchor();
		}
		LostMouseCapture+=(_,e)=>{ if(e.OriginalSource==this) CommitAnchor(); };
		PreviewMouseLeftButtonUp+=(_,_)=>CommitAnchor();
		Closing+=(_,_)=>CommitAnchor();
		SetupFlow();
		SetupShelf();
		CenterOnPrimaryScreen();
		base.Loaded += IslandWindow_Loaded;
		var hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
		hover.Tick += (_, _) =>
		{
			hover.Stop();
            if (!InArrival && !AdjustingPosition && !_landing && _drawer==null && !_sending && Card.IsMouseOver && !AgentRail.IsMouseOver && !InboxChip.IsMouseOver && IsVisible && !_fsHidden && !PopupPageWindow.IsOpen && !MsgPopupWindow.Showing
				&& System.Windows.Input.Mouse.Captured == null && !PopupPageWindow.PointerDown())
				PopupPageWindow.OpenBelow(this);
		};
		Card.MouseEnter += (_, _) => { if (!InArrival && !PopupPageWindow.IsOpen && !PopupPageWindow.PointerDown()) hover.Start(); };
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
			_drawer?.Close();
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
			val.Stop();
			_centerTimer?.Stop();
			_blurTimer?.Stop();
			_perfTimer?.Stop();
			BlurImage.Source=null;_glassFrame=null;
			if(!_blurBusy) ReleaseCapture();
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
		// This HWND ends exactly at the glass edge. An outer shadow would
		// be cut to a grey rectangle. Keep TextRow's contrast effect inside.
		_blurTimer ??= new GlassCadence(this,()=>_ = UpdateBlurAsync());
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
		Closed+=(_,_)=>val.Stop();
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
				if (!_fsHidden && !SuiteLink.Parked && (!_visible || !IsVisible) && !SystemUiTracker.IsFullscreen)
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
		ArrivalLoaded();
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
			if (_landing && new Rect(Card.RenderSize).Contains(point)) return IntPtr.Zero;
			if (_awaitingArrival || (ArrivalFace.Clip!=null && !ArrivalFace.Clip.FillContains(point)) || !Card.Child.Clip.FillContains(point))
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
		GlassCadence.DisplaysChanged();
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
					RefreshFlow();
					CenterOnPrimaryScreen();
					RefreshOverlays();
				}
				// 等分辨率、主屏及 DPI 都稳定后再移动已打开的面板，不抢焦点。
				_rim?.DisplayChanged();
				PerfPanelWindow.FollowPrimaryDisplay();
				SystemUiTracker.RefreshNow();
				Dispatcher.BeginInvoke(new Action(delegate
				{
					if (version != Volatile.Read(ref _displayChangeVersion) || !IsLoaded || SystemUiTracker.IsFullscreen)
					{
						return;
					}
					if(SuiteLink.Parked)return;
					if(_fsHidden){ApplyFullscreen(false);return;}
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
		EndArrival(false);
		PositionHandle.Visibility=Visibility.Visible;
		_positionTimeout.Stop();
		_positionTimeout.Start();
	}
	private void LockPosition()
	{
		_positionTimeout.Stop();
		PositionHandle.Visibility=Visibility.Collapsed;
	}
	private IslandAnchor _anchor=IslandAnchor.Default;
	private static string AnchorFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","capsule-position.txt");
	private string? _anchorProfile;
	private static string RatioFile=>System.IO.Path.ChangeExtension(AnchorFile,"ratio.txt");
	private void SaveAnchor()
	{
		if(!_anchor.Valid)return;
		try
		{
			var file=RatioFile;
			Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
			File.WriteAllText(file+".tmp",FormattableString.Invariant($"{_anchor.CenterX:R},{_anchor.TopY:R}"));
			File.Move(file+".tmp",file,true);
		}
		catch(Exception ex){Debug.WriteLine(ex.Message);}
	}
	private void RestoreAnchor(IslandScreen screen)
	{
		if(_anchorProfile==screen.Profile)return;
		_anchorProfile=screen.Profile;
		try
		{
			bool legacy=!File.Exists(RatioFile);
			var file=legacy?AnchorFile:RatioFile;
			if(!File.Exists(file))return;
			var p=File.ReadAllText(file).Split(',');
			var culture=System.Globalization.CultureInfo.InvariantCulture;
			if(p.Length==2 && double.TryParse(p[0],System.Globalization.NumberStyles.Float,culture,out var x)
				&& double.TryParse(p[1],System.Globalization.NumberStyles.Float,culture,out var y)
				&& double.IsFinite(x) && double.IsFinite(y))
			{
				if(legacy && (!screen.AcceptLegacy(x) || y<0 || y*screen.Scale>=screen.PanelHeight))return;
				var candidate=legacy?screen.Fraction(x*screen.Scale,y*screen.Scale):new IslandAnchor(x,y);
				if(!candidate.Valid)return;
				_anchor=candidate;
				if(legacy)SaveAnchor(); // preserve the old DIP file for rollback
			}
		}
		catch(Exception ex){ Debug.WriteLine(ex.Message); }
	}
	private void CenterOnPrimaryScreen()
	{
		var screen=IslandScreen.Primary();
		RestoreAnchor(screen);
		if(Width!=_layoutWidth)Width=_layoutWidth;
		if(Height!=LayoutHeight)Height=LayoutHeight;
		screen.Position(this,screen.Host(_anchor,_layoutWidth,LayoutHeight));
	}
	private void RefreshOverlays()
	{
		// A change of DPI may keep the same DIP size and not fire SizeChanged.
		InvalidateMeasure();
		PopupPageWindow.Reanchor(true);
		MsgPopupWindow.Reanchor(true);
		TokenWindow.Reanchor();
		GlassDrag.RefitPages();
		LyricConductor.Reanchor();
		_rim?.DisplayChanged();
	}

	// One worker at a time. The UI reads pixels only after the copy has completed.
	private byte[] _glassPixels = Array.Empty<byte>();
	private readonly byte[] _lastSamples = new byte[48*8*3];
	private int _lastFrameWidth, _lastFrameHeight;
	private WriteableBitmap? _glassFrame;
	private bool _glassClosed;
	private readonly ScaleTransform _glassCrop=new(1,1);
	private double _sampleDip;
	private void FitSample(double width)
	{
		// Keep the centre of a full-width capture fixed during a split.
		// The existing capsule clip exposes it; don't squeeze the backdrop.
		double scale=width>0 && _sampleDip>width+.5 ? _sampleDip/width : 1;
		if(_glassCrop.ScaleX!=scale)_glassCrop.ScaleX=scale;
	}
	private void ReleaseCapture()
	{
		_bg?.Dispose();_bg=null;
		_glassPixels=Array.Empty<byte>();
	}

	private bool CopyGlass(System.Drawing.Rectangle rect, int x, int y, int width, int height)
	{
		const System.Drawing.Imaging.PixelFormat format = System.Drawing.Imaging.PixelFormat.Format32bppRgb;
		if (_bg == null || _bg.Width != rect.Width || _bg.Height != rect.Height)
		{
			_bg?.Dispose();
			_bg = new Bitmap(rect.Width, rect.Height, format);
			int bytes=rect.Width*rect.Height*4;
			if(_glassPixels.Length<bytes || _glassPixels.Length>bytes*2)
				_glassPixels=GC.AllocateUninitializedArray<byte>(bytes);
		}
		using (Graphics graphics = Graphics.FromImage(_bg))
			graphics.CopyFromScreen(rect.X, rect.Y, 0, 0, rect.Size);
		var data = _bg.LockBits(new System.Drawing.Rectangle(0,0,rect.Width,rect.Height), ImageLockMode.ReadOnly, format);
		try { Marshal.Copy(data.Scan0, _glassPixels, 0, rect.Width*rect.Height*4); }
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
		ProbeFileDrag();
		_blurBusy = true;
		try
		{
			double sc=VisualTreeHelper.GetDpi(this).DpiScaleX;
			// The host reserves the largest endpoint until EndMorph. Sampling
			// Card.Width here used to allocate a GDI and WPF bitmap per frame.
			double sampleDip=_morph<1 || _phase is >0 and <1 ? _layoutWidth : Card.Width;
			int iw=(int)Math.Round(sampleDip*sc);
			int ih=(int)Math.Round(ActualHeight*sc);
			if (iw<=0 || ih<=0) return;
			if(!Win32.GetWindowRect(new WindowInteropHelper(this).Handle,out var host))return;
			int ix=host.Left+(host.Right-host.Left-iw)/2;
			int iy=host.Top;
			var rect = new System.Drawing.Rectangle(Math.Max(0,ix-18),Math.Max(0,iy-18),iw+36,ih+36);
			if(ix<rect.X || iy<rect.Y) return;
			bool changed=await Task.Run(()=>CopyGlass(rect,ix-rect.X,iy-rect.Y,iw,ih));
			if(_glassClosed) return;

			if(!changed) return;
			_blurTimer?.Wake();
			if(_glassFrame==null || _glassFrame.PixelWidth!=rect.Width || _glassFrame.PixelHeight!=rect.Height)
			{
				_glassFrame=new WriteableBitmap(rect.Width,rect.Height,96,96,PixelFormats.Bgr32,null);
				BlurImage.Source=_glassFrame;
				BlurImage.RenderTransformOrigin=new System.Windows.Point(.5,.5);
				BlurImage.RenderTransform=_glassCrop;
			}
			_sampleDip=sampleDip;
			FitSample(Card.Width);
			_glassFrame.WritePixels(new Int32Rect(0,0,rect.Width,rect.Height),_glassPixels,rect.Width*4,0);
			UpdateInkFromBackground(_pendingBg);
		}
		catch (Exception ex) { _lastFrameWidth=0; _blurTimer?.BackOff(); App.Log("glass: "+ex.GetType().Name); }
		finally
		{
			_blurBusy=false;
			if(_glassClosed) ReleaseCapture();
		}
	}


	private void CheckRefresh()
	{
		double mem=PerfService.MemoryLoad() ?? 0;
		// Only reuse fresh GPU/VRAM data from a user-opened performance panel.
		var snap = Environment.TickCount64-PerfPanelWindow.LastSampleTick<6000 ? PerfPanelWindow.LastSnapshot : null;
		double gpu=snap?.GpuPct ?? 0, vram=snap?.GpuMemPct ?? 0;
		if(mem>=92 || vram>=95 || gpu>=96) GlassCadence.UnderPressure=true;
		else if(mem<88 && gpu<88 && vram<88) GlassCadence.UnderPressure=false;
	}

	public void ApplyFullscreen(bool fullscreen)
	{
        fullscreen |= SuiteLink.Parked;
		if (fullscreen)
		{
			if (!_fsHidden)
			{
				App.Log("fullscreen: hiding island");
				_fsHidden = true;
				EndArrival(false);
				SyncRecord();
                MsgPopupWindow.EnterQuiet();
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
            MsgPopupWindow.LeaveQuiet();
			SyncRecord();

			_blurTimer?.Start();
		}
	}

	private void HideIslandAnimated()
	{
		if (_visible)
		{
			_visible = false;
			int version = ++_visibilityVersion;
			DoubleAnimation doubleAnimation = new DoubleAnimation(Card.Opacity, 0.0, TimeSpan.FromMilliseconds(180L));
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
        if(SuiteLink.Parked)return;
		//IL_0059: Unknown result type (might be due to invalid IL or missing references)
		if (!_visible || !IsVisible)
		{
			int version=++_visibilityVersion;
			_visible = true;
			Card.BeginAnimation(UIElement.OpacityProperty, null);
			Show();
			Card.RenderTransform = new ScaleTransform(1.0, 1.0);
			Card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
			DoubleAnimation doubleAnimation = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(260L));
			doubleAnimation.Completed += delegate
			{
				if(version==_visibilityVersion)Card.RenderTransform = null;
			};
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, doubleAnimation);
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, doubleAnimation);
			DoubleAnimation animation = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260L));
			Card.BeginAnimation(UIElement.OpacityProperty, animation);
		}
	}

	// ===== 岛文字自动反色 =====
	/// <summary>按玻璃底色切换纯色文字，保留明暗切换的滞回区间。</summary>
	private void UpdateInkFromBackground(int bgArgb)
	{
		if (bgArgb < 0)
		{
			return;
		}
		bool useWhite = IslandGlass.WhiteText(bgArgb, _inkArgb == 0 ? null : (_inkArgb & 255) > 128);
		var ink = IslandGlass.Ink(useWhite);
		int nextInk = (1 << 24) | (ink.R << 16) | (ink.G << 8) | ink.B;
		if (nextInk == _inkArgb) return;
		_inkArgb = nextInk;
		ReadVeil.Fill = new SolidColorBrush(IslandGlass.Veil(useWhite));
		SolidColorBrush brush = new SolidColorBrush(ink);
		((Freezable)brush).Freeze();
		TxtTime.Foreground = brush;
		TxtCenter.Foreground = brush;
		TxtRight.Foreground = brush;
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
