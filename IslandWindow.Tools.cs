using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassIsland;

/// <summary>Боковая капсула и то, что в ней: калькулятор и погода. Система и календарь открываются в ней же.</summary>
public partial class IslandWindow
{
    private static readonly string[] CalcKeys = ["7", "8", "9", "⌫", "C", "4", "5", "6", "×", "÷", "1", "2", "3", "+", "−", "0", ",", "%", "( )", "="];

    private string _calcText = ""; // остаётся, пока виджет работает: карточку можно закрыть и вернуться к счёту
    private bool _calcDone; // показан итог: новая цифра начинает новый счёт, знак продолжает прежний

    // ---------- Боковая капсула ----------

    private SideCapsule? _side;
    private string _sideKind = ""; // что в ней открыто; пусто, если её нет
    private int _sideRequest; // отбрасывает ответы, которых уже не ждут

    private StackPanel SideItems => _side?.Items ?? new StackPanel(); // запоздавший ответ уйдёт в никуда

    private int StartSide(string kind, string title)
    {
        if (_side is null)
        {
            _side = new SideCapsule(OnMonthTurn, CloseSide);
            var side = _side;
            side.SizeChanged += (_, _) => { if (_side == side) PlaceSide(); };
            side.MouseEnter += (_, _) => _pinned = false;
            side.Deactivated += (_, _) => StopTyping(side);
            side.Show();
        }
        if (_sideKind != kind)
        {
            ReleaseKeyboard(_side);
            _sideKind = kind;
            _side.ScrollToTop();
            UpdateTiles();
        }
        _side.SetHeader(title, kind == "month");
        return ++_sideRequest;
    }

    private void CloseSide()
    {
        if (_side is not { } side) return;
        ReleaseKeyboard(side);
        _sideRequest++;
        (_side, _sideKind) = (null, "");
        side.FadeOut();
        UpdateTiles();
    }

    private bool SideOff(string kind)
    {
        if (_sideKind != kind) return false;
        CloseSide();
        return true;
    }

