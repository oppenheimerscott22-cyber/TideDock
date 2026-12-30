using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AI_Island.Native;
using AI_Island.Services;
using TideAccounts;

namespace AI_Island.Views;

public partial class PopupPageWindow : Window
{
	private static PopupPageWindow? _instance;

	private readonly DispatcherTimer _outside = new() { Interval = TimeSpan.FromMilliseconds(20) };
	private bool _pressed;
	private nint _anchorHwnd, _popupHwnd;
	private IslandWindow? anchor;
	private bool dragged;
	internal static void Reanchor(bool display=false)
	{
		if(_instance is not { _retracting:false } popup)return;
		if(display)popup.dragged=false;
		popup.Follow(null,EventArgs.Empty);
	}
	readonly BalanceOptions prefs=BalanceOptions.Load();
    private void Follow(object? sender,EventArgs e)
	{
		if(dragged || _retracting || anchor==null || _anchorHwnd==0 ||
		   !Win32.GetWindowRect(_anchorHwnd,out var owner))return;
		var screen=IslandScreen.Primary();
		int cx=anchor.MainCenter(owner,screen);
		Width=Math.Min(Math.Clamp(prefs.Width,380,600),Math.Max(1,screen.Width-12));
		Height=Math.Min(Math.Clamp(prefs.Height,600,1050),Math.Max(1,screen.Height-90));
		if(Card.Clip is not RectangleGeometry clip || clip.Rect.Width!=Width || clip.Rect.Height!=Height)
			Card.Clip=new RectangleGeometry(new Rect(0,0,Width,Height),22,22);
		var target=screen.Below(cx,owner.Top,owner.Bottom,Width,Height);
		Card.RenderTransformOrigin=new System.Windows.Point(
			Math.Clamp((cx-target.Left)/(screen.Scale*Width),.03,.97),target.Top<owner.Top?1:0);
		screen.Position(this,target);
	}

	private bool _retracting;
	private CancellationTokenSource? _search;
	private const string SearchHint = "输入城市、区县，或纬度,经度。例如：佛山南海区、23.03,113.12";

	public static bool IsOpen => _instance is { _retracting: false };

	public static void RefreshNow()
	{
		_instance?.RenderToday();
	}

	private PopupPageWindow()
	{
		InitializeComponent();
		GlassDrag.Attach(this,()=>dragged=true);
		SourceInitialized+=Follow;
		DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(()=>Follow(null,EventArgs.Empty),DispatcherPriority.Loaded);
		UpdateWxLinks();
		TxtDate.Text = DateTime.Now.ToString("M月d日 dddd");
		WeatherService.Changed += RenderWeather;
		RenderWeather();
		base.Closed += delegate
		{
            _moneyTimer.Stop();
            _plansTimer.Stop();
            AccountResetService.Changed-=PlansChanged;
            PlanBook.Changed-=PlansChanged;
			WeatherService.Changed -= RenderWeather;
			if(anchor!=null){
				anchor.LocationChanged-=Follow;anchor.SizeChanged-=Follow;anchor.Card.SizeChanged-=Follow;
				anchor=null;
			}
			_search?.Cancel();
			_outside.Stop();
			if (_instance == this) _instance = null;
			Dispatcher.InvokeAsync(MsgPopupWindow.Pump,DispatcherPriority.Background);
		};
	}

