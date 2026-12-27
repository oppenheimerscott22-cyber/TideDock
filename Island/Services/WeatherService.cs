using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AI_Island.Services;

internal sealed record WeatherReading(WeatherPosition Position, DateTimeOffset Time, double Temperature,
    double? Feels, double? Humidity, double? Wind, string Direction, string Icon, string Sky, bool Observed)
{
    public string Compact => $"{Position.Place.Name} {Temperature:0.#}° {Sky}".TrimEnd();

    public string Details => string.Join("　", new[]
    {
        Feels is { } t ? $"体感 {t:0.#}°" : null,
        Humidity is { } h ? $"湿度 {h:0}%" : null,
        Wind is { } w ? $"{(Direction.Length > 0 ? Direction : "风速")} {w:0.#} m/s" : null
    }.OfType<string>());

    public string Source => Observed ? $"{Position.Station!.Name}站实测" : "网格预报";
    public string Explanation => $"{Position.Place.FullName}\n" +
        (Observed ? $"中国气象局 · {Position.Station!.Name}站，距所选位置约 {Position.Km:0.#} km\n" : "") +
        (Observed && Sky.Length == 0 ? "" : "Open-Meteo · " + (Observed ? "天气现象" : "当前时段网格预报") + "\n") +
        $"数据时间 {Time.LocalDateTime:MM-dd HH:mm}（本机时间）";
}

internal static class WeatherService
{
    private sealed record Settings(bool Auto, WeatherPlace? LastManual);
    private sealed record Sample(DateTimeOffset Time, double Temperature, double? Feels, double? Humidity,
        double? Wind, string Direction, int? WeatherCode, bool Day);

    private static readonly string SettingsPath = Path.Combine(WeatherPlaces.Folder, "weather-settings.json");
    private static Settings _settings = new(true, null);
    private static DispatcherTimer? _timer;
    private static CancellationTokenSource? _request;
    private static DateTimeOffset _refreshAt;
    private static DateTimeOffset _lastAttempt;
    private static DateTimeOffset? _networkChanged;
    public static event Action? Changed;
    public static bool Automatic => _settings.Auto;
    public static WeatherPlace? LastManual => _settings.LastManual;
    public static string? SavedName => LastManual?.Name ?? ConfigService.Get("weatherCity");
    public static WeatherReading? Current { get; private set; }
    public static bool Refreshing => _request != null;
    public static string? Error { get; private set; }
    public static string Mode => Automatic ? "自动" : "固定";
    public static string Display => Current is { } current
        ? (Error == null ? "" : "上次 · ") + current.Compact : "";