    private void PlaceSide()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _side?.PlaceBy(new Rect(Left + _target.X, Top + _target.Y, _target.Width, _target.Height), AreaOf(CurrentScreen(), scale));
    }

    /// <summary>Строка боковой капсулы: нажатие меняет её содержимое, а не закрывает.</summary>
    private UIElement CreateSideRow(ListEntry entry) => CreateRow(entry, closes: false);

    // ---------- Калькулятор ----------

    private void OnCalc(object sender, RoutedEventArgs e)
    {
        if (!SideOff("calc")) ShowCalc();
    }

    private void ShowCalc()
    {
        StartSide("calc", "Калькулятор");
        SideItems.Children.Clear();

        var input = new TextBox { Style = (Style)FindResource("Input"), Tag = "Нажмите, чтобы считать с клавиатуры", Text = _calcText, MaxLength = 200, FontSize = 15 };
        System.Windows.Automation.AutomationProperties.SetName(input, "Выражение");
        var answer = new TextBlock { FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = 24, TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
        var copy = new Button { Content = answer, Height = 38, Margin = new Thickness(4, 0, 4, 4), Padding = new Thickness(12, 0, 12, 0), HorizontalContentAlignment = HorizontalAlignment.Right, ToolTip = "Скопировать результат" };

        void Update()
        {
            _calcText = input.Text;
            var (value, _) = Calculator.Evaluate(_calcText);
            ShowAnswer(value is { } v ? Calculator.Format(v, true) : "", value);
        }

        void ShowAnswer(string text, decimal? value)
        {
            answer.Text = text;
            answer.FontSize = value is null || text.Length > 22 ? 15 : 24;
            copy.Tag = null;
            copy.IsHitTestVisible = value is not null;
            System.Windows.Automation.AutomationProperties.SetName(copy, value is null ? "Результата пока нет" : $"Скопировать результат {text}");
        }

        void Put(string text, bool done)
        {
            input.Text = text;
            input.CaretIndex = text.Length;
            _calcDone = done;
        }

        void Press(string key)
        {
            switch (key)
            {
                case "C": Put("", false); return;
                case "⌫":
                    if (_calcDone) { Put("", false); return; }
                    if (input.SelectionLength == 0 && input.CaretIndex > 0) input.Select(input.CaretIndex - 1, 1);
                    key = "";
                    break;
                case "=":
                    if (input.Text.Trim() == "") return;
                    var (value, error) = Calculator.Evaluate(input.Text);
                    if (value is { } v) Put(Calculator.Format(v, false), true);
                    else ShowAnswer(error, null);
                    return;
                case "( )":
                    string before = input.Text[..input.SelectionStart];
                    bool close = before.Count(c => c == '(') > before.Count(c => c == ')') && before.TrimEnd() is [.., var last] && (char.IsAsciiDigit(last) || last is ')' or '%');
                    key = close ? ")" : "(";
                    break;
            }
            if (_calcDone && key is [var first] && (char.IsAsciiDigit(first) || first is ',' or '(')) Put("", false);
            _calcDone = false;
            input.SelectedText = key;
            input.Select(input.SelectionStart + input.SelectionLength, 0);
        }

        input.TextChanged += (_, _) => Update();
        input.PreviewMouseLeftButtonDown += (_, _) => TakeKeyboard(input);
        input.PreviewTextInput += (_, e) =>
        {
            e.Handled = true; // буквы в поле не попадают, знаки приводятся к одному виду
            if (e.Text is not [var c]) return;
            string? key = c switch { '*' => "×", '/' or ':' => "÷", '-' or '−' => "−", '.' or ',' => ",", '=' => "=", '+' or '%' or '(' or ')' => c.ToString(), _ => char.IsAsciiDigit(c) ? c.ToString() : null };
            if (key is not null) Press(key);
        };
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Press("="); e.Handled = true; }
            else if (e.Key is Key.Back or Key.Delete or Key.Left or Key.Right or Key.Home or Key.End) _calcDone = false; // итог начали править
        };
        copy.Click += (_, _) =>
        {
            if (Calculator.Evaluate(input.Text).Value is not { } value) return;
            bool copied = Clips?.Put(new ClipEntry(Calculator.Format(value, false).Replace('−', '-'), null, DateTime.Now)) == true;
            ShowNotice(copied ? "Результат скопирован" : "Буфер обмена занят другой программой, попробуйте ещё раз");
        };

        var keys = new UniformGrid { Columns = 5, Margin = new Thickness(2, 0, 2, 2) };
        foreach (string key in CalcKeys)
        {
            var button = new Button { Content = key, Height = 34, Margin = new Thickness(2), FontSize = 15, BorderThickness = new Thickness(1), Background = (Brush)FindResource(key == "=" ? "Primary" : "Soft"), BorderBrush = (Brush)FindResource(key == "=" ? "PrimaryRim" : "TileRim") };
            Shape.SetRadius(button, new CornerRadius(10));
            string? name = key switch { "⌫" => "Стереть", "C" => "Очистить", "×" => "Умножить", "÷" => "Разделить", "+" => "Плюс", "−" => "Минус", "%" => "Процент", "," => "Запятая", "( )" => "Скобка", "=" => "Равно", _ => null };
            if (name is not null) System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => Press(key);
            keys.Children.Add(button);
        }

        SideItems.Children.Add(input);
        SideItems.Children.Add(copy);
        SideItems.Children.Add(keys);
        input.CaretIndex = input.Text.Length;
        Update();
    }

    // ---------- Погода ----------

    private async void OnWeather(object sender, RoutedEventArgs e)
    {
        if (SideOff("weather") || SideOff("city")) return;
        if (_settings.City is null) ShowCityInput();
        else await ShowWeatherAsync();
    }

    private async Task ShowWeatherAsync()
    {
        int request = StartSide("weather", _settings.City?.Name ?? "");
        SideItems.Children.Clear();
        if (_weather is null)
        {
            SideItems.Children.Add(Caption("Загружаю погоду…"));
            _weatherNext = DateTime.Now.AddMinutes(30);
            await LoadWeatherAsync();
            if (request != _sideRequest) return;
            SideItems.Children.Clear();
        }
        if (_weather is { } weather) FillWeather(weather);
        else SideItems.Children.Add(Caption("Сервис погоды не отвечает. Проверьте интернет, виджет попробует ещё раз сам."));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(QuietButton("Сменить город", ShowCityInput));
        actions.Children.Add(QuietButton("Убрать погоду", async () =>
        {
            _settings.City = null;
            _settings.Save();
            CloseSide();
            await LoadWeatherAsync();
        }));
        SideItems.Children.Add(actions);
    }

    /// <summary>Неброская кнопка для редких действий.</summary>
    private Button QuietButton(string text, Action click)
    {
        var button = new Button { Content = text, Height = 26, Padding = new Thickness(12, 0, 12, 0), FontSize = 12, Foreground = (Brush)FindResource("Muted") };
        button.Click += (_, _) => click();
        return button;
    }

    private TextBlock Label(string text, double size = 13, bool muted = false) => new()
    {
        Text = text, FontSize = size, Foreground = muted ? (Brush)FindResource("Muted") : Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private Border SideTile(UIElement content, double top = 10) => new()
    {
        Style = (Style)FindResource("Tile"), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, top, 0, 0), Child = content,
    };

    private void FillWeather(WeatherNow weather)
    {
        // Сейчас: значок, крупная температура и пояснение.
        var icon = WeatherIcon.Create(weather.Code, weather.IsDay, 64);
        icon.Margin = new Thickness(4, 0, 14, 0);
        var degrees = Label(WeatherNow.Degrees(weather.Temperature), 46);
        (degrees.FontFamily, degrees.FontWeight) = (new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.Light);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 4, 0, 0) };
        var state = Label(WeatherNow.Describe(weather.Code).Text, 15);
        state.FontWeight = FontWeights.SemiBold;
        words.Children.Add(state);
        words.Children.Add(Label($"ощущается {WeatherNow.Degrees(weather.FeelsLike)}", 12, muted: true));
        var now = new DockPanel { Margin = new Thickness(4, 0, 4, 2) };
        now.Children.Add(icon);
        now.Children.Add(degrees);
        now.Children.Add(words);
        SideItems.Children.Add(now);
        if (IsShown("rain") && WeatherAlert.Find(weather) is { } alert)
        {
            var notice = Label(alert.Text);
            notice.TextWrapping = TextWrapping.Wrap;
            var warning = HintGlyph("\uE7BA", true);
            warning.Margin = new Thickness(2, 0, 10, 0);
            var line = new DockPanel();
            line.Children.Add(warning);
            line.Children.Add(notice);
            SideItems.Children.Add(SideTile(line, 6));
        }

        var facts = new UniformGrid { Rows = 1 };
        foreach (var (name, value) in new[] { ("Осадки", $"{weather.Rain} %"), ("Ветер", $"{weather.Wind:F0} м/с"), ("Влажность", $"{weather.Humidity} %") })
        {
            var fact = new StackPanel();
            foreach (var line in new[] { Label(value, 14), Label(name, 11, muted: true) }) { line.HorizontalAlignment = HorizontalAlignment.Center; fact.Children.Add(line); }
            ((TextBlock)fact.Children[0]).FontWeight = FontWeights.SemiBold;
            facts.Children.Add(fact);
        }
        SideItems.Children.Add(SideTile(facts, 6));

        var hours = new UniformGrid { Rows = 1 };
        foreach (var hour in weather.Hours.Where((_, i) => i % 3 == 0).Take(6))
        {
            var column = new StackPanel { ToolTip = WeatherNow.Describe(hour.Code).Text, Background = Brushes.Transparent };
            var picture = WeatherIcon.Create(hour.Code, hour.IsDay, 24);
            picture.Margin = new Thickness(0, 5, 0, 5);
            foreach (var part in new FrameworkElement[] { Label(hour.Time.ToString("HH:mm"), 11, muted: true), picture, Label(WeatherNow.Degrees(hour.Temperature)) }) { part.HorizontalAlignment = HorizontalAlignment.Center; column.Children.Add(part); }
            hours.Children.Add(column);
        }
        if (hours.Children.Count > 0) SideItems.Children.Add(SideTile(hours, 8));

        // Дни: полоса показывает место дня в общем размахе температур, поэтому потепление видно без чтения цифр.
        const double track = 92;
        double low = weather.Days.Min(d => d.Min), span = Math.Max(1, weather.Days.Max(d => d.Max) - low);
        var fill = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(track, 0) };
        fill.GradientStops.Add(new GradientStop(Color.FromRgb(0x7C, 0xC4, 0xFF), 0));
        fill.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xD2, 0x7A), 1));
        var days = new StackPanel();
        foreach (var day in weather.Days)
        {
            var row = new Grid { Height = 30, ToolTip = WeatherNow.Describe(day.Code).Text, Background = Brushes.Transparent };
            foreach (double width in new[] { 70.0, 34, 38, track, 0 }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            string name = day == weather.Days[0] ? "Сегодня" : day.Day.ToString("ddd, d", Russian);
            var min = Label(WeatherNow.Degrees(day.Min), muted: true);
            var max = Label(WeatherNow.Degrees(day.Max));
            (min.HorizontalAlignment, max.HorizontalAlignment, min.Margin) = (HorizontalAlignment.Right, HorizontalAlignment.Right, new Thickness(0, 0, 8, 0));
            double start = Math.Clamp((day.Min - low) / span * track, 0, track - 6), length = Math.Clamp((day.Max - day.Min) / span * track, 6, track - start);
            var line = new Grid { Height = 5, Width = track };
            line.Children.Add(new Border { Background = (Brush)FindResource("Soft"), CornerRadius = new CornerRadius(2.5) });
            line.Children.Add(new Border { Background = fill, Clip = new RectangleGeometry(new Rect(start, 0, length, 5), 2.5, 2.5) });
            UIElement[] cells = [Label(name), WeatherIcon.Create(day.Code, true, 22), min, line, max];
            for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); row.Children.Add(cells[i]); }
            days.Children.Add(row);
        }
        SideItems.Children.Add(SideTile(days, 8));
    }

    /// <summary>Открывает погоду из меню: прогноз или выбор города.</summary>
    public async void OpenWeather()
    {
        SetOpen(true);
        _pinned = true;
        if (_settings.City is null) ShowCityInput();
        else await ShowWeatherAsync();
    }

    private void ShowCityInput()
    {
        StartSide("city", "Погода: выберите город");
        SideItems.Children.Clear();
        var input = new TextBox { Style = (Style)FindResource("Input"), Tag = "Начните вводить название города", MaxLength = 80 };
        System.Windows.Automation.AutomationProperties.SetName(input, "Город");
        // Ищем, когда человек перестал печатать, а не на каждую букву.
        var pause = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        async Task Find()
        {
            pause.Stop();
            string name = input.Text.Trim();
            if (_sideKind == "city" && SideItems.Children.Contains(input) && name.Length > 1) await FindCitiesAsync(name);
        }
        pause.Tick += async (_, _) => await Find();
        input.TextChanged += (_, _) => { pause.Stop(); pause.Start(); };
        input.PreviewMouseLeftButtonDown += (_, _) => TakeKeyboard(input);
        input.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Find(); };
        SideItems.Children.Add(input);
        SideItems.Children.Add(Caption("Погоду даёт бесплатный сервис Open-Meteo. Ему передаются только введённое название и координаты города."));
        // Поле открыли, чтобы печатать: курсор ставится сразу.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { if (_open && SideItems.Children.Contains(input)) TakeKeyboard(input); });
    }

    private async Task FindCitiesAsync(string name)
    {
        int request = ++_sideRequest;
        void Clear() => SideItems.Children.RemoveRange(1, SideItems.Children.Count - 1); // поле ввода остаётся и не теряет курсор
        Clear();
        SideItems.Children.Add(Caption("Ищу город…"));
        List<(City City, string Region)> found = [];
        string missing = "Такой город не нашёлся. Проверьте название.";
        try { found = await _weatherClient.FindCitiesAsync(name); }
        catch (Exception e) when (IsNetwork(e)) { missing = "Сервис погоды не отвечает. Проверьте интернет и попробуйте ещё раз."; }
        if (request != _sideRequest) return;
        Clear();
        if (found.Count == 0) SideItems.Children.Add(Caption(missing));
        foreach (var (city, region) in found)
            SideItems.Children.Add(CreateSideRow(new ListEntry(city.Name, region, async () =>
            {
                _settings.City = city;
                _settings.Save();
                _weather = null;
                _settings.WeatherAlerts.Clear();
                await ShowWeatherAsync();
            })));
    }
}