	public static void OpenBelow(IslandWindow island)
	{
		//IL_0056: Unknown result type (might be due to invalid IL or missing references)
		//IL_005b: Unknown result type (might be due to invalid IL or missing references)
		CloseSelf();
		MsgPopupWindow.YieldToUser();
		PopupPageWindow popupPageWindow = (_instance = new PopupPageWindow());
		LyricConductor.Surfaces();
		popupPageWindow.AdjustPosition.Click += (_,_) =>
		{
			popupPageWindow.Retract();
			island.AdjustPositionOnce();
		};
		popupPageWindow.anchor=island;
		popupPageWindow._anchorHwnd=new WindowInteropHelper(island).Handle;
		island.LocationChanged+=popupPageWindow.Follow;
		island.SizeChanged+=popupPageWindow.Follow;
		island.Card.SizeChanged+=popupPageWindow.Follow;
		popupPageWindow.Follow(null,EventArgs.Empty);
		popupPageWindow.Show();
		popupPageWindow.Follow(null,EventArgs.Empty);
		popupPageWindow.AnimateIn();
		popupPageWindow.LoadData();
        if(popupPageWindow.prefs.ShowPlans){
            AccountResetService.Changed+=popupPageWindow.PlansChanged;
            PlanBook.Changed+=popupPageWindow.PlansChanged;
            popupPageWindow._plansTimer.Tick+=(_,_)=>{AccountResetService.RefreshVisible();popupPageWindow.PlansChanged();};
            popupPageWindow._plansTimer.Start();
            AccountResetService.RefreshVisible();
        }
        popupPageWindow._moneyTimer.Tick+=(_,_)=>popupPageWindow.RefreshMoney();
        popupPageWindow._moneyTimer.Start();
		popupPageWindow._popupHwnd = new WindowInteropHelper(popupPageWindow).Handle;
		popupPageWindow._pressed = PointerDown();
		popupPageWindow._outside.Tick += popupPageWindow.CheckClickAway;
		popupPageWindow._outside.Start();
	}

