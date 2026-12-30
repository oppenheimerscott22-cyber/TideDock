using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Windows.Management.Deployment;

namespace AI_Island.Services;

internal sealed record AccountQuotaWindow(int Minutes, DateTimeOffset ResetsAt, double? UsedPercent,
    string? BucketId = null, string? Group = null, string? Remaining = null)
{
    public string Name => Minutes switch
    {
        0 => "模型",
        1440 => "每日",
        300 => "5 小时",
        10080 => "每周",
        >= 40320 and <= 44640 => "每月",
        >= 60 when Minutes % 60 == 0 => $"{Minutes / 60} 小时",
        _ => $"{Minutes} 分钟"
    };
}

internal sealed record AccountResetEvent(
    string Key, DateTimeOffset At, string Title, string Detail, DateTimeOffset? ExpiresAt = null)
{
    public int? Increase {get;init;}
}

internal sealed record AccountResetSnapshot(
    string AccountKey, DateTimeOffset CheckedAt, AccountQuotaWindow[] Windows,
    int? AvailableResets, AccountResetEvent[] Events,
    string? MaskedName = null, DateTimeOffset? NextCardExpiry = null)
{
    public string? Plan { get; init; }
    public string? Credits { get; init; }
    public bool Manual { get; init; }
}

internal sealed partial class AccountResetService
{
    private sealed record AccountCache(int Version, AccountResetSnapshot[] Accounts);
    private sealed record AccountRead(AccountResetSnapshot? Snapshot, string? LegacyKey, string Status);
    private const string PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    public static readonly AccountResetService Codex = new("codex", "Codex", "account-reset-calendar.json");
    public static readonly AccountResetService Antigravity = new("agy", "反重力", "antigravity-account-reset-calendar.json");
    public static readonly AccountResetService Claude = new("claude", "Claude Code");
    public static readonly AccountResetService Buddy = new("buddy", "WorkBuddy 国内版");
    public static readonly AccountResetService BuddyAI = new("buddy-ai", "WorkBuddy 国际版");
    public static readonly AccountResetService Custom = new("custom", "其他套餐");
    internal static readonly AccountResetService[] Providers = [Codex, Antigravity, Claude, Buddy, BuddyAI, Custom];
    internal string Id { get; }
    internal string Title { get; }
    internal bool HasNews => this == Codex || this == Antigravity;
    private readonly string CachePath;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(3);
    private DispatcherTimer? _timer;
    private CancellationTokenSource? _lifetime;
    private DateTimeOffset _lastAttempt;

    private AccountResetService(string id,string title,string? cache = null)
    {
        Id = id;
        Title = title;
        CachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AI-Island", cache ?? $"{id}-account-reset-calendar.json");
    }

    public AccountResetSnapshot[] Accounts { get; private set; } = [];
    public string? CurrentKey { get; private set; }
    public string Status { get; private set; } = "等待同步";
    public bool IsRefreshing { get; private set; }
    public static event Action? Changed;

