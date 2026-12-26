using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Calendar = Ical.Net.Calendar;

namespace GlassIsland;

public sealed record City(string Name, double Latitude, double Longitude);
/// <param name="Hours">Ближайшие часы по времени города. Rain: вероятность осадков в процентах.</param>
public sealed record WeatherNow(double Temperature, double FeelsLike, int Code, int Rain, DateTime At, List<(DateTime Day, int Code, double Max, double Min)> Days,
    bool IsDay, double Wind, int Humidity, List<(DateTime Time, int Code, double Temperature, bool IsDay, int Rain)> Hours)
{
    public static string Degrees(double value)
    {
        int rounded = (int)Math.Round(value);
        return rounded < 0 ? $"−{-rounded}°" : $"{rounded}°";
    }

    public static (string Text, string Icon) Describe(int code) => code switch
    {
        0 => ("Ясно", "☀"),
        1 or 2 => ("Малооблачно", "⛅"),
        3 => ("Облачно", "☁"),
        45 or 48 => ("Туман", "🌫"),
        >= 51 and <= 57 => ("Морось", "🌦"),
        >= 61 and <= 67 => ("Дождь", "🌧"),
        >= 71 and <= 77 => ("Снег", "🌨"),
        >= 80 and <= 82 => ("Ливень", "🌧"),
        85 or 86 => ("Снегопад", "🌨"),
        >= 95 => ("Гроза", "⛈"),
        _ => ("Погода", "☁"),
    };
}

/// <summary>Погода от Open-Meteo. Ключ не нужен, туда уходят только координаты выбранного города.</summary>
public sealed class WeatherClient(HttpClient http)
{
    /// <summary>Подходящие города. Region помогает отличить тёзок.</summary>
    public async Task<List<(City City, string Region)>> FindCitiesAsync(string name)
    {
        using var json = await GetAsync($"https://geocoding-api.open-meteo.com/v1/search?count=5&language=ru&name={Uri.EscapeDataString(name)}");
        if (!json.RootElement.TryGetProperty("results", out var results)) return [];
        static string Text(JsonElement e, string field) => e.TryGetProperty(field, out var v) ? v.GetString() ?? "" : "";
        return [.. results.EnumerateArray().Select(e =>
        {
            string country = Text(e, "country"), city = Text(e, "name");
            return (new City(country == "" ? city : $"{city}, {country}", e.GetProperty("latitude").GetDouble(), e.GetProperty("longitude").GetDouble()), Text(e, "admin1"));
        })];
    }

    public async Task<WeatherNow> GetAsync(City city)
    {
        // Двух цифр после точки (около километра) достаточно для погоды.
        string at = string.Create(CultureInfo.InvariantCulture, $"latitude={city.Latitude:F2}&longitude={city.Longitude:F2}");
        using var json = await GetAsync($"https://api.open-meteo.com/v1/forecast?{at}&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m,relative_humidity_2m&hourly=temperature_2m,weather_code,is_day,precipitation_probability&wind_speed_unit=ms&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=6");
        var now = json.RootElement.GetProperty("current");
        var daily = json.RootElement.GetProperty("daily");
        var hourly = json.RootElement.GetProperty("hourly");
        static double Number(JsonElement v) => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        double Day(string field, int i) => Number(daily.GetProperty(field)[i]);
        double Hour(string field, int i) => Number(hourly.GetProperty(field)[i]);
        var time = DateTime.Parse(now.GetProperty("time").GetString()!, CultureInfo.InvariantCulture);
        var hours = Enumerable.Range(0, hourly.GetProperty("time").GetArrayLength())
            .Select(i => (Time: DateTime.Parse(hourly.GetProperty("time")[i].GetString()!, CultureInfo.InvariantCulture), Code: (int)Hour("weather_code", i), Temperature: Hour("temperature_2m", i), IsDay: Hour("is_day", i) > 0, Rain: (int)Hour("precipitation_probability", i)))
            .Where(h => h.Time > time && h.Time <= time.AddHours(24)).ToList();
        var days = Enumerable.Range(0, daily.GetProperty("time").GetArrayLength())
            .Select(i => (DateTime.Parse(daily.GetProperty("time")[i].GetString()!, CultureInfo.InvariantCulture), (int)Day("weather_code", i), Day("temperature_2m_max", i), Day("temperature_2m_min", i))).ToList();
        return new WeatherNow(now.GetProperty("temperature_2m").GetDouble(), now.GetProperty("apparent_temperature").GetDouble(),
            now.GetProperty("weather_code").GetInt32(), (int)Day("precipitation_probability_max", 0), DateTime.Now, days,
            Number(now.GetProperty("is_day")) > 0, Number(now.GetProperty("wind_speed_10m")), (int)Number(now.GetProperty("relative_humidity_2m")), hours);
    }

