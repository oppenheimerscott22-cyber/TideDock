using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Devices.Geolocation;

namespace AI_Island.Services;

internal sealed record WeatherPlace(string Name, string FullName, double Lat, double Lon, int MapCode = 0)
{
    public bool Valid => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(FullName) &&
        Lat is >= -90 and <= 90 && Lon is >= -180 and <= 180;
}

internal sealed record WeatherStation(string Id, string Name, double Lat, double Lon);
internal sealed record WeatherPosition(WeatherPlace Place, string Source, WeatherStation? Station, double Km);

internal static class WeatherPlaces
{
    private const string AreasUrl = "https://geo.datav.aliyun.com/areas_v3/bound/all.json";
    private const string StationsUrl = "https://weather.cma.cn/api/map/weather/1";
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(8) };
    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island");
    private static readonly SemaphoreSlim IndexLock = new(1, 1);
    private static WeatherPlace[] _areas = [];
    private static WeatherStation[] _stations = [];
    private static DateTimeOffset _indexRetry;
    private sealed record DistrictMap(int Code, JsonElement Features);
    private static DistrictMap? _lastMap;

    internal static async Task<JsonDocument?> FetchAsync(string url, CancellationToken ct)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url, ct);
            return JsonDocument.Parse(bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    // Download public indexes, never a history of device positions. Search and nearest-station
    // matching run locally; an unavailable index does not prevent a coordinate forecast.
    private static async Task<T[]> IndexAsync<T>(string filename, string url, Func<JsonElement, T[]> parse)
    {
        var path = Path.Combine(Folder, filename);
        T[] old = [];
        try
        {
            if (File.Exists(path))
            {
                old = JsonSerializer.Deserialize<T[]>(await File.ReadAllTextAsync(path)) ?? [];
                if (old.Length > 1000 && (old is not WeatherPlace[] areas || areas.Any(a => a?.MapCode > 0))
                    && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(7))
                    return old;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        using var doc = await FetchAsync(url, CancellationToken.None);
        if (doc == null) return old;
        T[] fresh;
        try { fresh = parse(doc.RootElement); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        { return old; }
        if (fresh.Length < 1000) return old;
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = path + "." + Environment.ProcessId + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(fresh));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return fresh;
    }

    private static async Task EnsureIndexesAsync(CancellationToken ct)
    {
        await IndexLock.WaitAsync(ct);
        try
        {
            if (DateTimeOffset.UtcNow < _indexRetry) return;
            var places = IndexAsync("weather-areas.json", AreasUrl, ParseAreas);
            var stations = IndexAsync("weather-stations.json", StationsUrl, ParseStations);
            await Task.WhenAll(places, stations);
            _areas = (await places).Where(a => a is { Valid: true }).ToArray();
            _stations = (await stations).Where(s => s != null && !string.IsNullOrEmpty(s.Id) &&
                s.Lat is >= -90 and <= 90 && s.Lon is >= -180 and <= 180 && s.Id.All(char.IsAsciiLetterOrDigit)).ToArray();
            _indexRetry = DateTimeOffset.UtcNow.Add(_areas.Length > 0 && _stations.Length > 0
                ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(10));
        }
        finally { IndexLock.Release(); }
    }

    private static WeatherPlace[] ParseAreas(JsonElement root)
    {
        var names = root.EnumerateArray().Where(e => e.GetProperty("level").GetString() != "country")
            .ToDictionary(e => e.GetProperty("adcode").GetInt32());
        var result = new List<WeatherPlace>();
        foreach (var area in names.Values)
        {
            if (!area.TryGetProperty("lng", out var x) || !area.TryGetProperty("lat", out var y) ||
                x.ValueKind != JsonValueKind.Number || y.ValueKind != JsonValueKind.Number) continue;
            var name = area.GetProperty("name").GetString()!;
            var path = new List<string> { name };
            var current = area;
            while (path.Count < 3 && current.TryGetProperty("parent", out var parent) &&
                parent.ValueKind == JsonValueKind.Number && names.TryGetValue(parent.GetInt32(), out current))
                path.Insert(0, current.GetProperty("name").GetString()!);
            int mapCode = area.GetProperty("level").GetString() switch
            {
                "city" => area.GetProperty("adcode").GetInt32(),
                "district" => area.GetProperty("parent").GetInt32(),
                _ => 0
            };
            result.Add(new(name, string.Join(" · ", path), y.GetDouble(), x.GetDouble(), mapCode));
        }
        return result.ToArray();
    }

    private static WeatherStation[] ParseStations(JsonElement root)
    {
        var result = new List<WeatherStation>();
        foreach (var row in root.GetProperty("data").GetProperty("city").EnumerateArray())
        {
            if (row.GetArrayLength() < 6 || row[0].ValueKind != JsonValueKind.String ||
                row[1].ValueKind != JsonValueKind.String || row[4].ValueKind != JsonValueKind.Number ||
                row[5].ValueKind != JsonValueKind.Number) continue;
            result.Add(new(row[0].GetString()!, row[1].GetString()!, row[4].GetDouble(), row[5].GetDouble()));
        }
        return result.ToArray();
    }

    private static string Compact(string name) => Regex.Replace(name, @"[\s·，,、/]+", "");
    private static string Short(string name) => Regex.Replace(name, "[省市区县]", "");

    internal static async Task<WeatherPlace[]> SearchAsync(string input, CancellationToken ct)
    {
        string text = input.Trim();
        if (text.Length == 0 || text.Length > 80) return [];
        if (Regex.IsMatch(text, @"^[+\-\d.\s,，]+$") && Regex.IsMatch(text, @"[,，\s]"))
        {
            var parts = Regex.Split(text, @"[,，\s]+");
            if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)) return [];
            var point = new WeatherPlace("自选位置", FormattableString.Invariant($"坐标 · {lat:0.####}, {lon:0.####}"), lat, lon);
            return point.Valid ? [point] : [];
        }
        string query = Compact(text), shortQuery = Short(query);
        if (query.Length == 0) return [];
        if (Regex.IsMatch(query, @"[\u3400-\u9fff]"))
        {
            await EnsureIndexesAsync(ct);
            ct.ThrowIfCancellationRequested();
            int Score(WeatherPlace p)
            {
                if (p.Name == query) return 0;
                var full = Compact(p.FullName);
                if (full.EndsWith(query, StringComparison.Ordinal)) return 1;
                if (shortQuery.Length < 2) return 99;
                if (Short(p.Name) == shortQuery) return 2;
                if (Short(full).EndsWith(shortQuery, StringComparison.Ordinal)) return 3;
                return p.Name.StartsWith(query, StringComparison.Ordinal) ? 4 : 99;
            }
            var matched = _areas.Select(p => (place: p, score: Score(p))).Where(x => x.score < 99)
                .OrderBy(x => x.score).ThenBy(x => x.place.FullName.Length).ToArray();
            if (matched.Length > 0)
            {
                int limit = matched[0].score <= 1 ? 1 : 4;
                return matched.Where(x => x.score <= limit).Take(20).Select(x => x.place).ToArray();
            }
        }

        var url = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(text) +
            "&count=12&language=zh";
        using var doc = await FetchAsync(url, ct);
        if (doc == null) throw new HttpRequestException();
        if (!doc.RootElement.TryGetProperty("results", out var list)) return [];
        var found = new List<WeatherPlace>();
        foreach (var r in list.EnumerateArray())
        {
            string? Get(string key) => r.TryGetProperty(key, out var e) ? e.GetString() : null;
            if (Get("name") is not { } name) continue;
            var path = new[] { Get("country"), Get("admin1"), Get("admin2"), Get("admin3"), name };
            var p = new WeatherPlace(name, string.Join(" · ", path.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()),
                r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
            if (p.Valid) found.Add(p);
        }
        return found.ToArray();
    }

    private static double Distance(double lat1, double lon1, double lat2, double lon2)
    {
        const double rad = Math.PI / 180;
        var a = Math.Pow(Math.Sin((lat2 - lat1) * rad / 2), 2) +
            Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * Math.Pow(Math.Sin((lon2 - lon1) * rad / 2), 2);
        return 12742 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }

    // Use the closest administrative centre only to choose a public city map. Resolve the
    // district locally against the polygons; a neighbouring district's centre can be closer.
    private static async Task<WeatherPlace> LabelAsync(WeatherPlace point, CancellationToken ct)
    {
        var nearest = _areas.Where(a => a.MapCode > 0).MinBy(a => Distance(point.Lat, point.Lon, a.Lat, a.Lon));
        if (nearest == null || Distance(point.Lat, point.Lon, nearest.Lat, nearest.Lon) > 60) return point;
        int code = nearest.MapCode;
        try
        {
            var map = _lastMap;
            if (map?.Code != code)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var doc = await FetchAsync($"https://geo.datav.aliyun.com/areas_v3/bound/geojson?code={code}_full",
                    timeout.Token);
                if (doc?.RootElement.TryGetProperty("features", out var features) == true)
                    _lastMap = map = new(code, features.Clone());
            }
            if (map?.Code == code)
            {
                foreach (var feature in map.Features.EnumerateArray())
                {
                    var geo = feature.GetProperty("geometry");
                    var coordinates = geo.GetProperty("coordinates");
                    bool inside = geo.GetProperty("type").GetString() switch
                    {
                        "MultiPolygon" => coordinates.EnumerateArray().Any(InPolygon),
                        "Polygon" => InPolygon(coordinates),
                        _ => false
                    };
                    if (!inside) continue;
                    string? district = feature.GetProperty("properties").GetProperty("name").GetString();
                    var area = _areas.FirstOrDefault(a => a.MapCode == code && a.Name == district);
                    if (area != null)
                        return point with { Name = area.Name, FullName = $"{area.FullName} · {point.FullName}" };
                }
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { /* Labels are optional. */ }
        return point with { Name = nearest.Name + "附近", FullName = $"{nearest.FullName} 附近 · {point.FullName}" };

        bool InPolygon(JsonElement polygon)
        {
            bool inside = false;
            foreach (var ring in polygon.EnumerateArray())
            {
                if (ring.GetArrayLength() < 3) continue;
                var prev = ring[ring.GetArrayLength() - 1];
                double x0 = prev[0].GetDouble(), y0 = prev[1].GetDouble();
                foreach (var vertex in ring.EnumerateArray())
                {
                    double x = vertex[0].GetDouble(), y = vertex[1].GetDouble();
                    if ((y > point.Lat) != (y0 > point.Lat) &&
                        point.Lon < (x0 - x) * (point.Lat - y) / (y0 - y) + x)
                        inside = !inside;
                    x0 = x; y0 = y;
                }
            }
            return inside;
        }
    }

    private static async Task<(WeatherPlace? Place, string Source)> AutomaticAsync(CancellationToken ct)
    {
        try
        {
            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.High };
            var fix = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(8))
                .AsTask(ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
            var c = fix.Coordinate;
            var point = c.Point.Position;
            if (DateTimeOffset.UtcNow - c.Timestamp < TimeSpan.FromMinutes(10) && c.Accuracy <= 30000 &&
                c.PositionSource != PositionSource.Default)
            {
                string source = c.PositionSource switch
                {
                    PositionSource.WiFi => "Wi-Fi",
                    PositionSource.Satellite => "卫星",
                    PositionSource.Cellular => "蜂窝网络",
                    PositionSource.IPAddress => "IP 估算",
                    _ => "系统定位"
                };
                return (new("当前位置", $"Windows {source} · 估计误差 {c.Accuracy:0} 米",
                    point.Latitude, point.Longitude), source);
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { /* Location may be disabled. */ }
        ct.ThrowIfCancellationRequested();
        using var local = await FetchAsync("https://weather.cma.cn/api/location", ct);
        if (local != null && local.RootElement.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Object && data.TryGetProperty("station", out var s) &&
            s.ValueKind == JsonValueKind.Object && s.TryGetProperty("stationName", out var name) &&
            s.TryGetProperty("latitude", out var lat) && s.TryGetProperty("longitude", out var lon) &&
            lat.ValueKind == JsonValueKind.Number && lon.ValueKind == JsonValueKind.Number)
        {
            var p = new WeatherPlace(name.GetString()!, "网络出口附近 · " + name.GetString(), lat.GetDouble(), lon.GetDouble());
            if (p.Valid) return (p, "IP 估算");
        }
        using var ip = await FetchAsync("https://ipinfo.io/json", ct);
        if (ip != null && ip.RootElement.TryGetProperty("loc", out var loc) &&
            loc.GetString()?.Split(',') is [var y, var x] &&
            double.TryParse(y, CultureInfo.InvariantCulture, out var lat2) &&
            double.TryParse(x, CultureInfo.InvariantCulture, out var lon2))
        {
            var city = ip.RootElement.TryGetProperty("city", out var v) ? v.GetString() : null;
            return (new(city ?? "当前位置", "网络出口附近 · " + city, lat2, lon2), "IP 估算");
        }
        return (null, "定位失败");
    }

    internal static async Task<WeatherPosition?> ResolveAsync(WeatherPlace? fixedPlace, CancellationToken ct)
    {
        var indexes = EnsureIndexesAsync(ct);
        var (place, source) = fixedPlace == null ? await AutomaticAsync(ct) : (fixedPlace, "固定");
        await indexes;
        ct.ThrowIfCancellationRequested();
        if (place is not { Valid: true }) return null;
        if (fixedPlace == null && place.Name == "当前位置") place = await LabelAsync(place, ct);
        var station = _stations.MinBy(s => Distance(place.Lat, place.Lon, s.Lat, s.Lon));
        double km = station == null ? double.MaxValue : Distance(place.Lat, place.Lon, station.Lat, station.Lon);
        return new(place, source, km <= 20 ? station : null, km);
    }
}
