using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GlassIsland;

/// <summary>Короткие подсказки в капсуле: погода скоро испортится, наушники подключены, заряд заканчивается.</summary>
public partial class IslandWindow
{
    private sealed record Hint(Func<UIElement> Icon, string Text, TimeSpan Time, DateTime Until);

    private static readonly TimeSpan Short = TimeSpan.FromSeconds(8), Long = TimeSpan.FromSeconds(20), WeatherTime = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SameWeather = TimeSpan.FromHours(6); // об одном и том же не чаще
    private static readonly Color Warning = Color.FromRgb(0xFF, 0xD3, 0x6B);

    private const int MaxName = 22;

    private readonly Queue<Hint> _hints = new();
    private readonly DispatcherTimer _hintTime = new();
    private readonly ChargeWatch _laptop = new();
    private readonly Dictionary<string, (PhoneState State, ChargeWatch Watch)> _headphones = [];
    private bool _hinting;
    private bool? _plugged, _pluggedNext; // питание от сети: показанное и увиденное в прошлую секунду
    private Headphones? _headphonesWatch;

    private void StartHints()
    {
        _hintTime.Tick += (_, _) => EndHint();
        _headphonesWatch = new Headphones();
        _headphonesWatch.Level += state => Dispatcher.BeginInvoke(() => OnHeadphones(state));
        _headphonesWatch.Gone += name => Dispatcher.BeginInvoke(() => { _headphones.Remove(name); ShowPhones(); });
        _headphonesWatch.Start();
        Closed += (_, _) => _headphonesWatch.Dispose();
    }

    private void AddHint(Func<UIElement> icon, string text, TimeSpan time, TimeSpan? fresh = null) =>
        _hints.Enqueue(new Hint(icon, text, time, DateTime.Now + (fresh ?? TimeSpan.FromMinutes(1))));

    /// <summary>Подсказки ждут, пока идёт игра или фильм на весь экран. Устаревшие не показываются.</summary>
    private void TickHints()
    {
        TickBattery();
        if (_hinting && _open) EndHint();
        while (!_hinting && !_overFullscreen && !_moving && _hints.TryDequeue(out var hint))
        {
            if (hint.Until < DateTime.Now) continue;
            if (_open) { ShowNotice(hint.Text); return; } // капсулы сейчас не видно
            _hinting = true;
            CompactHintIcon.Content = hint.Icon();
            CompactHintText.Text = hint.Text;
            CompactHint.Visibility = Visibility.Visible;
            _hintTime.Interval = hint.Time;
            _hintTime.Start();
            UpdateView();
        }
    }

    private void EndHint()
    {
        _hintTime.Stop();
        _hinting = false;
        CompactHint.Visibility = Visibility.Collapsed;
        UpdateView();
    }

    private TextBlock HintGlyph(string glyph, bool warning)
    {
        var icon = new TextBlock { Style = (Style)FindResource("Glyph"), Text = glyph, FontSize = 16 };
        icon.Foreground = warning ? new SolidColorBrush(Warning) : Brushes.White;
        return icon;
    }

    // ---------- Погода ----------

    private void CheckWeather()
    {
        if (_weather is not { } weather || !IsShown("weather") || !IsShown("rain") || WeatherAlert.Find(weather) is not { } alert) return;
        if (_settings.WeatherAlerts.TryGetValue(alert.Kind, out var last) && DateTime.Now - last < SameWeather && last <= DateTime.Now) return;
        _settings.WeatherAlerts[alert.Kind] = DateTime.Now;
        _settings.Save();
        AddHint(() => WeatherIcon.Create(alert.Code, true, 20), alert.Text, WeatherTime, TimeSpan.FromMinutes(40));
    }

    // ---------- Заряд ----------

    /// <summary>Значок батареи с делениями: в шрифте Windows они идут подряд.</summary>
    private static string BatteryGlyph(int percent, bool charging)
    {
        int step = Math.Clamp((int)Math.Round(percent / 10.0), 0, 10);
        return step == 10 ? charging ? "\uEA93" : "\uE83F" : ((char)((charging ? 0xE85A : 0xE850) + step)).ToString();
    }

    private void TickBattery()
    {
        if (SystemStats.Battery() is { } battery) OnBattery((int)Math.Round(battery.Charge * 100), battery.Charging);
    }

    private void OnBattery(int percent, bool charging)
    {
        // Старая батарея или разболтанный разъём дают ложные переключения, поэтому состояние должно продержаться секунду.
        bool steady = _pluggedNext == charging, shown = IsShown("battery");
        _pluggedNext = charging;
        if (!steady) return;
        bool low = _laptop.IsLow(percent, charging);
        if (_plugged is { } before && before != charging && !low && shown)
            AddHint(() => HintGlyph(BatteryGlyph(percent, charging), false), charging ? $"Зарядка подключена, {percent} %" : $"Работа от батареи, {percent} %", Short);
        _plugged = charging;
        if (low && shown) AddHint(() => HintGlyph(BatteryGlyph(percent, false), true), $"Осталось {percent} %, подключите зарядку", Long);
    }

    private void OnHeadphones(PhoneState state)
    {
        string name = state.Name;
        var watch = _headphones.TryGetValue(name, out var known) ? known.Watch : new ChargeWatch();
        _headphones[name] = (state, watch);
        ShowPhones();
        if (state.Percent is not { } percent) return;
        bool low = watch.IsLow(percent, state.Charging);
        if (!IsShown("battery")) return;
        if (name.Length > MaxName) name = name[..(MaxName - 1)].TrimEnd() + "…"; // иначе не поместится сам заряд
        if (low) AddHint(() => PhoneIcon.Create(state.Kind, 20, new SolidColorBrush(Warning)), $"{name}: осталось {percent} %", Long);
        else if (state.Connected) AddHint(() => PhoneIcon.Create(state.Kind, 20, Brushes.White), $"{name}: {percent} %", Short);
    }

    /// <summary>Значок и заряд наушников в капсуле и рядом с датой в карточке, пока они подключены.</summary>
    private void ShowPhones()
    {
        // Подключены двое: важнее тот, чей заряд известен и ниже.
        var state = IsShown("battery") ? _headphones.Values.Select(p => p.State).OrderBy(s => s.Percent ?? int.MaxValue).FirstOrDefault() : null;
        Fill(CompactPhones, CompactPhonesIcon, CompactPhonesText, CompactPhonesCharge);
        Fill(ExpandedPhones, ExpandedPhonesIcon, ExpandedPhonesText, ExpandedPhonesCharge);
        ExpandedPhones.ToolTip = state?.Name;
        UpdateClock(); // дата уступает место заряду

        void Fill(UIElement panel, ContentPresenter icon, TextBlock text, UIElement charge)
        {
            panel.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
            if (state is null) return;
            bool low = state.Percent <= 20 && !state.Charging;
            Brush ink = low ? new SolidColorBrush(Warning) : Brushes.White;
            icon.Content = PhoneIcon.Create(state.Kind, 19, ink);
            text.Text = state.Percent is { } percent ? $"{percent} %" : "";
            text.Foreground = ink;
            text.Visibility = state.Percent is null ? Visibility.Collapsed : Visibility.Visible;
            charge.Visibility = state.Charging ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