    private async Task<JsonDocument> GetAsync(string url)
    {
        await using var stream = await http.GetStreamAsync(url);
        return await JsonDocument.ParseAsync(stream);
    }
}

/// <param name="Synced">Строки со временем; пусто, если известен только обычный текст.</param>
public sealed record Lyrics(List<(TimeSpan At, string Text)> Synced, string Plain)
{
    public int IndexAt(TimeSpan position) => Synced.FindLastIndex(l => l.At <= position);
}

/// <summary>Тексты песен из открытой базы LRCLIB. Запрос уходит, только когда текст открыли.</summary>
public sealed partial class LyricsClient(HttpClient http)
{
    private (string Key, Lyrics? Value)? _last;

    public async Task<Lyrics?> FindAsync(string title, string artist, TimeSpan? length)
    {
        string key = $"{artist}\n{title}";
        if (_last is { } last && last.Key == key) return last.Value;
        var (cleanTitle, cleanArtist) = Clean(title, artist);
        string url = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(cleanTitle)}";
        if (cleanArtist != "") url += $"&artist_name={Uri.EscapeDataString(cleanArtist)}";
        await using var stream = await http.GetStreamAsync(url);
        using var json = await JsonDocument.ParseAsync(stream);

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        // У песни бывает несколько версий: берём ту, что совпала по длине, лучше со временем строк.
        var best = json.RootElement.EnumerateArray()
            .Select(e => (Synced: Text(e, "syncedLyrics"), Plain: Text(e, "plainLyrics"),
                Gap: length is { } l && e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? Math.Abs(d.GetDouble() - l.TotalSeconds) : 0))
            .Where(e => e.Synced != "" || e.Plain != "")
            .OrderBy(e => e.Gap > 5).ThenBy(e => e.Synced == "").ThenBy(e => e.Gap).FirstOrDefault();
        // Другая длина значит другую запись: время строк к ней не подойдёт.
        var found = best == default ? null : new Lyrics(best.Gap <= 5 ? Parse(best.Synced) : [], best.Plain != "" ? best.Plain : Stamp().Replace(best.Synced, ""));
        _last = (key, found);
        return found;
    }

    /// <summary>Приводит названия роликов YouTube к виду «песня» и «исполнитель».</summary>
    public static (string Title, string Artist) Clean(string title, string artist)
    {
        title = Noise().Replace(title, "").Trim();
        artist = artist.Split(',')[0].Replace(" - Topic", "").Trim();
        int dash = title.IndexOf(" - ", StringComparison.Ordinal);
        if (dash < 0) dash = title.IndexOf(" — ", StringComparison.Ordinal);
        if (dash > 0) (artist, title) = (title[..dash].Trim(), title[(dash + 3)..].Trim());
        return (title, artist);
    }

    public static List<(TimeSpan At, string Text)> Parse(string lrc)
    {
        var lines = new List<(TimeSpan At, string Text)>();
        foreach (string line in lrc.Split('\n'))
        {
            string text = Stamp().Replace(line, "").Trim();
            foreach (Match m in Stamp().Matches(line))
                lines.Add((TimeSpan.FromSeconds(int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)), text));
        }
        return [.. lines.OrderBy(l => l.At)];
    }

    [GeneratedRegex(@"\[(\d+):(\d+(?:\.\d+)?)\]")] private static partial Regex Stamp();
    [GeneratedRegex(@"\s*[\(\[][^\)\]]*(official|video|audio|lyric|клип|текст|премьера|live|remaster|4k|hd)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)] private static partial Regex Noise();
}

public sealed record CalendarItem(string Title, DateTime Start, DateTime End, bool AllDay, Uri? Join);

/// <summary>Ближайшие события из календаря по секретной ссылке iCal. Ссылка хранится зашифрованной.</summary>
public sealed partial class CalendarClient(HttpClient http, string storePath)
{
    private string? _text; // последний загруженный календарь: месяцы листаются без новых запросов

    public string? Address { get; private set; }

    public void Load()
    {
        try
        {
            if (File.Exists(storePath)) Address = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(storePath), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { Settings.Log(e); }
    }

    /// <summary>Проверяет ссылку и сохраняет её. Об ошибке сети или чужом формате сообщает исключением.</summary>
    public async Task<List<CalendarItem>> ConnectAsync(string address)
    {
        var items = await GetAsync(address);
        Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
        File.WriteAllBytes(storePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(address), null, DataProtectionScope.CurrentUser));
        Address = address;
        return items;
    }

    public void Disconnect()
    {
        Address = _text = null;
        File.Delete(storePath);
    }

    public async Task<List<CalendarItem>> GetAsync(string address)
    {
        string text = await DownloadAsync(address);
        return await Task.Run(() => Read(text, DateTime.UtcNow)); // большой календарь разбирается заметное время
    }

    /// <summary>Все события между двумя местными датами, включая прошедшие.</summary>
    public async Task<List<CalendarItem>> GetRangeAsync(DateTime from, DateTime to)
    {
        if (Address is not { } address) return [];
        string text = _text ?? await DownloadAsync(address);
        return await Task.Run(() => Read(text, from.ToUniversalTime(), to.ToUniversalTime()));
    }

    private async Task<string> DownloadAsync(string address)
    {
        if (address.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) address = "https://" + address[9..];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) throw new FormatException("Нужна ссылка, которая начинается с https://");
        string text = await http.GetStringAsync(uri);
        if (!text.Contains("BEGIN:VCALENDAR", StringComparison.Ordinal)) throw new FormatException("По этой ссылке открывается не календарь. Нужен адрес в формате iCal");
        return _text = text;
    }

    public static List<CalendarItem> Read(string text, DateTime nowUtc, DateTime? untilUtc = null)
    {
        var until = untilUtc ?? nowUtc.AddDays(2);
        var calendar = Calendar.Load(text) ?? throw new FormatException("Календарь пуст или повреждён");
        var items = new List<CalendarItem>();
        foreach (var occurrence in calendar.GetOccurrences<CalendarEvent>(new CalDateTime(nowUtc.AddDays(-1), "UTC")).TakeWhile(o => o.Period.StartTime.AsUtc < until))
        {
            if (occurrence.Source is not CalendarEvent source || source.Status == "CANCELLED") continue;
            bool allDay = !occurrence.Period.StartTime.HasTime;
            var start = allDay ? occurrence.Period.StartTime.Value.Date : occurrence.Period.StartTime.AsUtc.ToLocalTime();
            var end = occurrence.Period.EffectiveEndTime is not { } e ? start : allDay ? e.Value.Date : e.AsUtc.ToLocalTime();
            if (end <= nowUtc.ToLocalTime()) continue;
            items.Add(new CalendarItem(source.Summary is { Length: > 0 } title ? title : "Без названия", start, end, allDay, FindLink(source)));
        }
        return [.. items.OrderBy(i => i.Start)];
    }

    private static Uri? FindLink(CalendarEvent source)
    {
        string text = $"{source.Location} {source.Url} {source.Description} {string.Join(' ', source.Properties.Where(p => p.Name.StartsWith("X-", StringComparison.Ordinal)).Select(p => p.Value))}";
        // Только известные сервисы звонков: кнопка не должна открывать произвольный адрес из чужого приглашения.
        return MeetingLink().Match(text) is { Success: true } m && Uri.TryCreate(m.Value, UriKind.Absolute, out var uri) ? uri : null;
    }

    [GeneratedRegex(@"https://(?:meet\.google\.com|(?:[\w-]+\.)?zoom\.us|teams\.microsoft\.com|teams\.live\.com|telemost\.yandex\.ru|(?:[\w-]+\.)?webex\.com)/[^\s""<>\\]+", RegexOptions.IgnoreCase)]
    private static partial Regex MeetingLink();
}
