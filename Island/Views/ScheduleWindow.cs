using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class ScheduleWindow : Window
{
	private static ScheduleWindow? _instance;

	private string? _selectedId;

	private int _taps;

	private DateTime _lastTap;

	private bool _closing;

	private DateTime _lastClick = DateTime.MinValue;

	private int _clickSeq;









	private ScheduleWindow()
	{
		InitializeComponent();
		GlassDrag.Attach(this);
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
		InpDate.Text = DateTime.Now.ToString("yyyy-MM-dd");
		base.Closed += delegate
		{
			_instance = null;
		};
		Reload();
	}

	public static void Open()
	{
		//IL_002a: Unknown result type (might be due to invalid IL or missing references)
		//IL_002f: Unknown result type (might be due to invalid IL or missing references)
		if (_instance != null)
		{
			_instance.Activate();
			return;
		}
		ScheduleWindow scheduleWindow = (_instance = new ScheduleWindow());
		Rect workArea = SystemParameters.WorkArea;
		scheduleWindow.Left = workArea.Left + (workArea.Width - scheduleWindow.Width) / 2.0;
		scheduleWindow.Top = Math.Max(10.0, workArea.Top + (workArea.Height - scheduleWindow.Height) / 2.0);
		scheduleWindow.Show();
		// 文字跟着背后屏幕底色反色（先把窗口自己排除出捕获，再采样一次）
		InkTheme.ExcludeSelfFromCapture(scheduleWindow);
		InkTheme.Apply(scheduleWindow);
		scheduleWindow.Card.Effect = new DropShadowEffect
		{
			BlurRadius = 34.0,
			ShadowDepth = 0.0,
			Opacity = 0.28
		};
	}

	private void Reload()
	{
		List.Children.Clear();
		List<ScheduleItem> list = ScheduleService.Since(DateTime.Now);
		foreach (ScheduleItem item in list)
		{
			Grid grid = new Grid
			{
				Background = new SolidColorBrush(Color.FromArgb(42, byte.MaxValue, byte.MaxValue, byte.MaxValue)),
				Margin = new Thickness(0.0, 3.0, 0.0, 0.0),
				Cursor = Cursors.Hand
			};
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(24.0)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			TextBlock element = new TextBlock
			{
				Text = (item.Done ? "✓" : "○"),
				FontSize = 14.0,
				VerticalAlignment = VerticalAlignment.Center,
				Foreground = (item.Done
					? new SolidColorBrush(Color.FromRgb(47, 208, 111))
					: InkTheme.Res(this, InkTheme.KeyText, Color.FromRgb(29, 29, 31)))
			};
			TextBlock element2 = new TextBlock
			{
				Text = item.Date.Substring(5),
				FontSize = 11.0,
				VerticalAlignment = VerticalAlignment.Center,
				Foreground = InkTheme.Res(this, InkTheme.KeyFaint, Color.FromRgb(110, 110, 115))
			};
			TextBlock element3 = new TextBlock
			{
				Text = item.Title + (string.IsNullOrEmpty(item.Note) ? "" : ("  · " + item.Note)),
				FontSize = 12.5,
				VerticalAlignment = VerticalAlignment.Center,
				TextTrimming = TextTrimming.CharacterEllipsis,
				TextDecorations = (item.Done ? TextDecorations.Strikethrough : null),
				Foreground = InkTheme.Res(this, item.Done ? InkTheme.KeyFaint : InkTheme.KeyText, Color.FromRgb(29, 29, 31))
			};
			grid.Children.Add(element);
			grid.Children.Add(element2);
			grid.Children.Add(element3);
			Grid.SetColumn(element2, 1);
			Grid.SetColumn(element3, 2);
			string id = item.Id;
			grid.Tag = id;
			grid.MouseLeftButtonUp += delegate
			{
				Select(id);
			};
			grid.MouseEnter += delegate
			{
				grid.Background = new SolidColorBrush(Color.FromArgb(58, byte.MaxValue, byte.MaxValue, byte.MaxValue));
			};
			grid.MouseLeave += delegate
			{
				grid.Background = new SolidColorBrush(Color.FromArgb(42, byte.MaxValue, byte.MaxValue, byte.MaxValue));
			};
			List.Children.Add(grid);
		}
		if (list.Count == 0)
		{
			List.Children.Add(new TextBlock
			{
				Text = "暂无日程,在上方添加",
				FontSize = 12.0,
				Foreground = InkTheme.Res(this, InkTheme.KeyFaint, Color.FromRgb(110, 110, 115)),
				Margin = new Thickness(4.0, 10.0, 0.0, 0.0)
			});
		}
		TxtTip.Text = ((list.Count == 0) ? "暂无日程,在上方添加" : "选择一条后可操作");
	}

	private void Select(string id)
	{
		_selectedId = id;
		TxtTip.Text = "已选中,可完成/删除";
	}

	private void Add_Click(object sender, RoutedEventArgs e)
	{
		string text = InpDate.Text.Trim();
		string text2 = InpTitle.Text.Trim();
		if (text2.Length == 0 || text2 == "写点什么…")
		{
			TxtTip.Text = "先写内容再添加";
			return;
		}
		if (!DateTime.TryParse(text, out var _))
		{
			TxtTip.Text = "日期格式:2026-09-06";
			return;
		}
		ScheduleService.Add(new ScheduleItem
		{
			Date = text,
			Title = text2
		});
		InpTitle.Text = "写点什么…";
		Reload();
		PopupPageWindow.RefreshNow();
		TxtTip.Text = "已添加 ✓";
	}

	private void ToggleDone_Click(object sender, RoutedEventArgs e)
	{
		if (_selectedId == null)
		{
			TxtTip.Text = "先在下方选择一条日程";
			return;
		}
		ScheduleItem scheduleItem = ScheduleService.All().FirstOrDefault((ScheduleItem x) => x.Id == _selectedId);
		if (scheduleItem != null)
		{
			scheduleItem.Done = !scheduleItem.Done;
			ScheduleService.Update(scheduleItem);
			Reload();
		}
	}

	private void Delete_Click(object sender, RoutedEventArgs e)
	{
		if (_selectedId == null)
		{
			TxtTip.Text = "先在下方选择一条日程";
			return;
		}
		ScheduleService.Delete(_selectedId);
		_selectedId = null;
		Reload();
		TxtTip.Text = "已删除";
	}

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

	private void Close_Click(object sender, MouseButtonEventArgs e)
	{
		Retract();
	}

	private void Retract()
	{
		if (!_closing)
		{
			_closing = true;
			DoubleAnimation doubleAnimation = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(180L));
			doubleAnimation.Completed += delegate
			{
				Close();
			};
			BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		}
	}

	private void InpTitle_GotFocus(object sender, RoutedEventArgs e)
	{
		if (InpTitle.Text == "写点什么…")
		{
			InpTitle.Text = "";
		}
	}

	
	}