    public static void StartKnownAccounts()
    {
        foreach(var source in Providers)
            if(File.Exists(source.CachePath) || source.LocalAvailable() ||
                source==Codex && File.Exists(Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME")??Path.Combine(Home,".codex"),"auth.json")))
                source.StartTimer();
    }

    public static void Start()
    {
        foreach(var source in Providers)source.StartTimer();
    }

    private void StartTimer()
    {
        if (_timer != null || this == Custom) return;
        Accounts = LoadCache();
        CurrentKey = null;
        _lastAttempt = default;
        _lifetime = new CancellationTokenSource();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = CheckInterval };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        WatchQuota();
        _ = RefreshAsync();
    }

    internal async Task Detect(){
        if(this==Custom)return;
        if(_timer==null)StartTimer(); else await RefreshAsync(manual:true);
    }
    // Poll only while a quota surface is open. Quota files notify us independently.
    internal static void RefreshVisible(){
        foreach(var s in Providers)if(s._timer!=null && !s.IsRefreshing)
            _=s.RefreshAsync();
    }
    public static void Stop()
    {
        BuddySettings.Stop();
        foreach(var source in Providers)source.StopTimer();
    }

    private void StopTimer()
    {
        watcher?.Dispose();watcher=null;
        debounce?.Stop();debounce=null;
        _timer?.Stop();
        _timer = null;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
    }

    public async Task<bool> RefreshAsync(bool manual = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (_lifetime == null || IsRefreshing || (!manual && now - _lastAttempt < TimeSpan.FromSeconds(this==Antigravity?60:30)))
            return false;

        if(watcher==null && LocalAvailable())WatchQuota();
        _lastAttempt = now;
        var ct = _lifetime.Token;
        IsRefreshing = true;
        Changed?.Invoke();
        try
        {
            var result = await Task.Run(() => this == Antigravity ? ReadAntigravityAsync(ct) :
                this == Codex ? ReadFromCodexAsync(ct) : Task.FromResult(ReadLocal()), ct);
            if (ct.IsCancellationRequested) return true;

            if (result.Snapshot is not { } current)
            {
                // A failed read does not prove which account is currently signed in.
                CurrentKey = null;
                Status = result.Status;
                return true;
            }

            var prior = Accounts.FirstOrDefault(a=>a.AccountKey==current.AccountKey);
            if(IsBuddy && prior?.Credits!=null){
                if(current.Credits==null){
                    CurrentKey=prior.AccountKey;
                    Status="积分为上次记录 · 打开套餐页可刷新";
                    return true;
                }
                // Reading just the account menu must not discard a previously observed renewal.
                if(current.Windows.Length==0 && prior.Windows.FirstOrDefault() is {} period && period.ResetsAt>now)
                    current=current with{Windows=[period with{
                        Remaining=current.Credits==prior.Credits ? period.Remaining : null
                    }]};
            }
            if (!HasNews && prior!=null && prior.CheckedAt >= current.CheckedAt &&
                (prior.CheckedAt > current.CheckedAt || (prior.Plan == current.Plan && prior.Windows.SequenceEqual(current.Windows) && prior.Credits == current.Credits)))
            {
                CurrentKey = prior.AccountKey;
                Status = result.Status;
                return true;
            }
            Accounts = Remember(Accounts, current, result.LegacyKey);
            CurrentKey = current.AccountKey;
            Status = await SaveCacheAsync(Accounts, ct)
                ? (result.Status.Length > 0 ? result.Status : "仅同步当前账号 · 切号后点刷新")
                : "本次数据未写入磁盘";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception ex)
        {
            // A provider update or an unsupported WinRT response must not tear down the island's Dispatcher.
            CurrentKey = null;
            Status = "本次同步异常 · 仅显示缓存";
            App.Log($"account reset calendar: refresh failed ({ex.GetType().Name})");
            return true;
        }
        finally
        {
            IsRefreshing = false;
            if (!ct.IsCancellationRequested) Changed?.Invoke();
        }
    }

    private static AccountResetSnapshot[] Remember(AccountResetSnapshot[] saved,
        AccountResetSnapshot current, string? legacyKey)
    {
        int slot = Array.FindIndex(saved, s => s.AccountKey == current.AccountKey);
        if (slot < 0 && legacyKey != null)
            slot = Array.FindIndex(saved, s => s.AccountKey == legacyKey);

        // The A/B comparison is only a view. Never evict other accounts or diff across identities.
        var merged = MergeHistory(slot >= 0 ? saved[slot] : null, current);
        if (slot < 0) return [.. saved, merged];
        var next = saved.ToArray();
        next[slot] = merged;
        return next;
    }

    private static AccountResetSnapshot MergeHistory(AccountResetSnapshot? previous, AccountResetSnapshot current)
    {
        var events = previous?.Events.DistinctBy(item => item.Key).ToDictionary(item => item.Key)
            ?? new Dictionary<string, AccountResetEvent>();
        var knownGrants = current.Events.Count(item => !events.ContainsKey(item.Key));
        foreach (var grant in current.Events) events[grant.Key] = grant;
        if (previous != null)
        {
            if (current.AvailableResets is { } total && previous.AvailableResets is { } oldTotal &&
                total - oldTotal > knownGrants)
            {
                var key = $"count-{current.CheckedAt.ToUnixTimeSeconds()}";
                events[key] = new(key, current.CheckedAt, "储备重置数量增加",
                    $"同步时由 {oldTotal} 次变为 {total} 次，部分重置的发放时间未返回。"){Increase=total-oldTotal};
            }
            foreach (var window in current.Windows)
            {
                var old = previous.Windows.FirstOrDefault(item =>
                    item.Minutes == window.Minutes && item.BucketId == window.BucketId);
                if (old == null || current.CheckedAt <= previous.CheckedAt) continue;
                // A quota top-up can leave the weekly deadline unchanged.
                // Log the observation, not an inferred provider-wide reset.
                if (old.ResetsAt == window.ResetsAt)
                {
                    if (window.ResetsAt > current.CheckedAt &&
                        old.UsedPercent is double before && window.UsedPercent is double after &&
                        before > after && (before - after >= 5 || after == 0))
                    {
                        var observation = $"drop-{window.BucketId ?? window.Minutes.ToString()}-{current.CheckedAt.ToUnixTimeSeconds()}";
                        events.TryAdd(observation, new(observation, current.CheckedAt,
                            $"{window.Group} {window.Name}已用比例下降".TrimStart(),
                            $"已用 {before:0.##}% → {after:0.##}%，预计刷新仍为 {InBeijing(window.ResetsAt)}。仅记录变化，不代表已确认重置。"));
                    }
                    continue;
                }
                bool normal = old.ResetsAt <= current.CheckedAt && window.ResetsAt > old.ResetsAt;
                bool early = old.ResetsAt > current.CheckedAt && old.UsedPercent is { } oldPercent &&
                    window.UsedPercent is { } newPercent && oldPercent > newPercent &&
                    (oldPercent - newPercent >= 5 || newPercent == 0);
                if (!normal && !early) continue;

                var key = $"window-{window.BucketId ?? window.Minutes.ToString()}-{window.ResetsAt.ToUnixTimeSeconds()}";
                var detail = early
                    ? $"本次同步观察到用量下降，刷新时间从 {InBeijing(old.ResetsAt)} 更新为 {InBeijing(window.ResetsAt)}。"
                    : $"本次同步观察到额度进入新周期，下次预计 {InBeijing(window.ResetsAt)} 刷新。";
                var label = window.Group == null ? window.Name : $"{window.Group} {window.Name}";
                events.TryAdd(key, new(key, current.CheckedAt,
                    early ? $"{label}额度提前恢复" : $"{label}额度进入新周期", detail));
            }
        }
        return current with
        {
            Events = events.Values.OrderByDescending(item => item.At)
                .ThenBy(item => item.Key, StringComparer.Ordinal).Take(400).ToArray()
        };
    }

    private static async Task<AccountRead> ReadFromCodexAsync(CancellationToken lifetime)
    {
        try
        {
            var cli = FindPackagedCli();
            if (cli == null) return new(null, null, "未找到本机 Codex 桌面版");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var ct = timeout.Token;
            var start = new ProcessStartInfo(cli)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            };
            foreach (var argument in new[] { "app-server", "--stdio", "-c", "analytics.enabled=false" })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new IOException();
            var drainErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                await SendAsync(process,
                    new { id = 0, method = "initialize", @params = new {
                        clientInfo = new { name = "ai_island", title = "AI Island", version = "1.2" } } }, ct);
                _ = await ReadReplyAsync(process, 0, ct);
                await SendAsync(process, new { method = "initialized", @params = new { } }, ct);
                var before = await ReadAccountAsync(process, 1, ct);
                if (Str(Field(before, "account"), "type") != "chatgpt")
                    return new(null, null, "请在 Codex 登录 ChatGPT");
                await SendAsync(process, new { id = 2, method = "account/rateLimits/read" }, ct);
                var limits = await ReadReplyAsync(process, 2, ct);
                var after = await ReadAccountAsync(process, 3, ct);
                return BuildRead(before, limits, after, DateTimeOffset.UtcNow);
            }
            finally
            {
                await CloseChildAsync(process, drainErrors);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException or
            Win32Exception or COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!lifetime.IsCancellationRequested)
                App.Log($"account reset calendar: Codex read unavailable ({ex.GetType().Name})");
            return new(null, null, "个人同步暂不可用 · 仅显示缓存");
        }
    }

    private static async Task<JsonElement> ReadAccountAsync(Process process, int id, CancellationToken ct)
    {
        await SendAsync(process,
            new { id, method = "account/read", @params = new { refreshToken = false } }, ct);
        return await ReadReplyAsync(process, id, ct);
    }

    private static AccountRead BuildRead(JsonElement before, JsonElement limits, JsonElement after,
        DateTimeOffset now)
    {
        // The two RPCs are separate. Reject a mixed response if Codex switched mid-read.
        var usageId = Str(limits, "accountId");
        string? Identity(JsonElement root)
        {
            var a = Field(root, "account");
            if (Str(a, "type") != "chatgpt") return null;
            var user = Str(root, "userId") ?? Str(a, "email")?.Trim().ToLowerInvariant();
            var workspace = Str(Field(root, "workspaceRouting"), "chatgptAccountId") ??
                Str(a, "accountId") ?? Str(a, "workspaceId");
            if (string.IsNullOrWhiteSpace(user) ||
                (workspace != null && usageId != null && workspace != usageId)) return null;
            // Plan changes must not create a new account. Distinguish workspaces of the same user.
            return Fingerprint($"codex-v2|{user}|{workspace ?? usageId ?? Str(a, "workspaceName")}");
        }

        var key = Identity(before);
        if (key == null || key != Identity(after))
            return new(null, null, "账号标识不一致 · 请重新刷新");

        var account = Field(after, "account");
        var email = Str(account, "email")?.Trim().ToLowerInvariant();
        string? legacyKey = string.IsNullOrEmpty(email) ? null :
            Fingerprint($"account|{email}|{Str(account, "accountId")}|{Str(account, "workspaceId")}|{Str(account, "planType")}");
        var snapshot = ParseSnapshot(key, limits, now);
        if (snapshot.Windows.Length == 0 && !snapshot.AvailableResets.HasValue && snapshot.Events.Length == 0)
            return new(null, null, "未返回个人数据 · 仅显示缓存");
        return new(snapshot with { MaskedName = MaskName(email, key), Plan = Str(account, "planType") }, legacyKey, "");
    }

    private static string MaskName(string? email, string key)
    {
        var at = email?.IndexOf('@') ?? -1;
        if (email == null || at < 1 || at + 1 >= email.Length) return $"账号 {key[..4]}";
        var tail = at >= 5 ? email[(at - 2)..at] : at >= 3 ? email[(at - 1)..at] : "";
        return $"{email[0]}•••{tail}@{email[at + 1]}…";
    }

    private static async Task CloseChildAsync(Process process, Task drainErrors)
    {
        try { process.StandardInput.Close(); }
        catch (IOException) { }
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await drainErrors;
        }
        catch (TimeoutException)
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }
        catch (IOException) { }
    }

    private static string? FindPackagedCli()
    {
        // Resolve the signed Store package at runtime so an app update can move the executable.
        return new PackageManager().FindPackagesForUser("", PackageFamily)
            .Where(package => !package.IsResourcePackage && !package.IsFramework)
            .Select(package => Path.Combine(package.InstalledLocation.Path, "app", "resources", "codex.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static async Task SendAsync(Process process, object request, CancellationToken ct)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), ct);
        await process.StandardInput.FlushAsync(ct);
    }

    private static async Task<JsonElement> ReadReplyAsync(Process process, int id, CancellationToken ct)
    {
        while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var message = document.RootElement;
            if (Int(message, "id") != id) continue;
            var result = Field(message, "result");
            if (result.ValueKind == JsonValueKind.Object) return result.Clone();
            throw new IOException("Codex App Server did not return the requested data.");
        }
        throw new IOException("Codex App Server closed the connection.");
    }

    private static AccountResetSnapshot ParseSnapshot(string accountKey, JsonElement result, DateTimeOffset now)
    {
        var bucket = Field(Field(result, "rateLimitsByLimitId"), "codex");
        if (bucket.ValueKind != JsonValueKind.Object) bucket = Field(result, "rateLimits");
        var windows = new[] { Field(bucket, "primary"), Field(bucket, "secondary") }
            .Select(ReadWindow).OfType<AccountQuotaWindow>().DistinctBy(window => window.Minutes)
            .OrderBy(window => window.Minutes).ToArray();
        var credits = Field(result, "rateLimitResetCredits");
        var count = Int(credits, "availableCount");
        var details = Field(credits, "credits");
        var grants = new List<AccountResetEvent>();
        DateTimeOffset? nextExpiry = null;
        if (details.ValueKind == JsonValueKind.Array)
        {
            foreach (var detail in details.EnumerateArray())
            {
                if (Str(detail, "id") is not { Length: > 0 } id ||
                    UnixTime(detail, "grantedAt") is not { } grantedAt) continue;
                var expires = UnixTime(detail, "expiresAt");
                if (count > 0 && Str(detail, "status") == "available" && expires is { } expiry &&
                    (nextExpiry == null || expiry < nextExpiry))
                    nextExpiry = expiry;
                grants.Add(new($"grant-{Fingerprint(id)}", grantedAt, "收到储备重置",
                    "Codex 已将一次储备重置发到这个账户。", expires));
            }
        }
        // The detail list can be partial or missing. Never infer the count from its length or history.
        return new(accountKey, now, windows, count, grants.ToArray(), NextCardExpiry: nextExpiry);
    }

    private static AccountQuotaWindow? ReadWindow(JsonElement item)
    {
        if (Int(item, "windowDurationMins") is not { } minutes || minutes <= 0 ||
            UnixTime(item, "resetsAt") is not { } reset) return null;
        var used = Field(item, "usedPercent");
        return new(minutes, reset,
            used.ValueKind == JsonValueKind.Number && used.TryGetDouble(out var percent) && percent is >= 0 and <= 100 ? percent : null);
    }

    private static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;
    private static string? Str(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static int? Int(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int number)
            ? number : null;
    private static DateTimeOffset? UnixTime(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long seconds)
            && seconds is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static string Fingerprint(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string InBeijing(DateTimeOffset time) =>
        ResetCalendarService.Beijing(time).ToString("MM-dd HH:mm");

    private AccountResetSnapshot[] LoadCache()
    {
        try
        {
            if (File.Exists(CachePath)) return DecodeCache(File.ReadAllText(CachePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            App.Log($"account reset calendar: local history unavailable ({ex.GetType().Name})");
        }
        return [];
    }

    private static AccountResetSnapshot[] DecodeCache(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        // v1 contained just one snapshot. Keep it even when the other account signs in first.
        AccountResetSnapshot[] saved = Int(root, "Version") == 2
            ? root.Deserialize<AccountCache>()?.Accounts ?? []
            : root.Deserialize<AccountResetSnapshot>() is { } single ? [single] : [];
        return saved.Where(s => s != null && !string.IsNullOrWhiteSpace(s.AccountKey) &&
                s.CheckedAt != default && s.Windows != null && s.Windows.All(w => w != null) &&
                s.Events != null && s.Events.All(e => !string.IsNullOrWhiteSpace(e?.Key)))
            .DistinctBy(s => s.AccountKey).ToArray();
    }

    private async Task<bool> SaveCacheAsync(AccountResetSnapshot[] accounts, CancellationToken ct)
    {
        var temporary = CachePath + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new AccountCache(2, accounts)), ct);
            File.Move(temporary, CachePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log($"account reset calendar: could not save local history ({ex.GetType().Name})");
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
