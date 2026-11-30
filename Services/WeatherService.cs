using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Devices.Geolocation;

namespace DeskCraft.Services;

public sealed record WeatherCity(string Name, double Latitude, double Longitude);

public sealed class WeatherService : IDisposable
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1_000_000 };
    private readonly SettingsStore store;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(20) };
    private CancellationTokenSource? pending;
    private string configuration = "";
    private bool disposed;
    public string Text { get; private set; } = "天气未开启";
    public string Detail { get; private set; } = "";
    public event Action? Changed;

    public WeatherService(SettingsStore store)
    {
        this.store = store;
        timer.Tick += async (_, _) => await RefreshAsync();
    }

    public void Configure()
    {
        var value = store.Snapshot();
        string key = $"{value.ShowWeather}|{value.WeatherLocationMode}|{value.WeatherLatitude}|{value.WeatherLongitude}|{value.WeatherCity}";
        if (configuration == key) return;
        configuration = key;
        pending?.Cancel();
        timer.Stop();
        if (value.ShowWeather) { timer.Start(); _ = RefreshAsync(); }
        else { Text = "天气未开启"; Detail = ""; Changed?.Invoke(); }
    }

    public async Task RefreshAsync()
    {
        if (disposed || !store.Snapshot().ShowWeather) return;
        pending?.Cancel();
        using var request = new CancellationTokenSource();
        pending = request;
        CancellationToken token = request.Token;
        var settings = store.Snapshot();
        Text = "◌ 获取天气…";
        Detail = "正在获取位置与天气";
        Changed?.Invoke();
        try
        {
            double latitude, longitude;
            string place;
            if (settings.WeatherLocationMode == "System")
            {
                // Called from the UI thread. Windows owns the location permission flow.
                var access = await Geolocator.RequestAccessAsync().AsTask(token);
                if (access != GeolocationAccessStatus.Allowed)
                    throw new InvalidOperationException("系统定位不可用，请在 Windows 隐私设置中允许定位，或改用手动城市。");
                var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
                var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(20)).AsTask(token);
                latitude = position.Coordinate.Point.Position.Latitude;
                longitude = position.Coordinate.Point.Position.Longitude;
                place = "当前位置";
                // Windows supplies coordinates; avoid sending precise location or requesting a separate reverse-geocoding service.
                latitude = Math.Round(latitude, 2);
                longitude = Math.Round(longitude, 2);
            }
            else
            {
                if (settings.WeatherLatitude is not double lat || settings.WeatherLongitude is not double lon)
                    throw new InvalidOperationException("请先搜索并选择天气城市。");
                latitude = lat; longitude = lon; place = settings.WeatherCity;
            }
            string query = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&current=temperature_2m,weather_code,is_day&timezone=auto");
            using var json = JsonDocument.Parse(await Client.GetStringAsync(query, token));
            var current = json.RootElement.GetProperty("current");
            double temperature = current.GetProperty("temperature_2m").GetDouble();
            int code = current.GetProperty("weather_code").GetInt32();
            bool day = current.GetProperty("is_day").GetInt32() == 1;
            var (icon, description) = Describe(code, day);
            token.ThrowIfCancellationRequested();
            Text = $"{icon} {temperature:0}°  {description}";
            Detail = $"{place} · {description} · {DateTime.Now:HH:mm} 更新\n天气数据：Open-Meteo";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception exception)
        {
            if (token.IsCancellationRequested) return;
            Text = "☁ 天气暂不可用";
            Detail = exception is InvalidOperationException ? exception.Message : "无法获取天气，请检查网络或系统定位，稍后会自动重试。";
        }
        finally { if (ReferenceEquals(pending, request)) pending = null; }
        if (!disposed) Changed?.Invoke();
    }

    public static async Task<IReadOnlyList<WeatherCity>> SearchAsync(string name, CancellationToken token)
    {
        name = name.Trim();
        if (name.Length is < 2 or > 100) throw new ArgumentException("请输入 2–100 个字符的城市名称。");
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=10&language=zh&format=json&name=" + Uri.EscapeDataString(name);
        using var json = JsonDocument.Parse(await Client.GetStringAsync(url, token));
        var cities = new List<WeatherCity>();
        if (!json.RootElement.TryGetProperty("results", out var results)) return cities;
        foreach (var city in results.EnumerateArray())
        {
            string label = city.GetProperty("name").GetString() ?? "";
            if (city.TryGetProperty("admin1", out var area)) label += " · " + area.GetString();
            if (city.TryGetProperty("country", out var country)) label += " · " + country.GetString();
            cities.Add(new WeatherCity(label, city.GetProperty("latitude").GetDouble(), city.GetProperty("longitude").GetDouble()));
        }
        return cities;
    }

    private static (string Icon, string Description) Describe(int code, bool day) => code switch
    {
        0 => (day ? "☀" : "☾", "晴"),
        1 or 2 => (day ? "🌤" : "☁", "多云"),
        3 => ("☁", "阴"),
        45 or 48 => ("🌫", "雾"),
        51 or 53 or 55 => ("🌦", "毛毛雨"),
        56 or 57 or 66 or 67 => ("🌧", "冻雨"),
        61 or 63 or 65 => ("🌧", "雨"),
        71 or 73 or 75 or 77 or 85 or 86 => ("❄", "雪"),
        80 or 81 or 82 => ("🌦", "阵雨"),
        95 => ("⛈", "雷雨"),
        96 or 99 => ("⛈", "雷雨冰雹"),
        _ => ("☁", "未知天气")
    };

    public void Dispose() { disposed = true; timer.Stop(); pending?.Cancel(); }
}
