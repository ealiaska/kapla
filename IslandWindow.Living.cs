using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace GlassIsland;

/// <summary>То, что оживляет виджет: эквалайзер, оттенок стекла по времени суток, дождь, свеча фокуса. И календарь на месяц.</summary>
public partial class IslandWindow
{
    private const double CandleLength = 150;

    private readonly SoundWave _wave = new();
    private Sparks? _sparks;
    private bool _burning; // свеча зажжена
    private bool _switching; // виджет раскрывается, закрывается или встаёт на место
    private DateTime _month, _day; // открытый месяц и выбранный в нём день
    private List<CalendarItem> _monthEvents = [];

    private void SetUpLiving()
    {
        CompactWave.Stroke = CardWave.Stroke = _accent;
        _wave.Changed += levels => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () => _sparks?.ShowLevels(levels));
        Closed += (_, _) => _wave.Dispose();
    }

    private bool IsShown(string key) => !_settings.Hidden.Contains(key);

    /// <summary>Человек изменил в меню, что показывать.</summary>
    public void UpdateParts()
    {
        UpdateTiles();
        UpdateWave();
        ShowPhones();
        ApplyTransparency();
    }

    // ---------- Эквалайзер ----------

    private void UpdateWave()
    {
        bool playing = IsShown("wave") && _media.Current is { IsPlaying: true } && !_media.IsRemote;
        CompactWave.Visibility = CardWave.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
        _wave.Run(playing && _view != View.Peek && !_overFullscreen);
    }

    // ---------- Дождь на стекле ----------

    private void UpdateRain()
    {
        bool raining = _weather is { Code: >= 51 and <= 67 or >= 80 and <= 82 or >= 95 };
        _glass.SetRain(raining && IsShown("live") && _transparent && SystemParameters.ClientAreaAnimation, (float)VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    // ---------- Свеча фокуса ----------

    /// <summary>Вместо цифр в капсуле горит свеча: чем меньше времени, тем она короче, а с ней и вся капсула.</summary>
    private void UpdateCandle(bool active, double share)
    {
        Candle.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        CompactFocusText.Visibility = _focusDone ? Visibility.Visible : Visibility.Collapsed;
        // Шаг в две точки, чтобы не перестраивать капсулу каждую секунду.
        Wax.Width = Math.Max(6, Math.Round(share * CandleLength / 2) * 2);
        bool lit = active && _focusEnd is not null;
        Candle.Opacity = lit ? 1 : 0.45; // на паузе свеча погасла
        Flame.Visibility = lit ? Visibility.Visible : Visibility.Hidden;
        _burning = lit;
        PlaceSparks();
    }

    // ---------- Движущийся слой ----------

    /// <summary>
    /// Ставит столбики и мерцание на их места в виджете. Пока виджет раскрывается или его тащат, слой скрыт:
    /// Windows рисует его отдельно, и на ходу он расходился бы с содержимым. На это время остаются точки и неподвижный огонёк.
    /// </summary>
    private void PlaceSparks()
    {
        if (_sparks is null) return;
        bool still = !_arriving && !_moving && !_switching && _view != View.Peek;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Rect? PlaceOf(FrameworkElement element, double spread = 0)
        {
            if (!element.IsVisible || element.ActualWidth == 0) return null;
            var bounds = new Rect(element.RenderSize);
            bounds.Inflate(spread, spread);
            bounds = element.TransformToAncestor(this).TransformBounds(bounds);
            bounds.Scale(scale, scale);
            return bounds;
        }
        _sparks.PlaceWave(still ? PlaceOf(_view == View.Compact ? CompactWave : CardWave) : null, _accent.Color);
        _sparks.PlaceGlow(still && _burning && _view == View.Compact && SystemParameters.ClientAreaAnimation ? PlaceOf(Flame, 7) : null);
    }

    // ---------- Календарь на месяц ----------

    private async void OnMonth(object sender, RoutedEventArgs e)
    {
        if (!SideOff("month")) await ShowMonthAsync(DateTime.Today);
    }

    private async void OnMonthTurn(object sender, RoutedEventArgs e)
    {
        var month = _month.AddMonths(int.Parse((string)((Button)sender).Tag));
        await ShowMonthAsync(month.Year == DateTime.Today.Year && month.Month == DateTime.Today.Month ? DateTime.Today : month);
    }

    private async Task ShowMonthAsync(DateTime day)
    {
        (_day, _month) = (day.Date, new DateTime(day.Year, day.Month, 1));
        string title = _month.ToString("MMMM yyyy", Russian);
        int request = StartSide("month", char.ToUpper(title[0], Russian) + title[1..]);
        _monthEvents = [];
        FillMonth();
        if (Calendar.Address is null) return;
        var first = FirstCell();
        try
        {
            var events = await Calendar.GetRangeAsync(first, first.AddDays(42));
            if (request != _sideRequest) return;
            _monthEvents = events;
            FillMonth();
        }
        catch (Exception e) when (IsNetwork(e) || e is FormatException)
        {
            if (request == _sideRequest) SideItems.Children.Add(Caption("События не загрузились: нет связи с календарём"));
        }
    }

    /// <summary>Понедельник недели, с которой начинается месяц.</summary>
    private DateTime FirstCell() => _month.AddDays(-(((int)_month.DayOfWeek + 6) % 7));

    private List<CalendarItem> EventsOn(DateTime day) => [.. _monthEvents.Where(e => e.Start < day.AddDays(1) && (e.End > day || e.Start >= day))];

    private void FillMonth()
    {
        SideItems.Children.Clear();
        var first = FirstCell();
        var names = new UniformGrid { Columns = 7, Margin = new Thickness(0, 2, 0, 4) };
        for (int i = 0; i < 7; i++)
        {
            var name = Label(first.AddDays(i).ToString("ddd", Russian), 11, muted: true);
            (name.HorizontalAlignment, name.Opacity) = (HorizontalAlignment.Center, i > 4 ? 0.6 : 0.85);
            names.Children.Add(name);
        }
        SideItems.Children.Add(names);
        // Всегда шесть недель: капсула не меняет высоту, когда листают месяцы.
        var grid = new UniformGrid { Columns = 7 };
        for (int i = 0; i < 42; i++) grid.Children.Add(CreateDay(first.AddDays(i)));
        SideItems.Children.Add(grid);
        SideItems.Children.Add(SideTile(DescribeDay()));
    }

    /// <summary>Выбранный день: крупное число, день недели и события.</summary>
    private StackPanel DescribeDay()
    {
        int away = (_day - DateTime.Today).Days;
        string distance = away switch { 0 => "сегодня", 1 => "завтра", -1 => "вчера", > 0 => $"через {Days(away)}", _ => $"{Days(-away)} назад" };
        string weekday = _day.ToString("dddd", Russian);
        var number = Label(_day.Day.ToString(), 34);
        (number.FontFamily, number.FontWeight, number.Margin) = (new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.Light, new Thickness(2, -4, 14, -2));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Label(char.ToUpper(weekday[0], Russian) + weekday[1..], 14);
        title.FontWeight = FontWeights.SemiBold;
        words.Children.Add(title);
        words.Children.Add(Label($"{_day.ToString("d MMMM", Russian)}, {distance}", 12, muted: true));
        var header = new DockPanel();
        if (away != 0)
        {
            var today = QuietButton("Сегодня", () => _ = ShowMonthAsync(DateTime.Today));
            (today.Background, today.VerticalAlignment) = ((Brush)FindResource("Soft"), VerticalAlignment.Center);
            Shape.SetRadius(today, new CornerRadius(13));
            DockPanel.SetDock(today, Dock.Right);
            header.Children.Add(today);
        }
        header.Children.Add(number);
        header.Children.Add(words);

        var card = new StackPanel();
        card.Children.Add(header);
        foreach (var item in EventsOn(_day))
        {
            var row = new DockPanel { Margin = new Thickness(2, 8, 0, 0), ToolTip = item.Title, Background = Brushes.Transparent };
            row.Children.Add(new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = _accent, Margin = new Thickness(0, 1, 10, 1) });
            var text = new StackPanel();
            text.Children.Add(Label(item.Title));
            text.Children.Add(Label(item.AllDay ? "весь день" : $"{item.Start:HH:mm} – {item.End:HH:mm}", 11, muted: true));
            row.Children.Add(text);
            card.Children.Add(row);
        }
        return card;
    }

    private Button CreateDay(DateTime day)
    {
        bool today = day == DateTime.Today, chosen = day == _day;
        var events = EventsOn(day);
        var ink = Brushes.White;
        var content = new Grid { Width = 32, Height = 32 };
        content.Children.Add(new TextBlock { Text = day.Day.ToString(), Foreground = ink, FontWeight = today || chosen ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
        if (events.Count > 0)
            content.Children.Add(new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Fill = today || chosen ? ink : _accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
        bool weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var cell = new Button
        {
            Content = content, Width = 34, MinWidth = 34, Height = 34, Margin = new Thickness(0, 1, 0, 1), HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = day.Month != _month.Month ? 0.3 : weekend && !today && !chosen ? 0.7 : 1,
            Background = chosen ? (Brush)FindResource("Chosen") : Brushes.Transparent,
            BorderThickness = new Thickness(chosen || today ? 1 : 0), BorderBrush = (Brush)FindResource("ChosenRim"),
        };
        Shape.SetRadius(cell, new CornerRadius(17));
        System.Windows.Automation.AutomationProperties.SetName(cell, day.ToString("d MMMM", Russian) + (events.Count > 0 ? $", событий: {events.Count}" : ""));
        cell.Click += (_, _) => { _day = day; FillMonth(); };
        return cell;
    }

    private static string Days(int count) => $"{count} " + (count % 100 is >= 11 and <= 14 ? "дней" : (count % 10) switch { 1 => "день", 2 or 3 or 4 => "дня", _ => "дней" });
}
