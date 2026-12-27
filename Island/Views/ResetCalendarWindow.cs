using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class ResetCalendarWindow : Window
{
    private static ResetCalendarWindow? _instance;
    private static readonly Brush ActivePageBrush = new SolidColorBrush(Color.FromArgb(90, 110, 174, 238));
    private DateTime _month;
    private DateTime _selected;
    private DateTime? _codexDate;
    private DateTime? _antigravityDate;
    private bool _showAntigravity;
    private ResetAnnouncement[]? _renderedNotices;
    private AccountResetSnapshot[]? _renderedAccounts;
    private static readonly Comparison CodexPair = new();
    private static readonly Comparison AntigravityPair = new();
    private Comparison Pair => _showAntigravity ? AntigravityPair : CodexPair;
    private AccountResetService AccountSource =>
        _showAntigravity ? AccountResetService.Antigravity : AccountResetService.Codex;

    // Cache order is stable and append-only. A manual pair stays put on routine refreshes.
    private sealed class Comparison
    {
        private readonly int[] _indices = [0, 1];
        private int _lastCurrent = -1;
        public void Choose(int side, int index)
        {
            if (_indices[1 - side] == index) _indices[1 - side] = _indices[side];
            _indices[side] = index;
        }

        public AccountResetSnapshot[] Get(AccountResetService source)
        {
            var all = source.Accounts;
            if (_indices.Any(i => i >= all.Length)) { _indices[0] = 0; _indices[1] = 1; }
            int current = Array.FindIndex(all, a => a.AccountKey == source.CurrentKey);
            if (current >= 0 && current != _lastCurrent)
            {
                if (!_indices.Contains(current))
                    Choose(all[_indices[0]].CheckedAt <= all[_indices[1]].CheckedAt ? 0 : 1, current);
                _lastCurrent = current;
            }
            return _indices.Where(i => i < all.Length).Select(i => all[i]).ToArray();
        }
    }

    private sealed record AccountTile(int Side, string Name, string Badge, bool CanChoose = false, bool IsCurrent = false,
        string Balance = "", string Expiry = "", string Quota = "", string Stamp = "", string Hint = "")
    {
        public bool Empty => Hint.Length > 0;
    }

    private static DateTime Today => ResetCalendarService.Beijing(DateTimeOffset.UtcNow).Date;
    private ResetCalendarSnapshot ActiveSnapshot =>
        _showAntigravity ? AntigravityResetService.Snapshot : ResetCalendarService.Snapshot;
    private AccountResetSnapshot[] ActiveAccounts => _renderedAccounts ?? [];

    private ResetCalendarWindow()
    {
        InitializeComponent();
        GlassDrag.Attach(this);
        _selected = Today;
        _month = FirstOfMonth(_selected);
        ResetCalendarService.Changed += Render;
        AntigravityResetService.Changed += Render;
        AccountResetService.Changed += Render;
        Closed += (_, _) =>
        {
            ResetCalendarService.Changed -= Render;
            AntigravityResetService.Changed -= Render;
            AccountResetService.Changed -= Render;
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
        var area = SystemParameters.WorkArea;
        window.Width = Math.Min(window.Width, area.Width);
        window.Height = Math.Min(window.Height, area.Height);
        if (window.Height < 670) window.Days.Height = Math.Max(132, window.Height - 486);
        window.Left = Math.Clamp(anchor.Left + (anchor.Width - window.Width) / 2, area.Left, area.Right - window.Width);
        window.Top = Math.Clamp(anchor.Top, area.Top, area.Bottom - window.Height);
        window.Show();
        InkTheme.ExcludeSelfFromCapture(window);
        InkTheme.Apply(window);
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
        RenderAccountSummary(accounts, now);
        if (ReferenceEquals(_renderedNotices, snapshot.Notices) &&
            _renderedAccounts != null && accounts.SequenceEqual(_renderedAccounts)) return;

        bool firstPublicRender = _renderedNotices is null || _renderedNotices.Length == 0;
        _renderedNotices = snapshot.Notices;
        _renderedAccounts = accounts;
        var savedDate = _showAntigravity ? _antigravityDate : _codexDate;
        if (savedDate == null && firstPublicRender)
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
        AccountHeading.Text = $"账号对比 · 已记住 {service.Accounts.Length} 个";
        AccountStatus.Text = service.IsRefreshing ? "正在读取当前账号…" : service.Status;
        AccountStatus.ToolTip = "当前账号每 3 分钟同步。点击卡片上的账号名可换一个缓存对比。";
        AccountSlots.ItemsSource = Enumerable.Range(0, 2)
            .Select(i => Tile(i, accounts.ElementAtOrDefault(i), now)).ToArray();
    }

    private void ChooseAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AccountTile tile } button) return;
        var service = AccountSource;
        var pair = Pair;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        for (int i = 0; i < service.Accounts.Length; i++)
        {
            int pick = i;
            var a = service.Accounts[i];
            string status = a.AccountKey == service.CurrentKey ? "当前" : "缓存";
            var metric = _showAntigravity ? RemainingQuota(a.Windows.FirstOrDefault())
                : a.AvailableResets is { } count ? $"重置卡 {count} 张" : "重置卡未知";
            var option = new MenuItem
            {
                Header = $"{i + 1}. {a.MaskedName ?? "旧版缓存"}   {status} · {metric} · {BeijingText(a.CheckedAt)}",
                IsChecked = ActiveAccounts.ElementAtOrDefault(tile.Side)?.AccountKey == a.AccountKey
            };
            option.Click += (_, _) => { pair.Choose(tile.Side, pick); Render(); };
            menu.Items.Add(option);
        }
        GlassDrag.ShowChoices(button,menu,"选择账号",410);
    }

    private static string RemainingQuota(AccountQuotaWindow? w) => w?.UsedPercent is { } used
        ? $"剩余 {100 - used:0.#}%" : w?.Remaining ?? "余量未知";

    private AccountTile Tile(int index, AccountResetSnapshot? account, DateTimeOffset now)
    {
        var sourceName = _showAntigravity ? "反重力 CLI" : "Codex";
        if (account == null)
            return new(index, $"{Slot(index)} · 待添加", "", Hint: index == 0
                ? $"登录 {sourceName} 后点「刷新」，保存第一个账号。"
                : $"在 {sourceName} 切到另一个账号，再点下方「刷新」即可并排查看。");

        bool current = account.AccountKey == AccountSource.CurrentKey;
        bool choose = AccountSource.Accounts.Length > 1;
        var label = account.MaskedName ?? "旧版缓存";
        if (AccountSource.Accounts.Count(a => a.MaskedName == account.MaskedName) > 1)
            label += $" #{Array.IndexOf(AccountSource.Accounts, account) + 1}";
        string name = $"{Slot(index)} · {label}" + (choose ? "  ▾" : "");
        var stamp = $"同步于 {BeijingText(account.CheckedAt)}";
        var badge = current ? "当前" : "缓存";
        if (_showAntigravity)
        {
            var first = account.Windows.FirstOrDefault();
            var quotas = account.Windows.Select(w =>
                $"{w.Group} · {w.Name}" + (account.Windows.Length > 1 ? $" · {RemainingQuota(w)}" : "") + "\n" +
                (w.ResetsAt > now ? $"{BeijingText(w.ResetsAt)} 重置" : "周期已过，待刷新"));
            return new(index, name, badge, choose, current, RemainingQuota(first),
                account.Windows.Length > 1 ? $"共 {account.Windows.Length} 项 · 悬停查看" : "反重力 CLI",
                string.Join("\n", quotas), stamp);
        }
        var balance = account.AvailableResets is { } count ? $"重置卡 {count} 张" : "重置卡 未知";
        string expiry = "";
        if (account.NextCardExpiry is { } due)
        {
            if (due > now) expiry = $"{BeijingText(due)} 到期";
            else
            {
                balance = $"上次 {account.AvailableResets} 张";
                expiry = "有卡已到期 · 待刷新";
            }
        }
        var lines = account.Windows.Select(window =>
        {
            var used = window.UsedPercent is { } percent ? $"已用 {percent:0.#}%" : "额度";
            var when = window.ResetsAt <= now ? "周期已过，待刷新" : $"{BeijingText(window.ResetsAt)} 重置";
            return $"{window.Name} {used} · {when}";
        });
        return new(index, name, badge, choose, current, balance, expiry,
            string.Join("\n", lines.DefaultIfEmpty("未返回额度周期")), stamp);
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
                    : $"{notices.Length} 条公开公告" + (letters.Length > 0 ? $"，账号 {letters} 有记录" : "")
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
        for (int i = 0; i < accounts.Length; i++)
        {
            var account = accounts[i];
            var prefix = $"◇ 账号 {Slot(i)} · ";
            foreach (var item in account.Events.Where(e => OnDay(e.At, _selected)))
            {
                var details = $"{BeijingText(item.At)} · {item.Detail}";
                if (item.ExpiresAt is { } expires) details += $" 兑换截止 {BeijingText(expires)}。";
                AddAccountCard(prefix + item.Title, details);
            }
            foreach (var window in account.Windows.Where(w => OnDay(w.ResetsAt, _selected)))
                AddAccountCard(prefix + $"{window.Group} {window.Name}额度".TrimStart(),
                    $"{BeijingText(account.CheckedAt)} 同步时预计 {BeijingText(window.ResetsAt)} 常规刷新。");
            if (account.NextCardExpiry is { } due && OnDay(due, _selected))
                AddAccountCard(prefix + "重置卡到期",
                    $"{BeijingText(account.CheckedAt)} 同步时，最近一张重置卡的截止时间为 {BeijingText(due)}。");
        }
        foreach (var notice in notices)
        {
            var row = new StackPanel();
            var heading = Text($"{Symbol(notice)} {StageName(notice)} · {TypeName(notice.Type)}",
                12, InkTheme.KeyText);
            heading.FontWeight = FontWeights.SemiBold;
            row.Children.Add(heading);

            string timing = $"发布 {BeijingText(notice.PublishedAt)}";
            if (notice.Stage == ResetStage.Preview) timing += $" · {ExpectedText(notice)}";
            row.Children.Add(Text(timing, 11, InkTheme.KeyDim, top: 3));
            row.Children.Add(Text(notice.Text, 12, InkTheme.KeyText, top: 4));

            var source = Text("", 11, InkTheme.KeyText, top: 4);
            var link = new Hyperlink(new Run("查看发布原文 ›"));
            link.SetResourceReference(TextElement.ForegroundProperty, InkTheme.KeyText);
            link.Click += (_, _) => App.OpenEdge(notice.SourceUrl);
            source.Inlines.Add(link);
            row.Children.Add(source);
            DayNotices.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
                CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(10, 7, 10, 7), Child = row
            });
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
        if (changes.Count > 0) return string.Join("、", changes);
        if (events.Length > 0) return "仅见常规刷新";
        if (date > Today) return "等待同步";
        if (ResetCalendarService.Beijing(account.CheckedAt).Date < date) return "缓存早于当天";
        if (notices.Any(n => n.PublishedAt > account.CheckedAt)) return "同步早于公告";
        return "暂无个人到账记录";
    }

    private ResetAnnouncement[] NoticesOn(DateTime date) =>
        ActiveSnapshot.Notices
            .Where(item => item.PublishedDay == date || item.ExpectedDay == date).ToArray();

    private void SelectDate(DateTime date)
    {
        if (_showAntigravity) _antigravityDate = date;
        else _codexDate = date;
        _selected = date;
        _month = FirstOfMonth(date);
        DayScroll.ScrollToTop();
        RenderMonth();
        RenderDay();
    }

    private void ShowPage(bool antigravity)
    {
        _showAntigravity = antigravity;
        _selected = (antigravity ? _antigravityDate : _codexDate) ?? Today;
        _month = FirstOfMonth(_selected);
        _renderedNotices = null;
        DayScroll.ScrollToTop();
        Title = CalendarTitle.Text = antigravity ? "反重力重置日历" : "Codex 重置日历";
        CodexUsage.Visibility = CodexSources.Visibility = antigravity ? Visibility.Collapsed : Visibility.Visible;
        AntigravitySources.Visibility = antigravity ? Visibility.Visible : Visibility.Collapsed;
        Legend.Text = (antigravity ? "● 重置公告　○ 重置预告" : "● 重置公告　◆ 储备重置　○ 重置预告") + "　◇A / ◇B 账号记录";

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
        ? "○" : notice.Type == "banked" ? "◆" : "●";

    private static string TypeName(string type) => type switch
    {
        "global" => "全局重置",
        "banked" => "储备重置",
        "global_and_banked" => "全局与储备重置",
        _ => "额度重置"
    };

    private static string StageName(ResetAnnouncement notice) => notice.Stage switch
    {
        ResetStage.Confirmed => "已确认",
        ResetStage.Preview when notice.ScheduleState == "fulfilled" => "预告 · 已有完成确认",
        ResetStage.Preview when notice.ScheduleState == "elapsed" => "预告 · 未确认完成",
        ResetStage.Preview => "预告",
        _ => "公告"
    };

    private static string ExpectedText(ResetAnnouncement notice)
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
        if (_showAntigravity) ShowPage(antigravity: false);
    }
    private void AntigravityPage_Click(object sender, RoutedEventArgs e)
    {
        if (!_showAntigravity) ShowPage(antigravity: true);
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var source = AccountSource;
        var notices = _showAntigravity ? AntigravityResetService.RefreshAsync() : ResetCalendarService.RefreshAsync();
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
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
    private void Title_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
