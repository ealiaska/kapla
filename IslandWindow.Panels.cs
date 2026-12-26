using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace GlassIsland;

/// <summary>Громкость, инструменты, погода и события, а также списки, которые открываются под инструментами.</summary>
public partial class IslandWindow
{
    /// <summary>Части карточки, которые можно скрыть: ключ для настроек и название для меню.</summary>
    public static readonly (string Key, string Name)[] Optional =
    [
        ("sound", "Громкость"), ("clipboard", "Буфер обмена"), ("notes", "Заметки"), ("lyrics", "Текст песни"), ("stats", "Состояние компьютера"),
        ("shot", "Снимок экрана"), ("mic", "Микрофон"), ("calc", "Калькулятор"), ("weather", "Погода"), ("focus", "Фокус"), ("shelf", "Полка для файлов"),
        ("rain", "Предупреждения о погоде"), ("battery", "Заряд ноутбука и наушников"), ("wave", "Эквалайзер"), ("live", "Капли дождя на стекле"),
        ("intro", "Капля при запуске"),
    ];

    private const int MaxShelfScreenshots = 5;
    private const double LowDiskGb = 10;

    private readonly WeatherClient _weatherClient;
    private readonly LyricsClient _lyricsClient;
    private readonly SystemStats _stats = new();
    private readonly DispatcherTimer _lyricsTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _volumeTime = new() { Interval = TimeSpan.FromSeconds(1.5) };

    private string _kind = ""; // какой список открыт; пусто, если никакой
    private WeatherNow? _weather;
    private List<CalendarItem> _events = [];
    private DateTime _weatherNext, _calendarNext, _diskNext;
    private int _ticks;
    private bool _pinned; // карточка открыта с клавиатуры и ждёт мышь или повторного нажатия
    private bool _typing;
    private Window? _typedIn; // карточка или боковая капсула, где сейчас печатают
    private nint _typedOver; // окно, которому вернуть клавиатуру
    private string _lyricsKey = "";
    private ScreenshotWatcher? _screenshots;
    private Hotkey? _hotkey;

    public ClipboardHistory? Clips { get; private set; }
    public CalendarClient Calendar { get; }
    public WeatherClient Weather => _weatherClient;

    /// <summary>Важное сообщение, которое нужно показать, даже если карточка закрыта.</summary>
    public event Action<string>? Alert;

    // ---------- Запуск служб ----------

