namespace GlassIsland;

/// <param name="Kind">Повод: о нём не напоминают слишком часто.</param>
/// <param name="Code">Код погоды для значка.</param>
public sealed record WeatherAlert(string Kind, string Text, int Code)
{
    private const int LikelyRain = 50, BigChange = 6, Evening = 18;

    /// <summary>О чём стоит предупредить по этому прогнозу. Всё время здесь по часам города.</summary>
    public static WeatherAlert? Find(WeatherNow weather)
    {
        if (weather.Hours.Count == 0) return null;
        // Осадки в ближайшие два часа, если сейчас сухо. Гроза и лёд важны, даже если дождь уже идёт.
        foreach (var hour in weather.Hours.Take(2))
        {
            if (hour.Rain < LikelyRain || KindOf(hour.Code) is not { } kind) continue;
            if (KindOf(weather.Code) is { } now && (now == kind || kind == "wet")) continue;
            string what = kind == "ice" ? "ледяной дождь, будет скользко" : WeatherNow.Describe(hour.Code).Text.ToLowerInvariant();
            return new WeatherAlert(kind, $"Около {hour.Time:HH:mm} ожидается {what}", hour.Code);
        }

        // Вечером, если завтра заметно теплее или холоднее. Просто мороз зимой не новость.
        if (weather.Hours[0].Time.AddHours(-1) is var local && local.Hour >= Evening && weather.Days.Find(d => d.Day == local.Date) is { Day.Year: > 1 } today
            && weather.Days.Find(d => d.Day == local.Date.AddDays(1)) is { Day.Year: > 1 } next)
        {
            int change = (int)Math.Round(next.Max - today.Max);
            if (Math.Abs(change) >= BigChange)
                return new WeatherAlert("change", $"Завтра {(change < 0 ? "холоднее" : "теплее")} на {Math.Abs(change)}°: от {WeatherNow.Degrees(next.Min)} до {WeatherNow.Degrees(next.Max)}", next.Code);
        }
        return null;
    }

    private static string? KindOf(int code) => code switch
    {
        56 or 57 or 66 or 67 => "ice",
        >= 95 => "storm",
        >= 51 => "wet",
        _ => null,
    };
}

/// <summary>Решает, когда заряд пора показать: при подключении и когда он опустился до порога.</summary>
public sealed class ChargeWatch
{
    private static readonly int[] Limits = [20, 10];

    private int _warned = int.MaxValue; // самый низкий порог, о котором уже сказано

    /// <summary>true, если заряд только что опустился до очередного порога.</summary>
    public bool IsLow(int percent, bool charging)
    {
        // Запас в пять процентов, чтобы дрожание около порога не повторяло предупреждение.
        if (charging || percent > Limits[0] + 5) { _warned = int.MaxValue; return false; }
        int limit = Limits.LastOrDefault(l => percent <= l);
        if (limit == 0 || limit >= _warned) return false;
        _warned = limit;
        return true;
    }
}
