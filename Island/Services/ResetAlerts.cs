using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using AI_Island.Views;

namespace AI_Island.Services;

// Rebuild undelivered alerts from the calendar caches after a restart.
// Store only timestamps and opaque event keys, never names, quota data or text.
internal static class ResetAlerts
{
    private sealed record Journal(DateTimeOffset Since, Dictionary<string,DateTimeOffset> Seen);
    internal sealed record Alert(string Key, bool Agy, DateTime Day, string Title, string Body, bool Personal)
    {
        public AccountResetService? Source {get;init;}
        public string? AccountKey {get;init;}
    }
    private static readonly string FileName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island", "reset-alerts.json");
    private static Journal? log;
    private static DispatcherTimer? retry;
    private static string? queued;
    private static string Id(string key) => "reset:" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];

    internal static void Start()
    {
        if (retry != null) return;
        try
        {
            if (File.Exists(FileName)) log = JsonSerializer.Deserialize<Journal>(File.ReadAllText(FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { App.Log("reset alerts load: " + ex.GetType().Name); }
        if (log?.Seen == null)
        {
            // The first installation must not replay old grants from a cache import.
            var start = DateTimeOffset.UtcNow;
            log = new(start, new());
            // Seed only what was already in the calendar. A late report can
            // still be relevant even when it was published before startup.
            foreach (var a in Pending(start).Where(a=>!a.Personal).ToArray())
                log.Seen[a.Key] = start;
            Save();
        }
        retry = new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(4)};
        retry.Tick += Retry;
        AccountResetService.Changed += Check;
        ResetCalendarService.Changed += Check;
        AntigravityResetService.Changed += Check;
        Check();
    }

    internal static void Stop()
    {
        if (retry == null) return;
        retry.Stop();
        retry.Tick -= Retry;
        retry = null;
        ResetCalendarService.Changed -= Check;
        AntigravityResetService.Changed -= Check;
        AccountResetService.Changed -= Check;
        queued = null;
        Save();
    }

    internal static IEnumerable<Alert> Collect(bool agy, ResetCalendarSnapshot feed,
        AccountResetSnapshot? account, DateTimeOffset since, DateTimeOffset now)
    {
        string provider = agy ? "反重力" : "Codex";
        if (account != null)
        {
            var events = account.Events.Where(e => e.At >= since && e.At >= now.AddDays(-2) &&
                (e.ExpiresAt == null || e.ExpiresAt > now));
            foreach (var group in events.GroupBy(e => e.At).OrderByDescending(g => g.Key))
            {
                var cards = group.Count(e=>e.Key.StartsWith("grant-", StringComparison.Ordinal));
                bool increased = group.Any(e=>e.Key.StartsWith("count-", StringComparison.Ordinal));
                var windows = group.Where(e=>e.Key.StartsWith("window-", StringComparison.Ordinal)).ToArray();
                bool drop = group.Any(e=>e.Key.StartsWith("drop-", StringComparison.Ordinal));
                if (cards == 0 && !increased && windows.Length == 0 && !drop) continue;
                string heading = cards > 0 || increased ? "储备重置到账" :
                    windows.Any(e=>e.Title.EndsWith("提前恢复",StringComparison.Ordinal)) ? "额度提前恢复" :
                    windows.Length > 0 ? "额度已刷新" : "可用额度增加";
                string body = string.Join("、",group.Select(e=>e.Title).Distinct());
                if(drop && windows.Length==0)body=string.Join("；",group.Where(e=>e.Key.StartsWith("drop-")).Select(e=>e.Detail).Distinct());
                if (cards > 0 || increased)
                {
                    int delta=group.Max(e=>e.Increase??0);
                    body = delta>0 ? $"可用储备重置 +{delta} 次" : cards > 0 ? $"收到 {cards} 次储备重置" : "可用储备重置次数增加";
                    if (account.AvailableResets is int balance) body += $"，当前可用 {balance} 次";
                    var expiry=group.Where(e=>e.ExpiresAt!=null).Min(e=>e.ExpiresAt);
                    if(expiry.HasValue)body+=$" · 最早 {ResetCalendarService.Beijing(expiry.Value):MM-dd HH:mm} 到期";
                    else if(account.NextCardExpiry is {} next && next>now)
                        body+=$" · 账户最近到期 {ResetCalendarService.Beijing(next):MM-dd HH:mm}";
                    else body+=" · 到期时间未提供";
                }
                else if(windows.Length>0){
                    var next=account.Windows.Where(w=>w.ResetsAt>now && windows.Any(e=>e.Key=="window-"+(w.BucketId??w.Minutes.ToString())+"-"+w.ResetsAt.ToUnixTimeSeconds()))
                        .OrderBy(w=>w.ResetsAt).FirstOrDefault();
                    if(next!=null)body+=$" · 下次 {ResetCalendarService.Beijing(next.ResetsAt):MM-dd HH:mm} 刷新";
                }
                var stamp = ResetCalendarService.Beijing(group.Key);
                yield return new(Id($"{provider}:{account.AccountKey}:{group.Key.UtcTicks}"),agy,stamp.Date,
                    $"{provider} · {heading}",$"{stamp:MM-dd HH:mm}  {body}\n点击查看本机账号记录",true);
            }
        }
        foreach (var item in feed.Notices.Where(n=>n.IsUpcoming(now) &&
            (n.PublishedAt >= since || n.WindowEnd >= now || n.ExpectedAt >= now || n.PublishedAt >= now.AddDays(-2))))
        {
            string plan = ResetCalendarWindow.ExpectedText(item);
            string type = ResetCalendarWindow.TypeName(item.Type);
            yield return new(Id($"{provider}:preview:{item.PostId}"),agy,item.ExpectedDay ?? item.PublishedDay,
                $"{provider} · 重置预告",$"{type} · {plan}\n北京时间 · 点击查看日历",false);
        }
    }

    internal static IEnumerable<Alert> Soon(AccountResetService source,AccountResetSnapshot account,DateTimeOffset now){
        if(account.Manual || account.CheckedAt>now.AddMinutes(1) || now-account.CheckedAt>TimeSpan.FromHours(2))yield break;
        foreach(var set in account.Windows.Where(w=>w.ResetsAt>now && w.ResetsAt<=now.AddMinutes(30) &&
            (w.UsedPercent is >=0 and <100 || w.UsedPercent==null && !string.IsNullOrWhiteSpace(w.Remaining)))
            .GroupBy(w=>w.ResetsAt.ToUnixTimeSeconds())){
            var when=ResetCalendarService.Beijing(set.First().ResetsAt);
            var values=set.Select(w=>(string.IsNullOrWhiteSpace(w.Group)?w.Name:w.Group)+" 剩余 "+
                (string.IsNullOrWhiteSpace(w.Remaining)?$"{100-w.UsedPercent:0.##}%":w.Remaining)).Distinct().ToArray();
            var stamp=ResetCalendarService.Beijing(account.CheckedAt);
            yield return new(Id($"soon:{source.Id}:{account.AccountKey}:{set.Key}"),source==AccountResetService.Antigravity,when.Date,
                $"{source.Title} · 额度即将刷新",$"{string.Join("、",values)}\n预计 {when:MM-dd HH:mm} 刷新 · {stamp:HH:mm} 采样（北京）",true)
                {Source=source,AccountKey=account.AccountKey};
        }
    }
    private static IEnumerable<Alert> Pending(DateTimeOffset now)
    {
        foreach (var source in AccountResetService.Providers){
            bool agy=source==AccountResetService.Antigravity;
            var account=source.Accounts.FirstOrDefault(a=>a.AccountKey==source.CurrentKey);
            if(!source.HasNews && account==null)continue;
            if(account!=null)foreach(var soon in Soon(source,account,now))
                if(!log!.Seen.ContainsKey(soon.Key))yield return soon;
            var feed=!source.HasNews?new ResetCalendarSnapshot([],null):
                agy?AntigravityResetService.Snapshot:ResetCalendarService.Snapshot;
            foreach(var item in Collect(agy,feed,account,log!.Since,now)){
                var notice=item;
                if(item.Personal && account!=null){
                    notice=item with{
                        Key=source.HasNews?item.Key:Id(source.Id+":"+item.Key),
                        Title=source.Title+" · "+PlanBook.Label(source,account)+" · "+item.Title.Split(" · ").Last(),
                        Source=source,AccountKey=account.AccountKey
                    };
                }
                if(!log.Seen.ContainsKey(notice.Key))yield return notice;
            }
        }
    }

    private static void Retry(object? sender, EventArgs e) => Check();
    private static void Check()
    {
        if (retry == null || log == null || App.ShuttingDown) return;
        var pending = Pending(DateTimeOffset.UtcNow).OrderByDescending(a=>a.Personal).ToArray();
        if (queued != null && pending.All(a=>a.Key != queued))
        {
            MsgPopupWindow.RemoveKey(queued);
            queued = null;
        }
        pending=pending.Where(a=>!MsgPopupWindow.HasEntry(a.Key)).ToArray();
        var interval=TimeSpan.FromSeconds(pending.Length==0?45:4);
        if(retry.Interval!=interval)retry.Interval=interval;
        retry.Start();
        if(pending.Length==0)return;
        if (queued != null && MsgPopupWindow.HasKey(queued)) return;
        if (!MsgPopupWindow.CanShowReset) return;
        var notice = pending[0];
        queued = notice.Key;
        MsgPopupWindow.Post(new("reset",notice.Title,notice.Body,notice.Personal ? "\uE73E" : "\uE787",
            ()=> {
                if(notice.Source!=null && notice.AccountKey!=null)
                    ResetCalendarWindow.OpenAccount(IslandWindow.Ensure(),notice.Source,notice.AccountKey,notice.Day);
                else ResetCalendarWindow.OpenNotice(notice.Agy,notice.Day);
            },Key:notice.Key,Duration:10000,Alert:true));
    }

    // Free the presentation slot without persisting a read receipt.
    internal static void Presented(string key){
        if(key==queued)queued=null;
    }
    internal static void Shown(string key)
    {
        if (log == null || !key.StartsWith("reset:",StringComparison.Ordinal)) return;
        log.Seen[key] = DateTimeOffset.UtcNow;
        if(queued==key)queued=null;
        Save();
    }

    private static void Save()
    {
        if (log == null) return;
        try
        {
            foreach (var key in log.Seen.Where(p=>p.Value < DateTimeOffset.UtcNow.AddDays(-90)).Select(p=>p.Key).ToArray())
                log.Seen.Remove(key);
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            string temp = FileName + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(log));
            File.Move(temp,FileName,true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { App.Log("reset alerts save: " + ex.GetType().Name); }
    }
}