    public static void Start()
    {
        if (_timer != null) return;
        try
        {
            if (File.Exists(SettingsPath) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath))
                is { } saved && (saved.LastManual is { Valid: true } || (saved.Auto && saved.LastManual == null)))
                _settings = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += Tick;
        _timer.Start();
        NetworkChange.NetworkAddressChanged += NetworkChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        _ = RefreshAsync();
    }

    public static void Stop()
    {
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        SystemEvents.PowerModeChanged -= PowerChanged;
        _timer?.Stop();
        _timer = null;
        _request?.Cancel();
        _request = null;
        Current=null;Error=null;Changed?.Invoke();
    }

    private static void NetworkChanged(object? sender, EventArgs e)
    {
        _timer?.Dispatcher.InvokeAsync(() =>
        {
            if (Automatic || Error != null) _networkChanged = DateTimeOffset.UtcNow;
        });
    }

    private static void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            _timer?.Dispatcher.InvokeAsync(() => _refreshAt = DateTimeOffset.MinValue);
    }

    private static void Tick(object? sender, EventArgs e)
    {
        var now = DateTimeOffset.UtcNow;
        if (!Refreshing && (now >= _refreshAt || (_networkChanged is { } changed &&
            now - changed >= TimeSpan.FromSeconds(4) && now - _lastAttempt >= TimeSpan.FromSeconds(30))))
            _ = RefreshAsync();
    }

    // A fixed place retains the chosen coordinates, not just a possibly ambiguous city name.
    // In automatic mode we keep only the previous manual selection, not device coordinates.
    public static bool Select(WeatherPlace? place)
    {
        if (place != null && !place.Valid) return false;
        var next = new Settings(place == null, place ?? LastManual);
        try
        {
            Directory.CreateDirectory(WeatherPlaces.Folder);
            var temp = SettingsPath + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next));
            File.Move(temp, SettingsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        _settings = next;
        _request?.Cancel();
        _request = null;
        Current = null;
        Error = null;
        _ = RefreshAsync();
        return true;
    }

    public static async Task RefreshAsync()
    {
        if (!SuiteLink.Weather || Refreshing) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        _request = request;
        _lastAttempt = DateTimeOffset.UtcNow;
        _networkChanged = null;
        var fixedPlace = Automatic ? null : LastManual;
        Changed?.Invoke();
        try
        {
            var (position, reading) = await Task.Run(async () =>
            {
                var pos = await WeatherPlaces.ResolveAsync(fixedPlace, request.Token);
                return (pos, pos == null ? null : await ReadWeatherAsync(pos, request.Token));
            });
            if (_request != request) return;
            if (reading != null)
            {
                Current = reading;
                Error = null;
                App.Log($"weather: {Mode} {position!.Source}, {(reading.Observed ? "station" : "grid")}, data={reading.Time.LocalDateTime:HH:mm}");
            }
            else
            {
                if (position != null && Current?.Position.Place is { } last &&
                    (last.Name != position.Place.Name || Math.Abs(last.Lat - position.Place.Lat) > 0.03 ||
                     Math.Abs(last.Lon - position.Place.Lon) > 0.03))
                    Current = null;
                Error = position == null ? "定位失败，请选择地区" : "天气暂不可用";
            }
        }
        catch (Exception ex)
        {
            if (_request != request) return;
            Error = "更新失败";
            App.Log($"weather: refresh unavailable ({ex.GetType().Name})");
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                var now = DateTimeOffset.UtcNow;
                if (Error != null && Current != null && now - Current.Time > TimeSpan.FromHours(2)) Current = null;
                _refreshAt = now.AddMinutes(Error == null ? 10 : 2);
                Changed?.Invoke();
            }
        }
    }

    private static async Task<WeatherReading?> ReadWeatherAsync(WeatherPosition pos, CancellationToken ct)
    {
        // The station request uses a public station ID. Round the device coordinates before
        // requesting model data; the grid is much coarser than a device's location fix.
        string url = FormattableString.Invariant(
            $"https://api.open-meteo.com/v1/forecast?latitude={pos.Place.Lat:0.00}&longitude={pos.Place.Lon:0.00}") +
            "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
            "&timezone=auto&wind_speed_unit=ms&timeformat=unixtime";
        var grid = GetSampleAsync(url, null, ct);
        var station = pos.Station == null ? Task.FromResult<Sample?>(null)
            : GetSampleAsync("https://weather.cma.cn/api/now/" + pos.Station.Id, pos.Station.Id, ct);
        await Task.WhenAll(station, grid);
        var observed = await station;
        var model = await grid;
        if ((observed ?? model) is not { } sample) return null;
        var (icon, sky) = Sky(model?.WeatherCode, model?.Day ?? true);
        return new(pos, sample.Time, sample.Temperature, sample.Feels, sample.Humidity,
            sample.Wind, sample.Direction, icon, sky, observed != null);
    }

    private static async Task<Sample?> GetSampleAsync(string url, string? stationId, CancellationToken ct)
    {
        using var doc = await WeatherPlaces.FetchAsync(url, ct);
        if (doc == null) return null;
        try { return ParseSample(doc.RootElement, stationId, DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        { return null; }
    }

    private static Sample? ParseSample(JsonElement root, string? stationId, DateTimeOffset now)
    {
        bool station = stationId != null;
        JsonElement data;
        DateTimeOffset time;
        if (station)
        {
            var response = root.GetProperty("data");
            if (response.GetProperty("location").GetProperty("id").GetString() != stationId ||
                !DateTime.TryParseExact(response.GetProperty("lastUpdate").GetString(),
                    ["yyyy/MM/dd HH:mm", "yyyy-MM-dd HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var local)) return null;
            time = new DateTimeOffset(local, TimeSpan.FromHours(8));
            data = response.GetProperty("now");
        }
        else
        {
            data = root.GetProperty("current");
            time = DateTimeOffset.FromUnixTimeSeconds(data.GetProperty("time").GetInt64());
        }
        if (time - now > TimeSpan.FromMinutes(5) || now - time > TimeSpan.FromMinutes(station ? 60 : 90))
            return null;
        double? Number(string key, double min, double max) =>
            data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out var n) && n >= min && n <= max ? n : null;

        if (Number(station ? "temperature" : "temperature_2m", -90, 65) is not { } temp) return null;
        var direction = data.TryGetProperty("windDirection", out var dir) && dir.ValueKind == JsonValueKind.String
            ? dir.GetString() : null;
        return new(time, temp, Number(station ? "feelst" : "apparent_temperature", -110, 90),
            Number(station ? "humidity" : "relative_humidity_2m", 0, 100),
            Number(station ? "windSpeed" : "wind_speed_10m", 0, 130),
            direction is null or "9999" or "-" ? "" : direction,
            (int?)Number("weather_code", 0, 99), Number("is_day", 0, 1) != 0);
    }

    private static (string Icon, string Text) Sky(int? code, bool day) => code switch
    {
        0 => (day ? "☀️" : "🌙", "晴"),
        1 => ("🌤️", "晴间多云"), 2 => ("⛅", "多云"), 3 => ("☁️", "阴"),
        45 or 48 => ("🌫️", "雾"), 51 or 53 or 55 => ("🌦️", "毛毛雨"),
        56 or 57 or 66 or 67 => ("🌧️", "冻雨"),
        61 => ("🌧️", "小雨"), 63 => ("🌧️", "中雨"), 65 => ("🌧️", "大雨"),
        71 => ("❄️", "小雪"), 73 => ("❄️", "中雪"), 75 => ("❄️", "大雪"),
        77 => ("❄️", "雪粒"), 80 or 81 or 82 => ("🌦️", "阵雨"), 85 or 86 => ("❄️", "阵雪"),
        95 => ("⛈️", "雷阵雨"), 96 or 99 => ("⛈️", "雷雨伴冰雹"), _ => ("🌡️", "")
    };
}
