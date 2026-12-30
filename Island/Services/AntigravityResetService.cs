using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using static AI_Island.Services.ResetCalendarService;

namespace AI_Island.Services;

internal static class AntigravityResetService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ManualInterval = TimeSpan.FromMinutes(1);
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AI-Island", "antigravity-reset-calendar.json");
    private static readonly Regex TeamPost = new(
        @"^/(?:_mohansolo|_anshulr|antigravity|googleaidevs|googledeepmind|sundarpichai)/status/(?<id>[0-9]{8,25})/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static DispatcherTimer? _timer;
    private static CancellationTokenSource? _lifetime;
    private static DateTimeOffset _lastAttempt;

    public static ResetCalendarSnapshot Snapshot { get; private set; } = new([], null);
    public static bool IsRefreshing { get; private set; }
    public static bool HasSyncError { get; private set; }
    public static event Action? Changed;

    public static void Start()
    {
        if (_timer != null) return;
        _lastAttempt = default;
        Snapshot = LoadCache(CachePath, item => TryTeamPost(item.SourceUrl, out var id, out _) && id == item.PostId);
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

    public static async Task<bool> RefreshAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (_lifetime == null || IsRefreshing || now - _lastAttempt < ManualInterval) return false;

        var cancellation = _lifetime.Token;
        _lastAttempt = now;
        IsRefreshing = true;
        Changed?.Invoke();
        try
        {
            var batches = await Task.WhenAll(ReadNextResetAsync(cancellation), ReadAgyStatusAsync(cancellation));
            if (cancellation.IsCancellationRequested) return true;
            HasSyncError = batches.Any(batch => batch == null);
            if (batches.All(batch => batch == null)) return true;

            var incoming = batches.OfType<ResetAnnouncement[]>().SelectMany(batch => batch)
                .GroupBy(item => item.PostId, StringComparer.Ordinal)
                .Select(group =>
                {
                    // Keep NextReset's Chinese excerpt when both indexes carry the same post.
                    var notice = group.First();
                    if (notice.Stage == ResetStage.Preview && group.Any(item => item.ScheduleState == "pending"))
                        return notice with { ScheduleState = "pending" };
                    return notice;
                }).ToArray();
            var notices = Snapshot.Notices.DistinctBy(item => item.PostId)
                .ToDictionary(item => item.PostId, StringComparer.Ordinal);

            if (!HasSyncError)
            {
                foreach (var item in notices.Values.Where(item => item.ScheduleState == "pending").ToArray())
                    notices[item.PostId] = item with { ScheduleState = null };
            }
            foreach (var item in incoming)
            {
                var updated = item;
                if (HasSyncError && item.Stage == ResetStage.Preview &&
                    notices.TryGetValue(item.PostId, out var old) && old.ScheduleState == "pending")
                    updated = updated with { ScheduleState = "pending" };
                notices[item.PostId] = updated;
            }

            var ordered = notices.Values.OrderByDescending(item => item.PublishedAt)
                .ThenBy(item => item.PostId, StringComparer.Ordinal).ToArray();
            Snapshot = new(ordered.SequenceEqual(Snapshot.Notices) ? Snapshot.Notices : ordered, DateTimeOffset.UtcNow);
            await SaveCacheAsync(CachePath, Snapshot, cancellation);
            return true;
        }
        finally
        {
            IsRefreshing = false;
            if (!cancellation.IsCancellationRequested) Changed?.Invoke();
        }
    }

    private static async Task<ResetAnnouncement[]?> ReadNextResetAsync(CancellationToken cancellation)
    {
        using var document = await ReadAsync("https://nextreset.net/api/gemini", cancellation);
        if (document == null) return null;

        var root = document.RootElement;
        var data = Property(root, "data");
        if (data.ValueKind != JsonValueKind.Array ||
            Property(Property(root, "meta"), "fresh").ValueKind == JsonValueKind.False) return null;

        var active = Property(root, "active_preview");
        var activeId = String(active, "id");
        var entries = data.EnumerateArray()
            .Select(item => ReadNextResetNotice(item, activeId))
            .OfType<ResetAnnouncement>().ToList();
        if (ReadNextResetNotice(Property(root, "latest_reset"), activeId) is { } latest &&
            entries.All(item => item.PostId != latest.PostId))
            entries.Add(latest);
        if (ReadNextResetNotice(active, activeId) is { } preview &&
            preview.Stage == ResetStage.Preview && entries.All(item => item.PostId != preview.PostId))
            entries.Add(preview);
        return entries.ToArray();
    }

    private static ResetAnnouncement? ReadNextResetNotice(JsonElement item, string? activeId)
    {
        if (String(item, "sourceKind") != "x_post") return null;
        var kind = String(item, "kind");
        if (kind is not ("reset" or "preview")) return null;
        var body = String(item, "quoteZh") ?? String(item, "rawText");
        return MakeNotice(String(item, "sourceUrl"), Time(item, "announcedAt"),
            body, kind == "preview", activeId is not null && activeId == String(item, "id"));
    }

    private static async Task<ResetAnnouncement[]?> ReadAgyStatusAsync(CancellationToken cancellation)
    {
        using var document = await ReadAsync("https://www.agyresets.com/api/v1/status", cancellation);
        if (document == null) return null;

        var data = Property(document.RootElement, "data");
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("latest_reset", out var latest) ||
            !data.TryGetProperty("scheduled_reset", out var scheduled)) return null;

        return new[] { ReadAgyNotice(latest, false), ReadAgyNotice(scheduled, true) }
            .OfType<ResetAnnouncement>().ToArray();
    }

    private static ResetAnnouncement? ReadAgyNotice(JsonElement item, bool preview)
    {
        var source = Property(item, "source");
        if (String(source, "type") != "x_post") return null;
        return MakeNotice(String(source, "url"), Time(item, "announced_at"),
            String(item, "text"), preview, preview);
    }

    private static ResetAnnouncement? MakeNotice(
        string? url, DateTimeOffset? publishedAt, string? body, bool preview, bool pending)
    {
        if (publishedAt is not { } time || string.IsNullOrWhiteSpace(body) ||
            !TryTeamPost(url, out var id, out var canonicalUrl)) return null;

        // A reset announcement does not report when an individual account was refreshed.
        return new ResetAnnouncement(id, canonicalUrl, body.Trim(), "antigravity",
            preview ? ResetStage.Preview : ResetStage.Announcement, time,
            ScheduleState: preview && pending ? "pending" : null);
    }

    private static bool TryTeamPost(string? url, out string id, out string canonicalUrl)
    {
        id = canonicalUrl = "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            (uri.Host != "x.com" && uri.Host != "twitter.com")) return false;

        var match = TeamPost.Match(uri.AbsolutePath);
        if (!match.Success) return false;
        id = match.Groups["id"].Value;
        canonicalUrl = "https://x.com" + uri.AbsolutePath.TrimEnd('/');
        return true;
    }
}
