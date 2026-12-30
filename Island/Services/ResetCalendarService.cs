using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace AI_Island.Services;

internal enum ResetStage { Announcement, Preview, Confirmed, Tracker }

internal sealed record ResetAnnouncement(
    string PostId, string SourceUrl, string Text, string Type, ResetStage Stage,
    DateTimeOffset PublishedAt, DateTimeOffset? ExpectedAt = null, bool Deadline = false,
    string? ScheduleState = null, DateTimeOffset? WindowEnd = null, bool DateOnly = false)
{
    public DateTime PublishedDay => ResetCalendarService.Beijing(PublishedAt).Date;
    public DateTime? ExpectedDay => ExpectedAt is { } time
        ? ResetCalendarService.Beijing(time).Date : null;

    public bool IsUpcoming(DateTimeOffset now) =>
        Stage == ResetStage.Preview && ScheduleState == "pending" &&
        ((WindowEnd ?? ExpectedAt) is not { } end || end >= now);
}

internal sealed record ResetCalendarSnapshot(ResetAnnouncement[] Notices, DateTimeOffset? LastSynced)
{
    public int HistoryPage { get; init; } = 2;
    public DateTimeOffset? HistoryChecked { get; init; }
}

internal static class ResetCalendarService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ManualInterval = TimeSpan.FromSeconds(60);
    internal const string TrackerUrl = "https://didcodexreset.com/openapi/v1/records?pageSize=10&lang=zh-CN";
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AI-Island", "reset-calendar.json");
    private static readonly Regex SourcePost = new(
        @"^/(?:thsottiaux|OpenAI|OpenAIDevs|OpenAICodex)/status/(?<id>[0-9]{8,25})/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CompletionText = new(
        @"\b(?:all done|all propagated|reset is done|reset(?:s)? (?:are|is) (?:done|complete|online)|have been reset|has been reset|we (?:just )?reset (?:the |your )?(?:usage|rate)|done and dusted|it(?:'s| is) done)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, DateTimeOffset> RetryAt = new();
    private static DispatcherTimer? _timer;
    private static CancellationTokenSource? _lifetime;
    private static DateTimeOffset _lastAttempt;
    private static DateTimeOffset _lastSchedule;
    private static bool _backfilling;

    public static ResetCalendarSnapshot Snapshot { get; private set; } = new([], null);
    public static bool IsRefreshing { get; private set; }
    public static bool HasSyncError { get; private set; }
    public static event Action? Changed;

    static ResetCalendarService() =>
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("AI-Island/1.3 (Reset calendar; Windows)");

    public static DateTimeOffset Beijing(DateTimeOffset time) => time.ToOffset(BeijingOffset);

    public static void Start()
    {
        if (_timer != null) return;
        LoadCache();
        _lastAttempt = default;
        _lastSchedule = default;
        _lifetime = new CancellationTokenSource();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    public static void Stop()
    {
        _timer?.Stop();
        _timer = null;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
    }

    public static async Task<bool> RefreshAsync(bool manual = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (_lifetime == null || IsRefreshing || now - _lastAttempt < ManualInterval) return false;

        // A manual refresh needs only the live feed. Keep scheduled history on
        // the regular timer so repeated clicks don't exhaust the hourly quota.
        _lastAttempt = now;
        var cancellation = _lifetime.Token;
        IsRefreshing = true;
        Changed?.Invoke();
        try
        {
            var archiveTask = ReadArchiveAsync(cancellation);
            var currentTask = ReadStructuredAsync("records?pageSize=10&lang=zh-CN", cancellation);
            var scheduleTask = manual || now - _lastSchedule < TimeSpan.FromMinutes(8) ? null : ReadStructuredAsync(
                "records?kind=reset_scheduled&pageSize=10&lang=zh-CN", cancellation);
            var batches = scheduleTask == null
                ? await Task.WhenAll(archiveTask, currentTask)
                : await Task.WhenAll(archiveTask, scheduleTask, currentTask);
            if (cancellation.IsCancellationRequested) return true;

            HasSyncError = batches.Any(batch => batch == null);
            if (batches.All(batch => batch == null)) return true;

            var notices = Snapshot.Notices.ToDictionary(item => (item.PostId, item.Stage));
            // Apply the schedule history first so current notices take precedence.
            foreach (var batch in batches)
            {
                if (batch == null) continue;
                foreach (var notice in batch)
                    notices[(notice.PostId, notice.Stage)] = notice;
            }
            foreach (var notice in notices.Values.Where(item => item.Stage != ResetStage.Announcement).ToArray())
                notices.Remove((notice.PostId, ResetStage.Announcement));

            if (scheduleTask != null && batches[1] != null && batches[2] != null)
            {
                _lastSchedule = now;
                var currentIds = batches[1]!.Concat(batches[2]!)
                    .Where(item => item.Stage == ResetStage.Preview && item.ScheduleState == "pending")
                    .Select(item => item.PostId).ToHashSet();
                foreach (var notice in notices.Values.Where(item =>
                    item.Stage == ResetStage.Preview && item.ScheduleState == "pending").ToArray())
                {
                    if (!currentIds.Contains(notice.PostId))
                        notices[(notice.PostId, notice.Stage)] = notice with { ScheduleState = "unknown" };
                }
            }

            var ordered = notices.Values.OrderByDescending(item => item.PublishedAt)
                .ThenBy(item => item.PostId, StringComparer.Ordinal).ThenBy(item => item.Stage).ToArray();
            Snapshot = Snapshot with {
                Notices = ordered.SequenceEqual(Snapshot.Notices) ? Snapshot.Notices : ordered,
                LastSynced = DateTimeOffset.UtcNow
            };
            await SaveCacheAsync(CachePath, Snapshot, cancellation);
            if (!cancellation.IsCancellationRequested && batches[^1] != null && !_backfilling &&
                (Snapshot.HistoryChecked == null || now - Snapshot.HistoryChecked >= TimeSpan.FromHours(6)))
                _ = BackfillAsync(cancellation);
            return true;
        }
        finally
        {
            IsRefreshing = false;
            if (!cancellation.IsCancellationRequested) Changed?.Invoke();
        }
    }

    // The tracker returns at most ten events per page. Publish page one
    // immediately, then merge older pages without replacing newer statuses.
    private static async Task BackfillAsync(CancellationToken ct)
    {
        _backfilling = true;
        try
        {
            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(1800, ct);
                var page = Math.Max(2, Snapshot.HistoryPage);
                using var doc = await ReadAsync(TrackerUrl + "&page=" + page, ct);
                if (doc == null || ct.IsCancellationRequested) return;
                var data = Property(doc.RootElement, "data");
                var hasNext = Property(data, "hasNext").ValueKind;
                if (hasNext is not (JsonValueKind.True or JsonValueKind.False) ||
                    !Property(data,"page").TryGetInt32(out int actual) || actual != page ||
                    ParseStructured(data) is not {} more) return;
                while (IsRefreshing) await Task.Delay(250, ct);
                var known = Snapshot.Notices.ToDictionary(n => (n.PostId,n.Stage));
                foreach (var n in more)
                {
                    if (known.TryAdd((n.PostId,n.Stage), n))
                        known.Remove((n.PostId,ResetStage.Announcement));
                }
                var ordered = known.Values.OrderByDescending(n=>n.PublishedAt)
                    .ThenBy(n=>n.PostId,StringComparer.Ordinal).ThenBy(n=>n.Stage).ToArray();
                bool done = hasNext == JsonValueKind.False;
                Snapshot = Snapshot with {
                    Notices = ordered.SequenceEqual(Snapshot.Notices) ? Snapshot.Notices : ordered,
                    HistoryPage = done ? 2 : page + 1,
                    HistoryChecked = done ? DateTimeOffset.UtcNow : null
                };
                await SaveCacheAsync(CachePath, Snapshot, ct);
                if (ct.IsCancellationRequested) return;
                Changed?.Invoke();
                if (done) return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { App.Log("calendar backfill: " + ex.GetType().Name); }
        finally { _backfilling = false; }
    }

    private static async Task<ResetAnnouncement[]?> ReadArchiveAsync(CancellationToken cancellation)
    {
        using var document = await ReadAsync("https://tibo.cc/api/v1/resets?limit=100", cancellation);
        if (document is null) return null;
        var root = document.RootElement;
        if (Property(root, "stale").ValueKind == JsonValueKind.True ||
            Property(root, "data").ValueKind != JsonValueKind.Array) return null;

        return Property(root, "data").EnumerateArray().Select(item =>
        {
            var source = Property(item, "source");
            if (String(source, "type") != "x_post") return null;
            var original = String(item, "text") ?? "";
            var stage = CompletionText.IsMatch(original) ? ResetStage.Confirmed : ResetStage.Announcement;
            var type = String(item, "reset_type") == "banked" ? "banked" : "global";
            return MakeNotice(String(source, "url"), Time(item, "announced_at"),
                String(Property(item, "translation"), "text") ?? original, type, stage);
        }).OfType<ResetAnnouncement>().ToArray();
    }

    private static async Task<ResetAnnouncement[]?> ReadStructuredAsync(
        string path, CancellationToken cancellation)
    {
        using var document = await ReadAsync("https://didcodexreset.com/openapi/v1/" + path, cancellation);
        if (document is null) return null;
        return ParseStructured(Property(document.RootElement, "data"));
    }

    private static ResetAnnouncement[]? ParseStructured(JsonElement data)
    {
        var items = Property(data, "items");
        if (items.ValueKind != JsonValueKind.Array) return null;

        return items.EnumerateArray().Select(item =>
        {
            var source = Property(item, "source");
            var kind = String(item, "kind");
            if (String(source, "origin") == "operator" && kind == "reset_completed" &&
                String(item, "fulfillmentOrigin") == "manual" &&
                String(item, "id") is { } key && Regex.IsMatch(key, @"\Amanual:[0-9]{8,25}\z") &&
                (Time(item, "completedAt") ?? Time(item, "effectiveAt")) is { } done)
            {
                return new ResetAnnouncement(key, TrackerUrl,
                    "Did Codex Reset 手动补录了完成时间。未附官方原帖，个人额度以账号实际记录为准。",
                    String(item, "resetType") ?? "unknown", ResetStage.Tracker, done);
            }
            if (String(source, "origin") != "x") return null;
            if (kind != "reset_scheduled" && kind != "reset_completed") return null;
            var notice = MakeNotice(String(source, "url"), Time(item, "announcedAt"),
                String(item, "translatedText") ?? String(item, "text") ?? "",
                String(item, "resetType") ?? "global",
                kind == "reset_scheduled" ? ResetStage.Preview : ResetStage.Confirmed);
            if (notice is null || notice.Stage != ResetStage.Preview) return notice;

            var window = Property(item, "scheduleWindow");
            bool deadline = String(item, "scheduleConstraint") == "deadline";
            var end = Time(window, "endAt");
            // Only place an event on the planned date when the publisher gave timing.
            var expected = String(item, "scheduleTimingSource") == "explicit"
                ? (deadline ? end : Time(window, "startAt")) ?? Time(item, "effectiveAt")
                : null;
            return notice with
            {
                ExpectedAt = expected, Deadline = deadline,
                WindowEnd = expected.HasValue ? end : null, ScheduleState = String(item, "scheduleState"),
                DateOnly = String(item, "schedulePrecision") == "date"
            };
        }).OfType<ResetAnnouncement>().ToArray();
    }

    private static ResetAnnouncement? MakeNotice(
        string? url, DateTimeOffset? publishedAt, string body, string type, ResetStage stage)
    {
        if (publishedAt is not { } time || string.IsNullOrWhiteSpace(body) ||
            !TrySourcePost(url, out var id, out var canonicalUrl)) return null;

        return new ResetAnnouncement(id, canonicalUrl, body.Trim(), type, stage, time);
    }

    internal static bool TrySourcePost(string? url, out string id, out string canonicalUrl)
    {
        id = canonicalUrl = "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            (uri.Host != "x.com" && uri.Host != "twitter.com")) return false;

        var match = SourcePost.Match(uri.AbsolutePath);
        if (!match.Success) return false;
        id = match.Groups["id"].Value;
        canonicalUrl = "https://x.com" + uri.AbsolutePath.TrimEnd('/');
        return true;
    }

    internal static async Task<JsonDocument?> ReadAsync(string url, CancellationToken cancellation)
    {
        var host = new Uri(url).Host;
        if (RetryAt.TryGetValue(host, out var retry) && retry > DateTimeOffset.UtcNow) return null;
        try
        {
            using var response = await Client.GetAsync(url, cancellation);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var header = response.Headers.RetryAfter;
                var retryTime = header?.Date ?? DateTimeOffset.UtcNow + (header?.Delta ?? Interval);
                if (!RetryAt.TryGetValue(host, out retry) || retryTime > retry) RetryAt[host] = retryTime;
            }
            response.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (!cancellation.IsCancellationRequested) App.Log($"reset calendar: {host}: {ex.Message}");
            return null;
        }
    }

    internal static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
            ? value : default;

    internal static string? String(JsonElement item, string name)
    {
        var value = Property(item, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    internal static DateTimeOffset? Time(JsonElement item, string name)
    {
        var value = Property(item, name);
        return value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time)
            ? time : null;
    }

    private static void LoadCache()
    {
        Snapshot = LoadCache(CachePath, item => item.Stage == ResetStage.Tracker
            ? item.SourceUrl == TrackerUrl && Regex.IsMatch(item.PostId ?? "", @"\Amanual:[0-9]{8,25}\z")
            : TrySourcePost(item.SourceUrl, out var id, out _) && id == item.PostId);
    }

    internal static ResetCalendarSnapshot LoadCache(string path, Func<ResetAnnouncement, bool> allowNotice)
    {
        try
        {
            if (!File.Exists(path)) return new([], null);
            var cached = JsonSerializer.Deserialize<ResetCalendarSnapshot>(File.ReadAllText(path));
            if (cached?.Notices == null) return new([], null);
            return cached with
            {
                Notices = cached.Notices.Where(item => item != null && allowNotice(item))
                    .DistinctBy(item => (item.PostId, item.Stage)).ToArray()
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            App.Log("reset calendar cache: " + ex.Message);
        }
        return new([], null);
    }

    internal static async Task SaveCacheAsync(string path, ResetCalendarSnapshot snapshot, CancellationToken cancellation)
    {
        string temporary = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot), cancellation);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!cancellation.IsCancellationRequested) App.Log("reset calendar cache: " + ex.Message);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