	public static void CloseSelf()
	{
		_instance?.Retract();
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

	private void Retract()
	{
		if (!_retracting)
		{
			_retracting = true;
			IsHitTestVisible = false;
			_outside.Stop();
			DoubleAnimation animation = new DoubleAnimation(1.0, 0.92, TimeSpan.FromMilliseconds(180L))
			{
				EasingFunction = new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			DoubleAnimation doubleAnimation = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(180L));
			doubleAnimation.Completed += delegate
			{
				Close();
			};
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
			Card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
			Card.BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		}
	}

	// Hover opens without activating the window. Deactivated alone would miss
	// clicking an already-focused app. Only check mouse buttons while visible.
	[DllImport("user32.dll")] private static extern short GetAsyncKeyState(int button);
	[DllImport("user32.dll")] private static extern bool GetCursorPos(out Win32.POINT point);
	[DllImport("user32.dll")] private static extern nint WindowFromPoint(Win32.POINT point);
	[DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
	internal static bool PointerDown() => GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0 || GetAsyncKeyState(4)<0;
    [DllImport("user32.dll",EntryPoint="GetWindow")] static extern nint OwnerOf(nint h,uint flag);
    internal static bool OutsideBranch(nint owner){
        return GetCursorPos(out var pt) && TargetOutsideBranch(owner,WindowFromPoint(pt));
    }
    internal static bool TargetOutsideBranch(nint owner,nint target){
        if(owner==0 || target==0)return false;
        // A WPF picker can be its own GA_ROOTOWNER even when GW_OWNER is the panel.
        // Start at the containing HWND, then follow the actual ownership chain.
        var h=GetAncestor(target,2);
        if(h==0)return false;
        for(int i=0;h!=0 && i<32;i++,h=OwnerOf(h,4))
            if(h==owner)return false;
        return true;
    }
	private void CheckClickAway(object? sender, EventArgs args)
	{
		bool previous = _pressed;
		_pressed = PointerDown();
		if (previous || !_pressed || _retracting || IsMouseCaptureWithin || !GetCursorPos(out var pt)) return;
		nint target = WindowFromPoint(pt);
		if (TargetOutsideBranch(_popupHwnd,target) &&
		    (_anchorHwnd==0 || TargetOutsideBranch(_anchorHwnd,target))) Retract();
	}

	private void RenderWeather()
	{
		WeatherCard.Visibility=SuiteLink.Weather?Visibility.Visible:Visibility.Collapsed;
        if(!SuiteLink.Weather){LocateRow.Visibility=Visibility.Collapsed;return;}
        var weather = WeatherService.Current;
		var error = WeatherService.Error;
		bool loading = WeatherService.Refreshing;
		BtnRefreshWeather.IsEnabled = !loading;
		BtnRefreshWeather.Content = loading ? "更新中…" : "↻ 刷新";
		BtnRefreshWeather.ToolTip = WeatherService.Automatic ? "重新定位并更新天气" : "更新固定地区的天气";
		TxtWeather.Text = weather?.Position.Place.Name ??
			(WeatherService.Automatic ? (loading ? "正在定位…" : "自动定位") : WeatherService.SavedName);
		TxtTemperature.Text = weather == null ? "—" : $"{weather.Temperature:0.#}°C";
		TxtWeatherIcon.Text = weather?.Icon ?? "🌡️";
		TxtSky.Text = weather?.Sky ?? "";
		TxtWeatherDetails.Text = weather?.Details ?? (error ?? "正在获取天气…");
		WeatherCard.ToolTip = weather?.Explanation;
		string mode = weather != null && WeatherService.Automatic ? $"自动 · {weather.Position.Source}" : WeatherService.Mode;
		if (weather == null) TxtWeatherSource.Text = $"{mode} · 可在下方切换地区";
		else
		{
			string status = error == null ? mode : "更新失败 · 上次";
			string distance = weather.Observed && weather.Position.Source != "IP 估算"
				? $" {weather.Position.Km:0.#} km" : "";
			TxtWeatherSource.Text = $"{status}　{weather.Source}{distance} · {weather.Time.LocalDateTime:HH:mm}";
		}
	}

	internal static void SyncOptions(){
        if(_instance is {} popup){popup.RenderWeather();popup.LoadData();}
    }

    readonly DispatcherTimer _moneyTimer=new(){Interval=TimeSpan.FromMinutes(2)};
    internal static void UpdateBalances()=>_instance?.RefreshMoney();
    void RefreshMoney(){
        ExtraBalances.Children.Clear();
        if(!SuiteLink.Balances){PlansChanged();return;}
        foreach(var key in Vault.Catalog.Keys.OrderBy(k=>prefs.For(k).Order)){
            if(!prefs.For(key).Visible)continue;
            var meta=Vault.Catalog[key];
            double? amount;double day,week,month;
            string status;
            if(key=="DeepSeek"){
                (amount,day,week,month)=BalanceLedgerService.Summary();
                status=BalanceLedgerService.Status;
            }else if(key=="Aliyun"){
                (amount,day,week,month)=QwenBalanceService.Summary();
                status=QwenBalanceService.Status;
            }else{
                var e=Vault.Safe(key);
                if(e?.Ready!=true)continue;
                var line=BalanceFeed.Get(key,e.Book);
                amount=line?.Value;day=line?.Today??0;week=line?.Week??0;month=line?.Month??0;
                status=line==null?"等待查询或验证凭据":"最近记录 "+DateTimeOffset.FromUnixTimeSeconds(line.Time).LocalDateTime.ToString("MM-dd HH:mm");
                if(Vault.Manual(key))amount=Vault.Verify(key,e);
            }
            if(amount==null&&Vault.Safe(key)?.Ready!=true)continue;
            var row=new StackPanel();
            TextBlock Line(string value,double size,string ink){
                var t=new TextBlock{Text=value,FontSize=size,TextTrimming=TextTrimming.CharacterEllipsis};
                t.SetResourceReference(TextBlock.ForegroundProperty,ink);
                return t;
            }
            var head=new Grid();
            var title=Line(meta.title+" 账本",12,"InkFaint");
            title.Margin=new Thickness(0,0,96,0);
            var link=Line("⚡ 快速充值 ›",13,"InkAccent");
            link.HorizontalAlignment=HorizontalAlignment.Right;link.Cursor=Cursors.Hand;
            link.MouseLeftButtonUp+=(_,args)=>{args.Handled=true;Retract();App.OpenEdge(meta.link);};
            head.Children.Add(title);head.Children.Add(link);row.Children.Add(head);
            var number=Line(amount.HasValue?"余额 "+Vault.Display(key,amount.Value):"余额 —",17,"InkText");
            number.FontWeight=FontWeights.SemiBold;number.ToolTip=status;row.Children.Add(number);
            string unit=meta.unit=="积分"?"":meta.unit;
            string details=Vault.Manual(key)?"手动记录 · 请在账户管理中心更新":
                amount==null?status:$"今日 {unit}{day:0.####} · 7天 {unit}{week:0.####} · 30天 {unit}{month:0.####}";
            if(!Vault.Manual(key)&&amount.HasValue){
                var cap=prefs.For(key).Budget;
                string budget=cap>0?"预算余 "+Vault.Display(key,Math.Max(0,cap-day)):"";
                string forecast=amount<=0?"余额已耗尽":week>0?$"按近7天约可用 {7*amount/ week:0.#} 天":"";
                string extra=string.Join(" · ",new[]{budget,forecast}.Where(x=>x.Length>0));
                if(extra.Length>0){
                    var tag=Line(extra,11,"InkDim");
                    tag.HorizontalAlignment=HorizontalAlignment.Right;tag.VerticalAlignment=VerticalAlignment.Center;
                    tag.MaxWidth=160;tag.ToolTip=extra;number.Margin=new Thickness(0,0,165,0);
                    row.Children.Remove(number);var lineGrid=new Grid();lineGrid.Children.Add(number);lineGrid.Children.Add(tag);row.Children.Add(lineGrid);
                }
            }
            var detail=Line(details,13,"InkDim");detail.ToolTip=details;row.Children.Add(detail);
            var card=new Border{CornerRadius=new CornerRadius(14),Height=90,Margin=new Thickness(0,8,0,0),Padding=new Thickness(14,9,14,9),BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromArgb(48,255,255,255)),Child=row};
            card.SetResourceReference(Border.BackgroundProperty,"PaneFill");ExtraBalances.Children.Add(card);
        }
        PlansChanged();
    }
    private void LoadData(){
        RefreshMoney();
        RenderToday();
    }

    private void RenderToday()
	{
		TodayList.Children.Clear();
		List<ScheduleItem> list = ScheduleService.Today();
		int num = 0;
		foreach (ScheduleItem item in list)
		{
			if (num >= 5)
			{
				break;
			}
			num++;
			Grid grid = new Grid();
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
				Text = (item.Done ? "✓" : "·"),
				FontSize = 14.0,
				Foreground = (item.Done ? InkTheme.Res(this, "InkPositive", Color.FromRgb(47, 208, 111)) : InkTheme.Res(this, InkTheme.KeyText, Color.FromRgb(29, 29, 31)))
			};
			TextBlock element2 = new TextBlock
			{
				Text = item.Title,
				FontSize = 12.5,
				Foreground = InkTheme.Res(this, item.Done ? InkTheme.KeyFaint : InkTheme.KeyText, Color.FromRgb(29, 29, 31)),
				Margin = new Thickness(6.0, 0.0, 0.0, 0.0),
				TextTrimming = TextTrimming.CharacterEllipsis,
				TextDecorations = (item.Done ? TextDecorations.Strikethrough : null)
			};
			grid.Children.Add(element);
			grid.Children.Add(element2);
			TodayList.Children.Add(grid);
		}
		if (list.Count == 0)
		{
			TodayList.Children.Add(new TextBlock
			{
				Text = "今天没有日程",
				FontSize = 12.0,
				Foreground = InkTheme.Res(this, InkTheme.KeyFaint, Color.FromRgb(110, 110, 115))
			});
		}
	}

