using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class ResetCalendarWindow : Window
{
    private static ResetCalendarWindow? _instance;
    private bool _retracting;
    private static readonly Brush ActivePageBrush = new SolidColorBrush(Color.FromArgb(90, 110, 174, 238));
    private DateTime _month;
    private DateTime _selected;
    readonly Dictionary<string,DateTime> dates=new();
    private bool _showAntigravity=>AccountSource==AccountResetService.Antigravity;
    static readonly ResetCalendarSnapshot EmptyNews=new([],null);
    private ResetAnnouncement[]? _renderedNotices;
    private AccountResetSnapshot[]? _renderedAccounts;
    static readonly Dictionary<string,Comparison> pairs=new();
    AccountResetService AccountSource=AccountResetService.Codex;
    Comparison Pair=>pairs.TryGetValue(AccountSource.Id,out var p)?p:pairs[AccountSource.Id]=new();

    // Keep selection by account identity, not by changing row positions.
    sealed class Comparison {
        string? left,right,lastCurrent;
        public void Choose(int side,string key){
            if(side==0){if(right==key)right=left;left=key;}
            else{if(left==key)left=right;right=key;}
        }
        public AccountResetSnapshot[] Get(AccountResetService source){
            var all=PlanBook.List(source);
            if(!all.Any(a=>a.AccountKey==left))left=null;
            if(!all.Any(a=>a.AccountKey==right))right=null;
            if(source.CurrentKey is {} current && current!=lastCurrent){
                if(left!=current && right!=current)Choose(0,current);
                lastCurrent=current;
            }
            left??=all.FirstOrDefault(a=>a.AccountKey!=right)?.AccountKey;
            right??=all.FirstOrDefault(a=>a.AccountKey!=left)?.AccountKey;
            if(left==null){left=right;right=null;}
            return new[]{left,right}.Select(k=>all.FirstOrDefault(a=>a.AccountKey==k)).OfType<AccountResetSnapshot>().ToArray();
        }
    }

    private sealed record AccountTile(int Side, string Name, string Badge, bool CanChoose = false, bool IsCurrent = false,
        string Balance = "", string Expiry = "", string Quota = "", string Stamp = "", string Hint = "")
    {
        public bool Empty => Hint.Length > 0;
    }

    private static DateTime Today => ResetCalendarService.Beijing(DateTimeOffset.UtcNow).Date;
    private ResetCalendarSnapshot ActiveSnapshot =>
        !AccountSource.HasNews ? EmptyNews : _showAntigravity ? AntigravityResetService.Snapshot : ResetCalendarService.Snapshot;
    private AccountResetSnapshot[] ActiveAccounts => _renderedAccounts ?? [];

    private ResetCalendarWindow()
    {
        InitializeComponent();
        GlassDrag.Attach(this);
        GlassDrag.ClickAway(this,Retract);
        GlassDrag.FoldOnDeactivate(this,Retract);
        var clock=new DispatcherTimer{Interval=TimeSpan.FromSeconds(30)};
        clock.Tick+=(_,_)=>{_ = AccountSource.RefreshAsync();Render();};
        Loaded+=(_,_)=>clock.Start();
        _selected = Today;
        _month = FirstOfMonth(_selected);
        ResetCalendarService.Changed += Render;
        AntigravityResetService.Changed += Render;
        AccountResetService.Changed += Render;
        PlanBook.Changed+=Render;
        Closed += (_, _) =>
        {
            clock.Stop();
            ResetCalendarService.Changed -= Render;
            AntigravityResetService.Changed -= Render;
            AccountResetService.Changed -= Render;
            PlanBook.Changed-=Render;
            _instance = null;
        };
        ShowPage(antigravity: false);
    }

    internal static void Open(Window anchor)
    {
        if (_instance != null)
        {
            _instance.Activate();
            return;
        }

        ResetCalendarService.Start();
        AntigravityResetService.Start();
        AccountResetService.Start();
        var window = new ResetCalendarWindow();
        _instance = window;
        GlassDrag.FitPage(window,504,724,anchor);
        if (window.Height < 670) window.Days.Height = Math.Max(132, window.Height - 486);
        window.Show();
        GlassDrag.FitPage(window,504,724,anchor);
    }

    internal static void OpenNotice(bool antigravity, DateTime date)
    {
        Open(IslandWindow.Ensure());
        if (_instance is not { _retracting:false } win) return;
        if (!win.AccountSource.HasNews || win._showAntigravity != antigravity) win.ShowPage(antigravity);
        win.SelectDate(date);
    }

    internal static void OpenAccount(Window anchor,AccountResetService source,string key,DateTime? date=null){
        Open(anchor);
        if(_instance is not {_retracting:false} win)return;
        win.SwitchSource(source);
        win.Pair.Choose(0,key);
        win.Render();
        var next=win.ActiveAccounts.FirstOrDefault(a=>a.AccountKey==key)?.Windows
            .Where(w=>w.ResetsAt>DateTimeOffset.UtcNow).OrderBy(w=>w.ResetsAt).FirstOrDefault();
        win.SelectDate(date??(next!=null?ResetCalendarService.Beijing(next.ResetsAt).Date:Today));
    }

    private void Render()
    {
        var snapshot = ActiveSnapshot;
        var now = DateTimeOffset.UtcNow;
        var upcoming = snapshot.Notices.Where(item => item.IsUpcoming(now))
            .OrderBy(item => item.ExpectedAt ?? DateTimeOffset.MaxValue)
            .ThenByDescending(item => item.PublishedAt).ToArray();

        bool syncing = _showAntigravity ? AntigravityResetService.IsRefreshing : ResetCalendarService.IsRefreshing;
        bool syncError = _showAntigravity ? AntigravityResetService.HasSyncError : ResetCalendarService.HasSyncError;
        SyncButton.IsEnabled = !syncing && !AccountSource.IsRefreshing;
        var savedTime = snapshot.LastSynced is { } synced
            ? $"公告同步 {BeijingText(synced)}" : "暂无公告同步记录";
        SyncStatus.Text = syncing
            ? $"正在同步… · {savedTime}"
            : syncError ? $"{savedTime} · 来源可能延迟" : savedTime;
        SyncStatus.ToolTip = SyncStatus.Text;
        Upcoming.Text = upcoming.FirstOrDefault() is { } next
            ? $"待执行预告 · {TypeName(next.Type)} · {ExpectedText(next)}" +
              (upcoming.Length > 1 ? $" · 共 {upcoming.Length} 条" : "")
            : "下一次重置 · 暂无已收录的官方预告";
        Upcoming.ToolTip = upcoming.Length == 0 ? null
            : string.Join("\n", upcoming.Select(item => $"{ExpectedText(item)}  {item.Text}"));

        var accounts = Pair.Get(AccountSource);
        if(!AccountSource.HasNews){
            SyncButton.IsEnabled=!AccountSource.IsRefreshing && AccountSource!=AccountResetService.Custom;
            SyncStatus.Text=AccountSource==AccountResetService.Custom?"手动记录 · 北京时间":AccountSource.Title+" · 本机记录";
            SyncStatus.ToolTip=SyncStatus.Text;
            var first=accounts.SelectMany(a=>a.Windows).Where(w=>w.ResetsAt>now).OrderBy(w=>w.ResetsAt).FirstOrDefault();
            Upcoming.Text=first==null?"未提供下一次重置时间":$"下一次重置 · {PlanBook.Kind(first)} · {BeijingText(first.ResetsAt)}";
        }
        RenderAccountSummary(accounts, now);
        if (ReferenceEquals(_renderedNotices, snapshot.Notices) &&
            _renderedAccounts != null && accounts.SequenceEqual(_renderedAccounts)) return;

        bool firstPublicRender = _renderedNotices is null || _renderedNotices.Length == 0;
        bool todayHasUpdate = snapshot.Notices.Any(n => AppliesOn(n, Today));
        _renderedNotices = snapshot.Notices;
        _renderedAccounts = accounts;
        DateTime? savedDate = dates.TryGetValue(AccountSource.Id,out var d)?d:null;
        if (savedDate == null && todayHasUpdate)
        {
            _selected = Today;
            _month = FirstOfMonth(Today);
        }
        else if (savedDate == null && firstPublicRender)
        {
            var suggested = upcoming.FirstOrDefault() is { } nextNotice
                ? nextNotice.ExpectedDay ?? nextNotice.PublishedDay : default;
            if (suggested == default)
            {
                suggested = snapshot.Notices.Select(item => item.PublishedDay)
                    .FirstOrDefault(day => FirstOfMonth(day) == FirstOfMonth(Today));
            }
            _selected = suggested == default ? Today : suggested;
            _month = FirstOfMonth(_selected);
        }
        RenderMonth();
        RenderDay();
    }

    private static string Slot(int index) => index == 0 ? "A" : "B";

    private void RenderAccountSummary(AccountResetSnapshot[] accounts, DateTimeOffset now)
    {
        var service = AccountSource;
        AccountHeading.Text = $"账号对比 · 已记住 {PlanBook.List(service).Length} 个";
        AccountStatus.Text = service==AccountResetService.Custom?"手动记录":service.IsRefreshing ? "正在读取当前账号…" : service.Status;
        AccountStatus.ToolTip = service.Help+" 点击账号名可换一个账号对比。";
        AccountSlots.ItemsSource = Enumerable.Range(0, 2)
            .Select(i => Tile(i, accounts.ElementAtOrDefault(i), now)).ToArray();
    }

    private void ChooseAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AccountTile tile } button) return;
        var service = AccountSource;
        if(tile.Empty){ManagePlans(sender,e);return;}
        var pair = Pair;
        var list=PlanBook.List(service);
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        for (int i = 0; i < list.Length; i++)
        {
            var a=list[i];
            var status=PlanBook.State(service,a);
            var metric=PlanBook.Metric(a,DateTimeOffset.UtcNow);
            var option = new MenuItem
            {
                Header = $"{i + 1}. {PlanBook.Label(service,a)}   {status} · {metric} · {BeijingText(a.CheckedAt)}",
                IsChecked = ActiveAccounts.ElementAtOrDefault(tile.Side)?.AccountKey == a.AccountKey
            };
            option.Click += (_, _) => { pair.Choose(tile.Side, a.AccountKey); Render(); };
            menu.Items.Add(option);
        }
        GlassDrag.ShowChoices(button,menu,"选择账号",410);
    }

    private AccountTile Tile(int index, AccountResetSnapshot? a, DateTimeOffset now)
    {
        if(a==null)return new(index,$"{Slot(index)} · ＋ 新增账号","",true,
            Hint:"切换登录后点识别，或手动添加账号和重置时间。");
        bool choose=PlanBook.List(AccountSource).Length>1;
        bool current=a.AccountKey==AccountSource.CurrentKey;
        var name=$"{Slot(index)} · {PlanBook.Label(AccountSource,a)}"+(choose?"  ▾":"");
        var stamp=$"{(a.Manual?"记录":"同步")}于 {BeijingText(a.CheckedAt)}";
        var badge=PlanBook.State(AccountSource,a);
        var details=PlanBook.Details(a,now);
        if(AccountSource!=AccountResetService.Codex || a.Manual)
            return new(index,name,badge,choose,current,PlanBook.Metric(a,now),
                a.Windows.Length>1?$"共 {a.Windows.Length} 项":a.Plan??"",
                details.Length>0?details:("未提供周期 · "+AccountSource.Title),stamp);
        var balance=a.AvailableResets is {} n?$"重置卡 {n} 张":"重置卡 未知";
        var expiry=a.NextCardExpiry is {} due ? (due>now?$"{BeijingText(due)} 到期":"已过期 · 待刷新") : a.Plan??"";
        if(a.NextCardExpiry<=now)balance="上次 "+balance;
        return new(index,name,badge,choose,current,balance,expiry,details.Length>0?details:"未返回额度周期",stamp);
    }

    private void RenderMonth()
    {
        MonthLabel.Text = _month.ToString("yyyy 年 M 月");
        Days.Children.Clear();
        int offset = ((int)_month.DayOfWeek + 6) % 7;
        int count = DateTime.DaysInMonth(_month.Year, _month.Month);
        var buttonStyle = (Style)FindResource("MacButtonStyle");
        for (int index = 0; index < 42; index++)
        {
            int day = index - offset + 1;
            if (day < 1 || day > count)
            {
                Days.Children.Add(new Border());
                continue;
            }

            var date = _month.AddDays(day - 1);
            var notices = NoticesOn(date);
            var symbols = string.Concat(notices.Select(Symbol).Distinct());
            var slots = ActiveAccounts.Select((account, i) => HasRecordOn(account, date) ? Slot(i) : "");
            var letters = string.Concat(slots);
            if (letters.Length > 0) symbols += "◇" + letters;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock
            {
                Text = day.ToString(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = date == Today || date == _selected ? FontWeights.SemiBold : FontWeights.Normal
            });
            if (symbols.Length > 0)
            {
                content.Children.Add(new TextBlock
                {
                    Text = symbols, FontSize = 8, Margin = new Thickness(2, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var button = new Button
            {
                Style = buttonStyle, Content = content, Margin = new Thickness(2),
                Padding = new Thickness(0),
                ToolTip = notices.Length == 0 && letters.Length == 0 ? null
                    : $"{notices.Length} 条公开记录" + (letters.Length > 0 ? $"，账号 {letters} 有记录" : "")
            };
            AutomationProperties.SetName(button, $"{date:M月d日}，{button.ToolTip ?? "无记录"}");
            if (date == _selected)
                button.Background = new SolidColorBrush(Color.FromArgb(90, 110, 174, 238));
            else if (date == Today)
                button.BorderBrush = new SolidColorBrush(Color.FromArgb(180, 89, 156, 223));
            button.Click += (_, _) => SelectDate(date);
            Days.Children.Add(button);
        }
    }

    private void RenderDay()
    {
        DayLabel.Text = $"{_selected:M 月 d 日}  ·  北京时间";
        var notices = NoticesOn(_selected);
        var accounts = ActiveAccounts;
        bool compare = accounts.Length > 0 && (notices.Length > 0 ||
            accounts.Any(a => a.Events.Any(e => OnDay(e.At, _selected))));
        EvidenceNote.Visibility = DayComparison.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        DayComparison.Text = compare ? string.Join("　　 ", accounts.Select((account, i) =>
            $"{Slot(i)} · {DailyEvidence(account, _selected, notices)}")) : "";
        DayNotices.Children.Clear();
        foreach (var notice in notices)
        {
            var row = new StackPanel();
            var heading = Text($"{Symbol(notice)} {StageName(notice)} · {TypeName(notice.Type)}",
                12, InkTheme.KeyText);
            heading.FontWeight = FontWeights.SemiBold;
            row.Children.Add(heading);

            bool tracker = notice.Stage == ResetStage.Tracker;
            string timing = (tracker ? "记录的完成时间 " : "发布 ") + BeijingText(notice.PublishedAt);
            if (notice.Stage == ResetStage.Preview) timing += $" · {ExpectedText(notice)}";
            row.Children.Add(Text(timing, 11, InkTheme.KeyDim, top: 3));
            row.Children.Add(Text(notice.Text, 12, InkTheme.KeyText, top: 4));

            var source = Text("", 11, InkTheme.KeyText, top: 4);
            var link = new Hyperlink(new Run(tracker ? "查看第三方记录 ›" : "查看发布原文 ›"));
            link.SetResourceReference(TextElement.ForegroundProperty, InkTheme.KeyText);
            link.Click += (_, _) => App.OpenEdge(notice.SourceUrl);
            source.Inlines.Add(link);
            row.Children.Add(source);
            DayNotices.Children.Add(new Border
            {
                Background = InkTheme.Res(this, "PaneFill", Colors.Transparent),
                CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(10, 7, 10, 7), Child = row
            });
        }
        for (int i = 0; i < accounts.Length; i++)
        {
            var account = accounts[i];
            var prefix = $"◇ {Slot(i)} · {PlanBook.Label(AccountSource,account)} · ";
            foreach (var item in account.Events.Where(e => OnDay(e.At, _selected)))
            {
                var details = $"{BeijingText(item.At)} · {item.Detail}";
                if (item.ExpiresAt is { } expires) details += $" 兑换截止 {BeijingText(expires)}。";
                AddAccountCard(prefix + item.Title, details);
            }
            foreach (var window in account.Windows.Where(w => OnDay(w.ResetsAt, _selected)))
                AddAccountCard(prefix + PlanBook.Kind(window)+"额度",
                    $"{BeijingText(account.CheckedAt)} {(account.Manual?"手填":"同步")}时预计 {BeijingText(window.ResetsAt)} 刷新。");
            if (account.NextCardExpiry is { } due && OnDay(due, _selected))
                AddAccountCard(prefix + "重置卡到期",
                    $"{BeijingText(account.CheckedAt)} 同步时，最近一张重置卡的截止时间为 {BeijingText(due)}。");
        }
        if (DayNotices.Children.Count == 0)
        {
            DayNotices.Children.Add(Text("这一天暂无已收录的重置记录。", 12, InkTheme.KeyDim, top: 5));
        }
    }

    private void AddAccountCard(string title, string detail)
    {
        var row = new StackPanel();
        var heading = Text(title, 12, InkTheme.KeyText);
        heading.FontWeight = FontWeights.SemiBold;
        row.Children.Add(heading);
        row.Children.Add(Text(detail, 11, InkTheme.KeyDim, top: 4));
        DayNotices.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(46, 110, 174, 238)),
            CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(10, 7, 10, 7), Child = row
        });
    }

    private static bool OnDay(DateTimeOffset time, DateTime date) =>
        ResetCalendarService.Beijing(time).Date == date;

    private static bool HasRecordOn(AccountResetSnapshot account, DateTime date) =>
        account.Windows.Any(w => OnDay(w.ResetsAt, date)) || account.Events.Any(e => OnDay(e.At, date)) ||
        (account.NextCardExpiry is { } due && OnDay(due, date));

    private static string DailyEvidence(AccountResetSnapshot account, DateTime date, ResetAnnouncement[] notices)
    {
        // Report observations, not entitlement: even a confirmed global announcement is not a receipt.
        var events = account.Events.Where(e => OnDay(e.At, date)).ToArray();
        var changes = new List<string>();
        if (events.Any(e => e.Key.StartsWith("grant-", StringComparison.Ordinal))) changes.Add("收到重置卡");
        else if (events.Any(e => e.Key.StartsWith("count-", StringComparison.Ordinal))) changes.Add("卡数增加");
        if (events.Any(e => e.Title?.EndsWith("提前恢复", StringComparison.Ordinal) == true))
            changes.Add("额度提前恢复");
        if (events.Any(e => e.Key.StartsWith("drop-", StringComparison.Ordinal))) changes.Add("已用比例下降");
        if (changes.Count > 0) return string.Join("、", changes);
        if (events.Length > 0) return "仅见常规刷新";
        if (date > Today) return "等待同步";
        if (ResetCalendarService.Beijing(account.CheckedAt).Date < date) return "缓存早于当天";
        if (notices.Any(n => n.PublishedAt > account.CheckedAt)) return "同步早于公告";
        return "暂无个人到账记录";
    }

    private static bool AppliesOn(ResetAnnouncement item, DateTime date) =>
        item.PublishedDay == date || item.ExpectedDay == date ||
        (item.DateOnly && item.ExpectedDay is { } first && date > first &&
         item.WindowEnd is { } end && date <= ResetCalendarService.Beijing(end.AddTicks(-1)).Date);

    private ResetAnnouncement[] NoticesOn(DateTime date) =>
        ActiveSnapshot.Notices.Where(item => AppliesOn(item, date)).ToArray();

    private void SelectDate(DateTime date)
    {
        dates[AccountSource.Id]=date;
        _selected = date;
        _month = FirstOfMonth(date);
        DayScroll.ScrollToTop();
        RenderMonth();
        RenderDay();
    }

    void ManagePlans(object sender,RoutedEventArgs e){
        PlanWindow.Open(AccountSource);
        Retract();
    }
    void MoreAgents(object sender,RoutedEventArgs e){
        var menu=new ContextMenu();
        foreach(var s in AccountResetService.Providers){
            var option=new MenuItem{Header=$"{s.Title} · {PlanBook.List(s).Length} 个账号",IsChecked=s==AccountSource};
            option.Click+=(_,_)=>SwitchSource(s);menu.Items.Add(option);
        }
        GlassDrag.ShowChoices((Button)sender,menu,"重置日历 · 选择智能体",300);
    }
    private void ShowPage(bool antigravity)=>SwitchSource(antigravity?AccountResetService.Antigravity:AccountResetService.Codex);
    void SwitchSource(AccountResetService service){
        AccountSource=service;
        bool antigravity=_showAntigravity;
        _selected=dates.GetValueOrDefault(service.Id,Today);
        _month = FirstOfMonth(_selected);
        _renderedNotices = null;
        DayScroll.ScrollToTop();
        Title = CalendarTitle.Text = antigravity ? "反重力重置日历" : "Codex 重置日历";
        CodexUsage.Visibility = CodexSources.Visibility = antigravity ? Visibility.Collapsed : Visibility.Visible;
        AntigravitySources.Visibility = antigravity ? Visibility.Visible : Visibility.Collapsed;
        Legend.Text = (antigravity ? "● 重置公告　○ 重置预告" : "● 公告　◆ 储备　○ 预告　△ 第三方补录") + "　◇A / ◇B 账号记录";

        CodexPageButton.Content = antigravity ? "‹ Codex" : "Codex";
        AntigravityPageButton.Content = antigravity ? "反重力" : "反重力 ›";
        if (antigravity)
        {
            CodexPageButton.ClearValue(Control.BackgroundProperty);
            AntigravityPageButton.Background = ActivePageBrush;
        }
        else
        {
            AntigravityPageButton.ClearValue(Control.BackgroundProperty);
            CodexPageButton.Background = ActivePageBrush;
        }
        MorePage.ClearValue(Control.BackgroundProperty);
        if(!service.HasNews){
            Title=CalendarTitle.Text=service.Title+" 重置";
            Legend.Text="◇A / ◇B  本机账号的预计重置与个人记录";
            CodexUsage.Visibility=CodexSources.Visibility=AntigravitySources.Visibility=Visibility.Collapsed;
            CodexPageButton.ClearValue(Control.BackgroundProperty);MorePage.Background=ActivePageBrush;
        }
        Render();
    }

    private static TextBlock Text(string text, double fontSize, string ink, double top = 0)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = fontSize, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, top, 0, 0)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return block;
    }

    private static DateTime FirstOfMonth(DateTime date) => new(date.Year, date.Month, 1);
    private static string BeijingText(DateTimeOffset time) => ResetCalendarService.Beijing(time).ToString("MM-dd HH:mm");

    private static string Symbol(ResetAnnouncement notice) => notice.Stage == ResetStage.Preview
        ? "○" : notice.Stage == ResetStage.Tracker ? "△" : notice.Type == "banked" ? "◆" : "●";

    internal static string TypeName(string type) => type switch
    {
        "global" => "全局重置",
        "banked" => "储备重置",
        "global_and_banked" => "全局与储备重置",
        _ => "额度重置"
    };

    private static string StageName(ResetAnnouncement notice) => notice.Stage switch
    {
        ResetStage.Confirmed => "已确认",
        ResetStage.Tracker => "第三方补录",
        ResetStage.Preview when notice.ScheduleState == "fulfilled" => "预告 · 来源标记已完成",
        ResetStage.Preview when notice.ScheduleState == "elapsed" => "预告 · 未确认完成",
        ResetStage.Preview => "预告",
        _ => "公告"
    };

    internal static string ExpectedText(ResetAnnouncement notice)
    {
        if (notice.ExpectedAt is not { } time) return "时间待公布";
        if (notice.Deadline) return $"预计 {BeijingText(time)} 前";
        if (!notice.DateOnly) return $"预计 {BeijingText(time)}";
        var date = ResetCalendarService.Beijing(time);
        if (notice.WindowEnd is { } end && end > time)
        {
            var last = ResetCalendarService.Beijing(end.AddTicks(-1));
            if (last.Date != date.Date) return $"预计 {date:MM-dd} 至 {last:MM-dd}";
        }
        return $"预计 {date:MM-dd}，具体时间待公布";
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => SelectDate(_month.AddMonths(-1));
    private void Next_Click(object sender, RoutedEventArgs e) => SelectDate(_month.AddMonths(1));
    private void Today_Click(object sender, RoutedEventArgs e) => SelectDate(Today);
    private void Latest_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveSnapshot.Notices.FirstOrDefault() is { } latest)
            SelectDate(latest.PublishedDay);
    }
    private void CodexPage_Click(object sender, RoutedEventArgs e)
    {
        if (AccountSource!=AccountResetService.Codex) ShowPage(antigravity: false);
    }
    private void AntigravityPage_Click(object sender, RoutedEventArgs e)
    {
        if (!_showAntigravity) ShowPage(antigravity: true);
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var source = AccountSource;
        if(!source.HasNews){await source.Detect();return;}
        var notices = _showAntigravity ? AntigravityResetService.RefreshAsync() : ResetCalendarService.RefreshAsync(manual: true);
        var updated = await Task.WhenAll(notices, source.RefreshAsync(manual: true));
        if (source != AccountSource) return;
        if (!updated[0] && !SyncStatus.Text.EndsWith(" · 公告使用缓存"))
            SyncStatus.Text += " · 公告使用缓存";
    }
    private void AccountUsage_Click(object sender, RoutedEventArgs e) =>
        App.OpenEdge("https://chatgpt.com/codex/settings/usage");
    private void ArchiveSource_Click(object sender, RoutedEventArgs e) => App.OpenEdge("https://tibo.cc/guide/api");
    private void ScheduleSource_Click(object sender, RoutedEventArgs e) => App.OpenEdge("https://didcodexreset.com/api.html");
    private void NextResetSource_Click(object sender, RoutedEventArgs e) => App.OpenEdge("https://nextreset.net/developers/");
    private void AgyResetsSource_Click(object sender, RoutedEventArgs e) => App.OpenEdge("https://www.agyresets.com/");
    private void AntigravityUsage_Click(object sender, RoutedEventArgs e) =>
        App.OpenEdge("https://antigravity.google/docs/cli/commands/usage/");
    private void Retract()
    {
        if (_retracting || !IsVisible) return;
        _retracting = true;
        IsHitTestVisible = false;
        if (!SystemParameters.ClientAreaAnimation) { Close(); return; }
        var duration = TimeSpan.FromMilliseconds(180);
        if (Content is FrameworkElement card)
        {
            var scale = new ScaleTransform();
            card.RenderTransformOrigin = new Point(.5, .5);
            card.RenderTransform = scale;
            var shrink = new DoubleAnimation(1, .92, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        }
        var fade = new DoubleAnimation(Opacity, 0, duration);
        fade.Completed += (_, _) => { if (IsVisible) Close(); };
        BeginAnimation(OpacityProperty, fade);
    }
    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Retract(); }
    }
    private void Title_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