    /// <summary>Включает то, что связано со всей системой: буфер, снимки и горячую клавишу.</summary>
    public void StartServices(string? screenshotFolder)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!;
        Clips = new ClipboardHistory(source) { Enabled = _settings.KeepClipboard };
        Clips.Changed += () => { if (_kind == "clipboard") ShowClipboard(); };
        _hotkey = new Hotkey(source);
        _hotkey.Pressed += OnHotkey;
        _screenshots = new ScreenshotWatcher(screenshotFolder);
        StartHints();
        _screenshots.Taken += path => Dispatcher.BeginInvoke(() => AddScreenshot(path));
        Closed += (_, _) =>
        {
            Clips.Dispose();
            _hotkey.Dispose();
            _screenshots.Dispose();
        };
    }

    public bool SetHotkey(string shortcut) => _hotkey?.Set(shortcut) ?? false;

    private void OnHotkey()
    {
        if (_overFullscreen || _arriving) return;
        _pinned = !_open;
        SetOpen(!_open);
    }

    private void SetUpTiles()
    {
        _lyricsTimer.Tick += (_, _) => FollowLyrics();
        _volumeTime.Tick += (_, _) => { _volumeTime.Stop(); CompactVolume.Visibility = Visibility.Collapsed; };
        SoundSlider.Moved += value => { Audio.SetMaster(value); UpdateSoundIcon(value); };
        Capsule.PreviewMouseWheel += OnWheel;
        Capsule.MouseEnter += (_, _) => _pinned = false;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) SetOpen(false); };
        Deactivated += (_, _) => StopTyping(this);
        UpdateTiles();
    }

    // ---------- Что показано ----------

    public void UpdateTiles()
    {
        static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        (string Key, Button Button)[] tools =
            [("clipboard", ClipboardTile), ("notes", NotesTile), ("lyrics", LyricsTile), ("stats", StatsTile), ("shot", ShotTile), ("mic", MicTile), ("calc", CalcTile), ("weather", WeatherTile)];
        foreach (var (key, button) in tools)
        {
            Show(button, IsShown(key));
            if (key != "mic") Light(button, _kind == key || _sideKind == key || key == "weather" && _sideKind == "city");
        }
        int shown = tools.Count(t => IsShown(t.Key));
        ToolsGrid.Columns = shown <= 5 ? Math.Max(1, shown) : (shown + 1) / 2; // больше пяти в ряд не помещаются подписи
        Show(ToolsTile, shown > 0);
        Show(CompactWeather, _weather is not null && IsShown("weather"));
        // Пока город не выбран, на месте температуры кнопка выбора.
        Show(WeatherButton, (_weather is not null || _settings.City is null) && IsShown("weather"));
        if (_settings.City is null) WeatherButton.Content = "☁ Город";
        WeatherButton.ToolTip = _settings.City is null ? "Выбрать город для погоды" : "Прогноз погоды";
        Show(SoundTile, IsShown("sound"));
        // Список занимает место фокуса и полки, чтобы карточка не вытягивалась.
        Show(ListSection, _kind != "");
        Show(FocusTile, IsShown("focus") && _kind == "");
        Show(ShelfArea, IsShown("shelf") && _kind == "");
        Light(MonthButton, _sideKind == "month");
    }

    private static void Light(Button tool, bool on) => tool.Tag = on ? "on" : "";

    private void OpenList(string kind)
    {
        _listRequest++;
        _lyricsTimer.Stop();
        ReleaseKeyboard(this);
        _kind = kind;
        UpdateTiles();
    }

    private void CloseList() => OpenList("");

    /// <summary>Повторное нажатие на ту же кнопку закрывает список.</summary>
    private bool ToggleOff(string kind)
    {
        if (_kind != kind) return false;
        CloseList();
        return true;
    }

    // ---------- Состояние системы ----------

    private void TickTiles()
    {
        _ticks++;
        UpdateEvent();
        TickHints();
        if (_open) RefreshSound();
        else if (_ticks % 3 == 0) UpdateMic();
        if (_sideKind == "stats") ShowStats();

        var now = DateTime.Now;
        if (now >= _weatherNext) { _weatherNext = now.AddMinutes(30); _ = LoadWeatherAsync(); }
        if (now >= _calendarNext) { _calendarNext = now.AddMinutes(10); _ = LoadCalendarAsync(); }
        if (now >= _diskNext)
        {
            _diskNext = now.AddHours(6);
            var (free, _) = SystemStats.Disk();
            if (free < LowDiskGb) Alert?.Invoke($"На системном диске осталось {free:F1} ГБ");
        }
    }

    private void RefreshSound()
    {
        var sound = Audio.GetMaster();
        SoundSlider.IsEnabled = sound is not null;
        if (sound is { } s && !SoundSlider.IsMouseCaptured)
        {
            SoundSlider.Value = s.Muted ? 0 : s.Volume;
            UpdateSoundIcon(SoundSlider.Value);
        }
        UpdateMic();
    }

    private void UpdateMic()
    {
        bool? muted = Audio.IsMicMuted();
        MicTile.IsEnabled = muted is not null;
        MicGlyph.Text = muted == true ? "\uF781" : "\uE720";
        Light(MicTile, muted == true);
        MicTile.ToolTip = muted == true ? "Микрофон выключен. Включить" : "Выключить микрофон";
        CompactMic.Visibility = muted == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMic(object sender, RoutedEventArgs e)
    {
        Audio.SetMicMuted(Audio.IsMicMuted() != true);
        UpdateMic();
    }

    private async void OnShot(object sender, RoutedEventArgs e)
    {
        SetOpen(false);
        await Task.Delay(400); // чтобы карточка не попала в кадр
        SetupDialog.Open("ms-screenclip:");
    }

    private void AddScreenshot(string path)
    {
        if (!_settings.ScreenshotsToShelf) return;
        string? folder = Path.GetDirectoryName(path);
        _settings.Shelf.Remove(path);
        _settings.Shelf.Add(path);
        // Старые снимки уходят только с полки, сами файлы остаются на месте.
        var shots = _settings.Shelf.Where(p => string.Equals(Path.GetDirectoryName(p), folder, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (string old in shots.Take(shots.Count - MaxShelfScreenshots)) _settings.Shelf.Remove(old);
        _settings.Save();
        UpdateShelf();
    }

    // ---------- Звук ----------

    private void UpdateSoundIcon(double value) => SoundIcon.Text = value <= 0 ? "\uE74F" : value < 0.34 ? "\uE993" : value < 0.67 ? "\uE994" : "\uE995";

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is not null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            if (at is GlassSlider or ScrollViewer { ScrollableHeight: > 0 }) return; // у них своя прокрутка
        if (Audio.GetMaster() is not { } sound) return;
        e.Handled = true;
        double value = Math.Clamp((sound.Muted ? 0 : sound.Volume) + e.Delta / 120.0 * 0.02, 0, 1);
        Audio.SetMaster(value);
        SoundSlider.Value = value;
        UpdateSoundIcon(value);
        CompactVolume.Text = $"Звук {value * 100:F0} %";
        CompactVolume.Visibility = Visibility.Visible;
        _volumeTime.Stop();
        _volumeTime.Start();
    }

    private async void OnSoundDetails(object sender, RoutedEventArgs e)
    {
        if (!ToggleOff("sound")) await ShowSoundAsync();
    }

    private async Task ShowSoundAsync()
    {
        int request = StartList("sound", "Куда выводить звук");
        var (outputs, apps) = await Task.Run(() => (Audio.GetOutputs(), Audio.GetApps()));
        if (request != _listRequest) return;
        ListItems.Children.Clear();
        foreach (var output in outputs)
            ListItems.Children.Add(CreateRow(new ListEntry(output.IsDefault ? $"✓  {output.Name}" : output.Name, "", async () =>
            {
                await Task.Run(() => Audio.SetOutput(output.Id));
                await ShowSoundAsync();
            })));
        if (apps.Count > 0) ListItems.Children.Add(Caption("Громкость программ"));
        foreach (var app in apps)
        {
            var slider = new GlassSlider { Value = app.Volume };
            System.Windows.Automation.AutomationProperties.SetName(slider, $"Громкость: {app.Name}");
            slider.Moved += value => Audio.SetApp(app.Name, value);
            var row = new DockPanel { Margin = new Thickness(8, 1, 8, 1) };
            var name = new TextBlock { Text = app.Name, Width = 104, Margin = new Thickness(0, 0, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = app.Name };
            row.Children.Add(name);
            row.Children.Add(slider);
            ListItems.Children.Add(row);
        }
    }

    // ---------- Списки ----------

    private int StartList(string kind, string title)
    {
        if (_kind != kind) { OpenList(kind); ListScroll.ScrollToTop(); }
        ListTitle.Text = title;
        return ++_listRequest;
    }

    private TextBlock Caption(string text) => new() { Text = text, Margin = new Thickness(8, 8, 8, 2), Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap };

    private void OnClipboard(object sender, RoutedEventArgs e)
    {
        if (!ToggleOff("clipboard")) ShowClipboard();
    }

    private void ShowClipboard()
    {
        StartList("clipboard", "Буфер обмена");
        ListItems.Children.Clear();
        if (!_settings.KeepClipboard) { ListItems.Children.Add(Caption("История выключена. Включить её можно в меню по правой кнопке.")); return; }
        if (Clips is not { Entries.Count: > 0 } clips) { ListItems.Children.Add(Caption("Здесь появится то, что вы скопируете. После выхода из виджета история исчезает.")); return; }
        foreach (var entry in clips.Entries)
        {
            Button row;
            if (entry.Image is { } image)
            {
                row = new Button
                {
                    Height = 52, Padding = new Thickness(8, 4, 8, 4), HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = new Image { Source = image, Height = 44, MaxWidth = 250, Stretch = Stretch.Uniform },
                };
                System.Windows.Automation.AutomationProperties.SetName(row, "Картинка");
            }
            else
            {
                string text = entry.Text ?? "";
                string line = string.Join(' ', text[..Math.Min(text.Length, 200)].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                row = (Button)CreateRow(new ListEntry(line, "", () => Task.CompletedTask));
            }
            row.Click += async (_, _) => await PasteAsync(entry);
            ListItems.Children.Add(row);
        }
        ListItems.Children.Add(CreateRow(new ListEntry("Очистить историю", "", () => { clips.Clear(); return Task.CompletedTask; })));
    }

    private async Task PasteAsync(ClipEntry entry)
    {
        if (Clips?.Put(entry) != true) { ShowNotice("Буфер обмена занят другой программой, попробуйте ещё раз"); return; }
        CloseList();
        await Task.Delay(80);
        // Карточка не забирает фокус, поэтому клавиши уйдут в то окно, где стоит курсор.
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        if (pid != Environment.ProcessId) Shortcut.Press([0x11, 0x56]);
    }

    private void OnNotes(object sender, RoutedEventArgs e)
    {
        if (!ToggleOff("notes")) ShowNotes();
    }

    private void ShowNotes()
    {
        StartList("notes", "Заметки");
        ListItems.Children.Clear();
        var input = new TextBox { Style = (Style)FindResource("Input"), Tag = "Новая заметка, Enter сохранит" };
        System.Windows.Automation.AutomationProperties.SetName(input, "Новая заметка");
        input.PreviewMouseLeftButtonDown += (_, _) => TakeKeyboard(input);
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || input.Text.Trim() == "") return;
            _settings.Notes.Insert(0, new Note { Text = input.Text.Trim() });
            _settings.Save();
            input.Clear();
            FillNotes();
        };
        ListItems.Children.Add(input);
        FillNotes();
    }

    private void FillNotes()
    {
        ListItems.Children.RemoveRange(1, ListItems.Children.Count - 1); // поле ввода остаётся и не теряет курсор
        foreach (var note in _settings.Notes.OrderBy(n => n.Done).ToList())
        {
            var row = new DockPanel();
            var remove = new Button { Style = (Style)FindResource("Icon"), Content = "\uE711", FontSize = 9, Height = 26, MinWidth = 26 };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Удалить заметку: {note.Text}");
            remove.Click += (_, _) => { _settings.Notes.Remove(note); _settings.Save(); FillNotes(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = note.Text };
            text.Inlines.Add(new System.Windows.Documents.Run(note.Done ? "\uE73E  " : "\uEA3A  ") { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") });
            text.Inlines.Add(new System.Windows.Documents.Run(note.Text) { TextDecorations = note.Done ? TextDecorations.Strikethrough : null });
            var toggle = new Button { Content = text, Height = 28, Padding = new Thickness(8, 0, 4, 0), HorizontalContentAlignment = HorizontalAlignment.Left, Opacity = note.Done ? 0.65 : 1 };
            System.Windows.Automation.AutomationProperties.SetName(toggle, note.Text);
            toggle.Click += (_, _) => { note.Done = !note.Done; _settings.Save(); FillNotes(); };
            row.Children.Add(toggle);
            ListItems.Children.Add(row);
        }
    }

    private void OnStats(object sender, RoutedEventArgs e)
    {
        if (SideOff("stats")) return;
        _stats.Cpu();
        ShowStats();
    }

    private void ShowStats()
    {
        StartSide("stats", "Компьютер");
        SideItems.Children.Clear();
        double cpu = _stats.Cpu();
        AddMeter("Процессор", cpu, $"{cpu * 100:F0} %");
        var (used, total) = SystemStats.Memory();
        AddMeter("Память", used / total, $"{used:F1} из {total:F0} ГБ");
        var (free, size) = SystemStats.Disk();
        AddMeter("Диск", 1 - free / size, $"свободно {free:F0} ГБ");
        if (SystemStats.Battery() is { } battery) AddMeter("Батарея", battery.Charge, $"{battery.Charge * 100:F0} %{(battery.Charging ? ", от сети" : "")}");
        foreach (var (state, _) in _headphones.Values)
            if (state.Percent is { } percent) AddMeter(state.Name, percent / 100.0, $"{percent} %{(state.Charging ? ", заряжаются" : "")}");
    }

    private void AddMeter(string name, double share, string detail)
    {
        var header = new DockPanel { Margin = new Thickness(8, 5, 8, 0) };
        var value = new TextBlock { Text = detail, Foreground = (Brush)FindResource("Muted") };
        DockPanel.SetDock(value, Dock.Right);
        header.Children.Add(value);
        header.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) });
        SideItems.Children.Add(header);
        SideItems.Children.Add(new GlassSlider { Value = share, IsHitTestVisible = false, Height = 13, Margin = new Thickness(8, 0, 8, 0) });
    }

    // ---------- Текст песни ----------

    private async void OnLyrics(object sender, RoutedEventArgs e)
    {
        if (!ToggleOff("lyrics")) await ShowLyricsAsync();
    }

    private async Task ShowLyricsAsync()
    {
        var track = _media.Current;
        _lyricsKey = $"{track?.Artist}\n{track?.Title}";
        int request = StartList("lyrics", track is null ? "Текст песни" : "Ищу текст…");
        ListItems.Children.Clear();
        ListItems.Tag = null;
        if (track is null) { ListItems.Children.Add(Caption("Включите музыку, и здесь появятся слова.")); _lyricsTimer.Start(); return; }

        Lyrics? lyrics = null;
        string missing = "Для этой записи текста нет";
        try { lyrics = await _lyricsClient.FindAsync(track.Title, track.Artist, _media.GetTimeline()?.Length); }
        catch (Exception e) when (IsNetwork(e)) { missing = "Не удалось загрузить текст: нет связи с сервисом"; }
        if (request != _listRequest) return;
        ListTitle.Text = track.Title;
        ListItems.Children.Clear();
        ListItems.Tag = lyrics;
        if (lyrics is null) ListItems.Children.Add(Caption(missing));
        else if (lyrics.Synced.Count == 0) ListItems.Children.Add(new TextBlock { Text = lyrics.Plain, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 4), LineHeight = 20 });
        else
            foreach (var (_, text) in lyrics.Synced)
                ListItems.Children.Add(new TextBlock { Text = text == "" ? "♪" : text, TextWrapping = TextWrapping.Wrap, FontSize = 15, FontWeight = FontWeights.SemiBold, Opacity = 0.55, Margin = new Thickness(8, 4, 8, 4) });
        _lyricsTimer.Start();
    }

    private void FollowLyrics()
    {
        var track = _media.Current;
        if ($"{track?.Artist}\n{track?.Title}" != _lyricsKey) { _ = ShowLyricsAsync(); return; }
        if (ListItems.Tag is not Lyrics { Synced.Count: > 0 } lyrics || _media.GetTimeline() is not { } time) return;
        int current = lyrics.IndexAt(time.Position);
        for (int i = 0; i < ListItems.Children.Count; i++)
        {
            var line = (TextBlock)ListItems.Children[i];
            double opacity = i == current ? 1 : 0.55;
            if (line.Opacity == opacity) continue;
            line.Opacity = opacity;
            if (i == current) ListScroll.ScrollToVerticalOffset(line.TranslatePoint(default, ListItems).Y - (ListScroll.ViewportHeight - line.ActualHeight) / 2);
        }
    }

    private static bool IsNetwork(Exception e) => e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IOException;

    // ---------- Погода и календарь ----------

    public void ReloadOnline() => (_weatherNext, _calendarNext) = (default, default);

    private async Task LoadWeatherAsync()
    {
        if (_settings.City is not { } city) _weather = null;
        else
        {
            try
            {
                var loaded = await _weatherClient.GetAsync(city);
                if (city != _settings.City) return; // пока погода загружалась, город сменили
                _weather = loaded;
                CheckWeather();
            }
            catch (Exception e) when (IsNetwork(e))
            {
                _weatherNext = DateTime.Now.AddMinutes(5);
                if (_weather is { } old && old.At < DateTime.Now.AddHours(-3)) _weather = null; // старая погода хуже, чем никакой
            }
        }
        UpdateRain();
        CompactWeather.Text = _weather is { } now ? $"{WeatherNow.Describe(now.Code).Icon} {WeatherNow.Degrees(now.Temperature)}" : "";
        if (_weather is { } w) WeatherButton.Content = $"{WeatherNow.Describe(w.Code).Icon} {WeatherNow.Degrees(w.Temperature)}";
        UpdateTiles();
    }

    private async Task LoadCalendarAsync()
    {
        if (Calendar.Address is not { } address) _events = [];
        else
        {
            try { _events = await Calendar.GetAsync(address); }
            catch (Exception e) when (IsNetwork(e) || e is FormatException) { _calendarNext = DateTime.Now.AddMinutes(3); } // показываем прежние события
        }
        UpdateEvent();
    }

    private void UpdateEvent()
    {
        var now = DateTime.Now;
        // Идущая встреча уступает место следующей за десять минут до её начала.
        var upcoming = _events.Where(e => !e.AllDay && e.End > now && e.Start < now.AddHours(12)).ToList();
        var next = upcoming.Find(e => e.Start > now && e.Start < now.AddMinutes(10)) ?? upcoming.FirstOrDefault();
        EventTile.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        bool soon = next is not null && next.Start < now.AddMinutes(10) && next.Start > now.AddMinutes(-5);
        CompactEvent.Visibility = soon ? Visibility.Visible : Visibility.Collapsed;
        if (next is null) return;

        int minutes = (int)Math.Ceiling((next.Start - now).TotalMinutes);
        string when = minutes <= 0 ? $"идёт до {next.End:HH:mm}" : minutes < 60 ? $"через {minutes} мин" : $"в {next.Start:HH:mm}";
        EventTitle.Text = next.Title;
        EventTime.Text = when;
        CompactEvent.Text = $"{next.Title}, {(minutes <= 0 ? "началось" : when)}";
        JoinButton.Tag = next.Join;
        JoinButton.Visibility = next.Join is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnJoin(object sender, RoutedEventArgs e)
    {
        if (JoinButton.Tag is Uri { Scheme: "https" } link) SetupDialog.Open(link.AbsoluteUri);
    }

    // ---------- Видео YouTube ----------

    private async void OnVideoSeek(object sender, RoutedEventArgs e) => await _media.SeekVideoAsync(int.Parse((string)((Button)sender).Tag));
    private async void OnVideoNext(object sender, RoutedEventArgs e) => await _media.NextVideoAsync();
    private async void OnVideoRate(object sender, RoutedEventArgs e) => await _media.ChangeRateAsync(int.Parse((string)((Button)sender).Tag));

    // ---------- Клавиатура ----------

    /// <summary>Обычно карточка не забирает фокус. Для ввода заметки он нужен, потом возвращается прежнему окну.</summary>
    private void TakeKeyboard(TextBox input)
    {
        if (GetWindow(input) is not { } window || _typing && _typedIn == window) return;
        if (_typing) SetActivatable(_typedIn!, false); // курсор переходит между карточкой и боковой капсулой
        else _typedOver = GetForegroundWindow();
        (_typing, _typedIn) = (true, window);
        SetActivatable(window, true);
        window.Activate();
        input.Focus();
    }

    private void ReleaseKeyboard(Window window)
    {
        if (!_typing || _typedIn != window) return;
        (_typing, _typedIn) = (false, null);
        SetActivatable(window, false);
        if (_typedOver != 0) SetForegroundWindow(_typedOver);
        _typedOver = 0;
    }

    /// <summary>Человек сам перешёл в другое окно: возвращать туда клавиатуру не нужно.</summary>
    private void StopTyping(Window window)
    {
        if (!_typing || _typedIn != window) return;
        (_typing, _typedIn, _typedOver) = (false, null, 0);
        SetActivatable(window, false);
        _closeDelay.Start();
    }

    public static void SetActivatable(Window window, bool on)
    {
        const int noActivate = 0x8000000;
        nint hwnd = new WindowInteropHelper(window).Handle;
        int style = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, on ? style & ~noActivate : style | noActivate);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
}
