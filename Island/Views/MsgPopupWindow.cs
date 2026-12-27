using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class MsgPopupWindow : Window
{
	private sealed class PopupRequest
	{
		public string Label = "";
		public string Text = "";
		public int Seconds;
	}

	private static readonly List<MsgPopupWindow> Active = new List<MsgPopupWindow>();

	private static readonly Queue<PopupRequest> PendingImPopups = new Queue<PopupRequest>();

	private static bool _queuedImPopupActive;

	private readonly DispatcherTimer _hide;

	private readonly string _label;

	private readonly Action? _onOpen;

	private readonly bool _isQueuedImPopup;

	private bool _retracting;







	private MsgPopupWindow(string label, string text, int seconds, bool alert, Action? onOpen = null, bool queuedImPopup = false)
	{
		//IL_00da: Unknown result type (might be due to invalid IL or missing references)
		//IL_00df: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f2: Expected O, but got Unknown
		InitializeComponent();
		GlassDrag.Attach(this);
		_label = label;
		_onOpen = onOpen;
		_isQueuedImPopup = queuedImPopup;
		TxtTitle.Text = (alert ? "⚠ " : "") + label;
		// 非告警时不要在代码里写死颜色 —— 交给 XAML 的 {DynamicResource InkText}，
		// 这样它会跟着背景反色；只有告警(红)才用代码覆盖。
		if (alert)
		{
			TxtTitle.Foreground = new SolidColorBrush(Color.FromRgb(byte.MaxValue, 69, 58));
		}
		int split = text.IndexOf('：');
		if (queuedImPopup && split is > 0 and <= 36 && split + 1 < text.Length)
		{
			TxtTitle.Text = label + " · " + text[..split];
			text = text[(split + 1)..].TrimStart();
		}
		TxtBody.Text = text;
		if (text.Length > 65)
			TxtBody.ToolTip = new TextBlock { Text = text, MaxWidth = 420, TextWrapping = TextWrapping.Wrap };
		TxtTime.Text = DateTime.Now.ToString("HH:mm");
		lock (Active)
		{
			Active.Add(this);
		}
		base.Closed += delegate
		{
			_hide?.Stop();
			lock (Active)
			{
				Active.Remove(this);
			}
			if (_isQueuedImPopup)
			{
				_queuedImPopupActive = false;
				Dispatcher.BeginInvoke(new Action(ShowNextQueuedImPopup), DispatcherPriority.Background);
			}
		};
		_hide = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(seconds)
		};
		_hide.Tick += delegate
		{
			if (Mouse.Captured == this) return;
			Retract();
		};
		Card.MouseEnter += (_, _) => _hide.Stop();
		Card.MouseLeave += (_, _) => { if (!_retracting) _hide.Start(); };
	}

	public static void Show(string label, string text, int seconds = 10, bool alert = false, Action? onOpen = null)
	{
		Dispatcher? val = Application.Current?.Dispatcher;
		if (val == null)
		{
			return;
		}
		val.Invoke((Action)(() => ShowCore(label, text, seconds, alert, onOpen, queuedImPopup: false)));
	}

	public static void ShowQueued(string label, string text, int seconds = 12)
	{
		Dispatcher? dispatcher = Application.Current?.Dispatcher;
		if (dispatcher == null)
		{
			return;
		}
		Action enqueue = delegate
		{
			PendingImPopups.Enqueue(new PopupRequest { Label = label, Text = text, Seconds = seconds });
			ShowNextQueuedImPopup();
		};
		if (dispatcher.CheckAccess())
		{
			enqueue();
		}
		else
		{
			dispatcher.BeginInvoke(enqueue, DispatcherPriority.Normal);
		}
	}

	private static void ShowNextQueuedImPopup()
	{
		if (_queuedImPopupActive || PendingImPopups.Count == 0)
		{
			return;
		}
		PopupRequest request = PendingImPopups.Dequeue();
		_queuedImPopupActive = true;
		try
		{
			ShowCore(request.Label, request.Text, request.Seconds, alert: false, onOpen: null, queuedImPopup: true);
		}
		catch
		{
			_queuedImPopupActive = false;
			Dispatcher? dispatcher = Application.Current?.Dispatcher;
			dispatcher?.BeginInvoke(new Action(ShowNextQueuedImPopup), DispatcherPriority.Background);
		}
	}

	private static void ShowCore(string label, string text, int seconds, bool alert, Action? onOpen, bool queuedImPopup)
	{
		MsgPopupWindow msgPopupWindow = new MsgPopupWindow(label, text, seconds, alert, onOpen, queuedImPopup);
		Rect workArea = SystemParameters.WorkArea;
		int num;
		lock (Active)
		{
			num = Active.Count - 1;
		}
		msgPopupWindow.Left = workArea.Right - msgPopupWindow.Width - 10.0;
		msgPopupWindow.Top = Math.Max(workArea.Top + 8, workArea.Bottom - msgPopupWindow.Height - 16 - num * (msgPopupWindow.Height + 8));
		msgPopupWindow.Show();
		// Match the more opaque background so text remains dark and readable over video.
		InkTheme.ExcludeSelfFromCapture(msgPopupWindow);
		InkTheme.Apply(msgPopupWindow, 0.875);
		msgPopupWindow.AnimateIn();
	}

	private void AnimateIn()
	{
		//IL_003c: Unknown result type (might be due to invalid IL or missing references)
		Card.RenderTransform = new ScaleTransform(0.82, 0.82);
		Card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
		DoubleAnimation animation = new DoubleAnimation(0.82, 1.0, TimeSpan.FromMilliseconds(280L))
		{
			EasingFunction = new CubicEase
			{
				EasingMode = EasingMode.EaseOut
			}
		};
		Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
		Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
		DoubleAnimation animation2 = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(240L));
		BeginAnimation(UIElement.OpacityProperty, animation2);
		if (!Card.IsMouseOver) _hide.Start();
	}

	private void Card_Click(object sender, MouseButtonEventArgs e)
	{
		if (_onOpen != null)
		{
			try
			{
				_onOpen();
			}
			catch
			{
			}
		}
		else
		{
			try
			{
				ImMonitorService.Restore(_label);
			}
			catch
			{
			}
		}
		Retract();
	}

	public void Retract()
	{
		if (!_retracting)
		{
			_retracting = true;
			_hide.Stop();
			DoubleAnimation animation = new DoubleAnimation(1.0, 0.88, TimeSpan.FromMilliseconds(180L));
			DoubleAnimation doubleAnimation = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(180L));
			doubleAnimation.Completed += delegate
			{
				Close();
			};
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
			BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		}
	}

	
	}
