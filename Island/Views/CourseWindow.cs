using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AI_Island.Native;
using AI_Island.Services;
using Microsoft.Win32;

namespace AI_Island.Views;

public partial class CourseWindow : Window
{
	private static CourseWindow? _instance;

	private DateTime _lastClick = DateTime.MinValue;

	private int _clickSeq;

	private bool _closing;

	private static readonly Color[] Accents = new Color[10]
	{
		Color.FromRgb(0, 122, byte.MaxValue),
		Color.FromRgb(byte.MaxValue, 149, 0),
		Color.FromRgb(52, 199, 89),
		Color.FromRgb(175, 82, 222),
		Color.FromRgb(byte.MaxValue, 45, 85),
		Color.FromRgb(0, 199, 190),
		Color.FromRgb(88, 86, 214),
		Color.FromRgb(byte.MaxValue, 59, 48),
		Color.FromRgb(142, 142, 147),
		Color.FromRgb(10, 132, byte.MaxValue)
	};









	private CourseWindow()
	{
		InitializeComponent();
		GlassDrag.Attach(this);
		base.Closed += delegate
		{
			_instance = null;
		};
		base.AllowDrop = true;
		base.Drop += delegate(object _, DragEventArgs e)
		{
			TryDrop(e);
		};
		AddHandler(Mouse.PreviewMouseDownEvent, (MouseButtonEventHandler)delegate(object _, MouseButtonEventArgs e)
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
		for (int num = 0; num <= 20; num++)
		{
			WeekBox.Items.Add((num == 0) ? "全部" : $"第{num}周");
		}
		WeekBox.SelectedIndex = 0;
	}

	public static void Open()
	{
		//IL_0035: Unknown result type (might be due to invalid IL or missing references)
		//IL_003a: Unknown result type (might be due to invalid IL or missing references)
		if (_instance != null)
		{
			_instance.Activate();
			_instance.Render();
			return;
		}
		CourseWindow courseWindow = (_instance = new CourseWindow());
		Rect workArea = SystemParameters.WorkArea;
		courseWindow.Left = workArea.Left + Math.Max(10.0, (workArea.Width - courseWindow.Width) / 2.0);
		courseWindow.Top = workArea.Top + Math.Max(10.0, (workArea.Height - courseWindow.Height) / 2.0);
		courseWindow.Show();
		// 文字跟着背后屏幕底色反色（先把窗口自己排除出捕获，再采样一次）
		InkTheme.ExcludeSelfFromCapture(courseWindow);
		InkTheme.Apply(courseWindow);
		courseWindow.AnimateIn();
		courseWindow.Render();
	}

	private void AnimateIn()
	{
		//IL_003c: Unknown result type (might be due to invalid IL or missing references)
		Card.RenderTransform = new ScaleTransform(0.88, 0.88);
		Card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
		DoubleAnimation animation = new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(260L))
		{
			EasingFunction = new CubicEase
			{
				EasingMode = EasingMode.EaseOut
			}
		};
		Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
		Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
		DoubleAnimation animation2 = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260L));
		Card.BeginAnimation(UIElement.OpacityProperty, animation2);
	}

	private void TryDrop(DragEventArgs e)
	{
		try
		{
			if (!e.Data.GetDataPresent(DataFormats.FileDrop) || !(e.Data.GetData(DataFormats.FileDrop) is string[] array))
			{
				return;
			}
			string[] array2 = array;
			foreach (string path in array2)
			{
				string text = System.IO.Path.GetExtension(path).ToLowerInvariant();
				if ((text == ".xls" || text == ".xlsx") ? true : false)
				{
					ImportFile(path);
					return;
				}
			}
			TxtNote.Text = "请拖入课表表格文件(.xls/.xlsx)";
		}
		catch
		{
		}
	}

	private void ImportFile(string path)
	{
		TimetableData timetableData = TimetableService.ReadFile(path);
		if (timetableData == null || timetableData.Courses.Count == 0)
		{
			TxtNote.Text = "导入失败:" + System.IO.Path.GetFileName(path) + "(无法识别为课表格式)";
			return;
		}
		TimetableService.Save(timetableData);
		WeekBox.SelectedIndex = 0;
		Render();
		TxtNote.Text = $"已导入 {timetableData.Courses.Count} 门课 · {timetableData.Student} {timetableData.Term} {timetableData.ClassName}";
	}

	private void Import_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			OpenFileDialog openFileDialog = new OpenFileDialog
			{
				Title = "选择课表文件",
				Filter = "课表表格|*.xls;*.xlsx|所有文件|*.*",
				InitialDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "xwechat_files")
			};
			if (openFileDialog.ShowDialog(this) == true)
			{
				ImportFile(openFileDialog.FileName);
			}
		}
		catch
		{
		}
	}

	private void Render()
	{
		TableGrid.Children.Clear();
		TableGrid.RowDefinitions.Clear();
		TableGrid.ColumnDefinitions.Clear();
		TimetableData timetableData = TimetableService.Load();
		if (timetableData.Courses.Count == 0)
		{
			TxtTerm.Text = "";
			TxtNote.Text = "还没有课表:点右上角「导入课表」选择课表文件(教务导出的 .xls/.xlsx),或直接把课表文件拖进这个窗口,会自动排版。之后换新课表同样操作。";
			return;
		}
		TxtTerm.Text = string.Join("  ", new string[3] { timetableData.Student, timetableData.Term, timetableData.ClassName }.Where((string text2) => text2.Length > 0));
		TxtNote.Text = (string.IsNullOrEmpty(timetableData.Note) ? "" : ("备注:" + timetableData.Note));
		int week = WeekBox.SelectedIndex;
		int dayOfWeek = (int)DateTime.Now.DayOfWeek;
		dayOfWeek = ((dayOfWeek == 0) ? 7 : dayOfWeek);
		int num = Math.Max(6, timetableData.SlotNames.Count);
		TableGrid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(64.0)
		});
		for (int num2 = 0; num2 < 7; num2++)
		{
			TableGrid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star),
				MinWidth = 118.0
			});
		}
		TableGrid.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		for (int num3 = 0; num3 < num; num3++)
		{
			TableGrid.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
		}
		for (int num4 = 0; num4 < 7; num4++)
		{
			bool flag = num4 + 1 == dayOfWeek;
			TextBlock element = new TextBlock
			{
				Text = TimetableService.DayNames[num4],
				FontSize = 13.0,
				FontWeight = (flag ? FontWeights.Bold : FontWeights.SemiBold),
				Foreground = (flag
					? new SolidColorBrush(Color.FromRgb(0, 122, byte.MaxValue))
					: InkTheme.Res(this, InkTheme.KeyText, Color.FromRgb(29, 29, 31))),
				HorizontalAlignment = HorizontalAlignment.Center,
				Margin = new Thickness(0.0, 4.0, 0.0, 6.0)
			};
			Grid.SetRow(element, 0);
			Grid.SetColumn(element, num4 + 1);
			TableGrid.Children.Add(element);
		}
		for (int s = 0; s < num; s++)
		{
			string text = ((s < timetableData.SlotNames.Count) ? timetableData.SlotNames[s] : $"第{s + 1}大节");
			TextBlock element2 = new TextBlock
			{
				Text = text,
				FontSize = 11.0,
				Foreground = InkTheme.Res(this, InkTheme.KeyFaint, Color.FromRgb(110, 110, 115)),
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				TextWrapping = TextWrapping.Wrap,
				MaxWidth = 60.0,
				Margin = new Thickness(0.0, 8.0, 0.0, 8.0)
			};
			Grid.SetRow(element2, s + 1);
			Grid.SetColumn(element2, 0);
			TableGrid.Children.Add(element2);
			int d;
			for (d = 0; d < 7; d++)
			{
				List<CourseItem> list = (from c in timetableData.Courses
					where c.Day == d && c.Slot == s
					where week == 0 || WeekMatch(c.Weeks, week)
					select c).ToList();
				StackPanel stackPanel = new StackPanel
				{
					Margin = new Thickness(3.0)
				};
				foreach (CourseItem item in list)
				{
					stackPanel.Children.Add(MakeCard(item));
				}
				if (list.Count == 0)
				{
					stackPanel.Children.Add(new Border
					{
						CornerRadius = new CornerRadius(8.0),
						Background = new SolidColorBrush(Color.FromArgb(20, byte.MaxValue, byte.MaxValue, byte.MaxValue)),
						MinHeight = 26.0
					});
				}
				Grid.SetRow(stackPanel, s + 1);
				Grid.SetColumn(stackPanel, d + 1);
				TableGrid.Children.Add(stackPanel);
			}
		}
	}

	private static bool WeekMatch(string weeksText, int week)
	{
		if (string.IsNullOrEmpty(weeksText))
		{
			return true;
		}
		MatchCollection matchCollection = Regex.Matches(weeksText, "\\d+(?:-\\d+)?");
		foreach (Match item in matchCollection)
		{
			string[] array = item.Value.Split('-');
			int result2;
			int result3;
			if (array.Length == 1)
			{
				if (int.TryParse(array[0], out var result) && result == week)
				{
					return true;
				}
			}
			else if (int.TryParse(array[0], out result2) && int.TryParse(array[1], out result3) && week >= result2 && week <= result3)
			{
				return true;
			}
		}
		return false;
	}

	private Border MakeCard(CourseItem c)
	{
		Color color = Accents[Math.Abs(c.Name.GetHashCode()) % Accents.Length];
		Border border = new Border
		{
			CornerRadius = new CornerRadius(9.0),
			Background = new SolidColorBrush(Color.FromArgb(48, byte.MaxValue, byte.MaxValue, byte.MaxValue)),
			Margin = new Thickness(0.0, 0.0, 0.0, 4.0),
			ToolTip = $"{c.Teacher}\n{c.Location} {c.Periods}\n{c.Weeks}"
		};
		Grid grid = new Grid();
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(3.0)
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1.0, GridUnitType.Star)
		});
		Rectangle element = new Rectangle
		{
			Width = 3.0,
			Fill = new SolidColorBrush(color),
			RadiusX = 1.5,
			RadiusY = 1.5
		};
		Grid.SetColumn(element, 0);
		grid.Children.Add(element);
		StackPanel stackPanel = new StackPanel
		{
			Margin = new Thickness(7.0, 6.0, 7.0, 6.0)
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = c.Name,
			FontSize = 12.5,
			FontWeight = FontWeights.SemiBold,
			Foreground = InkTheme.Res(this, InkTheme.KeyText, Color.FromRgb(29, 29, 31)),
			TextWrapping = TextWrapping.Wrap
		});
		stackPanel.Children.Add(new TextBlock
		{
			Text = c.Location,
			FontSize = 11.0,
			Foreground = InkTheme.Res(this, InkTheme.KeyFaint, Color.FromRgb(110, 110, 115)),
			TextWrapping = TextWrapping.Wrap,
			Margin = new Thickness(0.0, 2.0, 0.0, 0.0)
		});
		stackPanel.Children.Add(new TextBlock
		{
			Text = c.Weeks + " · " + c.Periods,
			FontSize = 10.5,
			Foreground = InkTheme.Res(this, InkTheme.KeyFaint, Color.FromRgb(142, 142, 147)),
			Margin = new Thickness(0.0, 1.0, 0.0, 0.0)
		});
		Grid.SetColumn(stackPanel, 1);
		grid.Children.Add(stackPanel);
		border.Child = grid;
		return border;
	}

	private void WeekBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (base.IsLoaded)
		{
			Render();
		}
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

	
	}