	private void Locate_Click(object sender, RoutedEventArgs e)
	{
		if (LocateRow.Visibility == Visibility.Visible) { CloseLocationEditor(); return; }
		MainContent.Visibility = Visibility.Collapsed;
		LocateRow.Visibility = Visibility.Visible;
		BtnLocate.Content = "‹ 返回";
		var saved = WeatherService.SavedName;
		BtnLast.IsEnabled = !string.IsNullOrWhiteSpace(saved);
		LastPlaceText.Text = BtnLast.IsEnabled ? "上次：" + saved : "暂无固定地区";
		BtnLast.ToolTip = WeatherService.LastManual?.FullName ?? saved;
		TxtSearchHint.Text = SearchHint;
		InpCity.Focus();
	}

	private void CloseLocationEditor()
	{
		_search?.Cancel();
		_search = null;
		InpCity.Clear();
		LocationResults.ItemsSource = null;
		BtnLocate.Content = "切换地区 ›";
		MainContent.Visibility = Visibility.Visible;
		LocateRow.Visibility = Visibility.Collapsed;
	}

	private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key != Key.Escape) return;
		e.Handled = true;
		if (LocateRow.Visibility == Visibility.Visible) CloseLocationEditor();
		else Retract();
	}

	private async void InpCity_KeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key != Key.Enter) return;
		e.Handled = true;
		await SearchAsync();
	}

	private void InpCity_TextChanged(object sender, TextChangedEventArgs e)
	{
		_search?.Cancel();
		_search = null;
		BtnSearch.IsEnabled = true;
		LocationResults.ItemsSource = null;
		TxtSearchHint.Text = SearchHint;
	}

	private void LocationResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		BtnApplyPlace.IsEnabled = LocationResults.SelectedItem is WeatherPlace;
	}

	private void LocationResults_KeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key != Key.Enter) return;
		e.Handled = true;
		ApplyPlace_Click(sender, e);
	}

	private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

	private async Task SearchAsync()
	{
		string text = InpCity.Text.Trim();
		if (text.Length == 0) { TxtSearchHint.Text = SearchHint; InpCity.Focus(); return; }
		if (_search != null) return;
		using var search = new CancellationTokenSource();
		_search = search;
		BtnSearch.IsEnabled = false;
		TxtSearchHint.Text = "正在查找地区…";
		LocationResults.ItemsSource = null;
		try
		{
			var places = await Task.Run(() => WeatherPlaces.SearchAsync(text, search.Token));
			if (_search != search) return;
			LocationResults.ItemsSource = places;
			TxtSearchHint.Text = places.Length switch
			{
				0 => "没有找到地区，请补充省市名，或输入纬度,经度。",
				1 => "请核对位置，再点「固定所选地区」。",
				_ => $"找到 {places.Length} 个结果，请选择对应的省市和区县。"
			};
			if (places.Length == 1) LocationResults.SelectedIndex = 0;
		}
		catch (OperationCanceledException) when (search.IsCancellationRequested) { }
		catch (Exception)
		{
			if (_search == search) TxtSearchHint.Text = "地区查询暂不可用，请重试或直接输入纬度,经度。";
		}
		finally
		{
			if (_search == search) { _search = null; BtnSearch.IsEnabled = true; }
		}
	}

	private void SelectPlace(WeatherPlace? place)
	{
		if (!WeatherService.Select(place)) { TxtSearchHint.Text = "设置保存失败，原地区保持不变。"; return; }
		CloseLocationEditor();
	}

	private void ApplyPlace_Click(object sender, RoutedEventArgs e)
	{
		if (LocationResults.SelectedItem is WeatherPlace place) SelectPlace(place);
	}

	private void AutoLocate_Click(object sender, RoutedEventArgs e) => SelectPlace(null);

	private async void LastPlace_Click(object sender, RoutedEventArgs e)
	{
		if (WeatherService.LastManual is { } place) SelectPlace(place);
		else
		{
			InpCity.Text = WeatherService.SavedName ?? "";
			await SearchAsync();
		}
	}

	private async void RefreshWeather_Click(object sender, RoutedEventArgs e)
	{
		await WeatherService.RefreshAsync();
	}

	private void LocateCancel_Click(object sender, RoutedEventArgs e) => CloseLocationEditor();
	private async void OpenQQ_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled=true;
        if(!OpenQQLink.IsEnabled)return;
        OpenQQLink.IsEnabled=false;
        try{
            if(await Task.Run(ImMonitorService.OpenQQ)){if(IsVisible&&!_retracting)Retract();}
            else OpenQQLink.Text="未找到 QQ";
        }finally{OpenQQLink.IsEnabled=true;}
    }
    private void RefreshWxAction(object sender, MouseEventArgs e)
	{
		UpdateWxLinks();
	}
	private void UpdateWxLinks()
    {
        var action = ImMonitorService.WeixinAction();
        RestoreWxLink.Text = action.Caption;
        CloseWxLink.Visibility = action.Hwnd != 0 && Win32.IsWindowVisible(action.Hwnd)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CloseWx_Click(object sender, RoutedEventArgs e)
    {
        e.Handled=true;
        var action=ImMonitorService.WeixinAction();
        if (!ImMonitorService.CloseWeixinWindow(action.Hwnd)) { UpdateWxLinks(); return; }
        CloseWxLink.IsEnabled=false;
        try { await Task.Delay(400); if(IsVisible && !_retracting)UpdateWxLinks(); }
        finally { CloseWxLink.IsEnabled=true; }
    }
    private async void RestoreWx_Click(object sender, MouseButtonEventArgs e)
	{
		e.Handled = true;
		var action = ImMonitorService.WeixinAction();
		bool minimize = action.Minimize;
		// Use the live window state even if the caption changed during hover.
		if (!ImMonitorService.ShowWeixin(action.Hwnd,minimize)) {
			RestoreWxLink.Text = "请从任务栏操作微信";
			return;
		}
		RestoreWxLink.IsHitTestVisible = false;
		await Task.Delay(350);
		RestoreWxLink.IsHitTestVisible = true;
		if (!IsVisible || _retracting) return;
		var after = ImMonitorService.WeixinAction();
		if (action.Hwnd != 0 && after.Hwnd == action.Hwnd && after.Caption == action.Caption)
			RestoreWxLink.Text = "请从任务栏操作微信";
		else if (minimize) UpdateWxLinks();
		else Retract();
	}

	private void EdgeWeather_Click(object sender, MouseButtonEventArgs e)
	{
		var place = WeatherService.Current?.Position.Place;
		string region = place == null || place.Name is "自选位置" or "当前位置" ? "" :
			WeatherService.Automatic ? place.Name : place.FullName.Replace(" · ", "");
		Retract();
		App.OpenEdge("https://cn.bing.com/search?q=" + Uri.EscapeDataString(region + "今日天气") + "&mkt=zh-CN");
	}

	private void QwenRecharge_Click(object sender, MouseButtonEventArgs e){e.Handled=true;Retract();App.OpenEdge(Vault.Catalog["Aliyun"].link);}

	private void BtnRecharge_Click(object sender, MouseButtonEventArgs e)
	{
		Retract();
		App.OpenEdge("https://platform.deepseek.com/top_up");
	}

	private void BtnCourse_Click(object sender, RoutedEventArgs e)
	{
		Retract();
		CourseWindow.Open();
	}

	private void Link_Click(object sender,RoutedEventArgs e){var host=anchor;Retract();host?.OpenLink();}
	private void BtnPerf_Click(object sender, RoutedEventArgs e)
	{
		Retract();
		PerfPanelWindow.Open();
	}

	private void Token_Click(object sender, RoutedEventArgs e)
	{
		Retract();
		TokenWindow.Open();
	}

	private void BtnResetCalendar_Click(object sender, RoutedEventArgs e)
	{
		ResetCalendarWindow.Open(this);
		Retract();
	}

	private void ScheduleMore_Click(object sender, MouseButtonEventArgs e)
	{
		Retract();
		ScheduleWindow.Open();
	}

	
	}
