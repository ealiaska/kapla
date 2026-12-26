using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace GlassIsland;

public partial class IslandWindow : Window
{
    private enum View { Peek, Compact, Expanded }

    private const double PeekWidth = 120, PeekHeight = 8, CompactHeight = 40, MaxRadius = 26, ScreenGap = 16;
    private const string PlayGlyph = "\uE768", PauseGlyph = "\uE769";
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly TimeSpan OpenTime = TimeSpan.FromMilliseconds(460), CloseTime = TimeSpan.FromMilliseconds(380);
    private static readonly IEasingFunction Ease = new Glide();

    private readonly Settings _settings;
    private readonly Glass _glass = new();
    private readonly PlayerHub _media;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _openDelay = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private readonly DispatcherTimer _glassReturn = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private const int GlassLag = 2; // на сколько кадров стекло придерживается во время раскрытия
    private readonly DispatcherTimer _morphEnd = new();
    private readonly Queue<(int Frame, Action Place)> _glassNext = new();
    private int _frame;
    private readonly DispatcherTimer _noticeTime = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _closeDelay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly SolidColorBrush _accent = new(Colors.White);

    private View _view = View.Compact;
    private Rect _target; // капсула относительно окна
    private (Rect Bounds, double Radius) _shape;
    private double _zoom = 1; // меньше единицы, если карточка выше экрана
    private bool _open, _overMaximized, _overFullscreen, _draggingOut;

    private TimeSpan _focusTotal, _focusLeft;
    private DateTime? _focusEnd; // null, если таймер на паузе или выключен
    private bool _focusDone;
    private bool _hasActions;
    private double _mediaShare = -1; // какая часть трека показана кольцом
    private int _listRequest; // отбрасывает ответы на уже закрытые списки

    private Point? _pressPoint;
    private Vector _grip; // от курсора до середины верха того, что тащат
    private Point _dragged; // середина верха капсулы или карточки, пока её тащат
    private Forms.Screen? _dragScreen; // экран под курсором, пока тащат
    private bool _moving;
    private bool _transparent = true; // прозрачность включена в Windows
    private bool _shown; // первый вид уже показан
    private bool _justDropped; // капсулу только что поставили: наведение не раскрывает её, пока мышь не уйдёт

    public event Action? MenuRequested;

    public IslandWindow(Settings settings, PlayerHub media, HttpClient http, CalendarClient calendar)
    {
        InitializeComponent();
        _settings = settings;
        _media = media;
        (_weatherClient, _lyricsClient, Calendar) = (new WeatherClient(http), new LyricsClient(http), calendar);

        CompactPanel.Effect = ExpandedPanel.Effect = (System.Windows.Media.Effects.Effect)FindResource("TextShade");
        MediaRing.Stroke = TimelineFill.Background = PeekFill.Background = _accent;

        // Подложка владеет этим окном, поэтому Windows всегда держит её строго под ним.
        new WindowInteropHelper(this).Owner = _glass.Handle;

        SourceInitialized += (_, _) => { HideFromAltTab(); _sparks = new Sparks(_glass, new WindowInteropHelper(this).Handle); };
        Loaded += OnLoaded;
        Closed += (_, _) => { _sparks?.Dispose(); _glass.Dispose(); };

        LayoutUpdated += (_, _) => SyncShape();
        CompactPanel.SizeChanged += (_, _) => UpdateView();
        foreach (var item in new UIElement[] { CompactMedia, CompactEvent, CompactFocus, CompactHint, CompactMic, CompactVolume })
            item.IsVisibleChanged += (_, _) => ArrangeCompact();
        ExpandedPanel.SizeChanged += (_, _) => UpdateView();

        // Пока окно едет, WPF присылает ложные «мышь ушла» и «мышь вернулась», поэтому решает настоящее место курсора.
        Capsule.MouseEnter += (_, _) =>
        {
            if (_open) _closeDelay.Start();
            else if (!_justDropped) _openDelay.Start();
        };
        Capsule.MouseLeave += (_, _) =>
        {
            _openDelay.Stop();
            if (!CursorInside()) _justDropped = false;
            _closeDelay.Stop();
            _closeDelay.Start();
        };
        _openDelay.Tick += (_, _) => { _openDelay.Stop(); if (_pressPoint is null && CursorInside()) OpenUnderMouse(); };
        _closeDelay.Tick += (_, _) =>
        {
            // Пока карточка нужна, таймер идёт дальше и сам заметит, что мышь ушла.
            if (_open && (_pressPoint is not null || _typing || _pinned || _draggingOut || CursorInside())) return;
            _closeDelay.Stop();
            SetOpen(false);
        };

        _morphEnd.Tick += (_, _) =>
        {
            _morphEnd.Stop();
            CompositionTarget.Rendering -= OnFrame;
            while (_glassNext.TryDequeue(out var next)) next.Place();
            Stage.Clip = null;
            if (_open) ExpandedPanel.CacheMode = null;
            _switching = false;
            PlaceSparks();
        };
        _glassReturn.Tick += (_, _) => { _glassReturn.Stop(); _glass.Show(); Fade(Veil, false); PlaceSide(); _side?.FadeTo(true); };

        Capsule.MouseLeftButtonDown += OnPress;
        Capsule.MouseMove += OnMove;
        Capsule.MouseLeftButtonUp += OnRelease;
        Capsule.LostMouseCapture += (_, _) => EndMove();
        Capsule.MouseRightButtonUp += (_, e) =>
        {
            // У полей ввода своё меню: вырезать, копировать, вставить.
            for (var at = e.OriginalSource as DependencyObject; at is Visual; at = VisualTreeHelper.GetParent(at))
                if (at is TextBox) return;
            MenuRequested?.Invoke();
        };

        Capsule.DragEnter += OnDrag;
        Capsule.DragOver += OnDrag;
        Capsule.DragLeave += (_, _) => { ShelfArea.BorderBrush = (Brush)FindResource("TileRim"); _closeDelay.Start(); };
        Capsule.Drop += OnDrop;
        EnableDragOut(ShelfAll, () => _settings.Shelf);

        _media.Changed += UpdateMedia;
        _media.TimelineChanged += () => { if (_open) UpdateTimeline(); };
        _media.Notice += ShowNotice;
        _noticeTime.Tick += (_, _) => { _noticeTime.Stop(); NoticeText.Visibility = Visibility.Collapsed; };
        _clock.Tick += (_, _) =>
        {
            CheckForeground();
            if (_justDropped && _pressPoint is null && !CursorInside()) _justDropped = false;
            UpdateClock();
            TickTiles();
            _media.Tick(_open, _overFullscreen);
        };

        SetUpLiving();
        SetUpTiles();
        SystemEvents.UserPreferenceChanged += OnSystemChanged;
        SystemEvents.DisplaySettingsChanged += OnSystemChanged;
        Closed += (_, _) =>
        {
            SystemEvents.UserPreferenceChanged -= OnSystemChanged;
            SystemEvents.DisplaySettingsChanged -= OnSystemChanged;
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyTransparency();
        UpdateMedia();
        UpdateShelf();
        UpdateClock();
        CheckForeground();
        UpdateView();
        _clock.Start();
        try { await _media.StartAsync(); }
        catch (COMException error) { Settings.Log(error); } // без медиаслоя остальное работает
    }

    // ---------- Вид и анимация ----------

    private void OpenUnderMouse()
    {
        SetOpen(true);
        _closeDelay.Start();
    }

    private void SetOpen(bool open)
    {
        if (_open == open) return;
        _open = open;
        if (open)
        {
            if (_focusDone) { _focusDone = false; Glow(false); }
            _media.QueueRefresh();
            UpdateClock();
            // Опрос звука занимает до 15 мс: до первого кадра он задержал бы раскрытие.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (_open) RefreshSound(); });
        }
        else
        {
            _pinned = false;
            CloseList();
            CloseSide();
        }
        UpdateView();
    }

    private void UpdateView()
    {
        if (!IsLoaded) return;
        var place = CurrentPlace();
        // В полоску капсула сжимается только у края: в другом месте экрана она ничего важного не закрывает.
        bool docked = _settings.Y is 0 or 1 && !_moving;
        var view = _open ? View.Expanded : _overMaximized && docked && !_focusDone && !_hinting ? View.Peek : View.Compact;
        FitToScreen();
        var bounds = view switch
        {
            View.Expanded => place.Expanded(new Size(ExpandedPanel.Width * _zoom + 2, ExpandedPanel.ActualHeight * _zoom + 2)),
            View.Compact => place.Compact(CompactPanel.ActualWidth + 2),
            _ => place.Peek(new Size(PeekWidth, PeekHeight)),
        };

        // Окно занимает всю рабочую область и стоит на месте, движется только капсула внутри него. Если двигать само окно,
        // Windows переставляет его раньше, чем WPF перерисует содержимое, и на кадр виден второй виджет.
        // Строка пикселей снизу оставлена, чтобы Windows не приняла окно за полноэкранное.
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var frame = AreaOf(_dragScreen ?? CurrentScreen(), scale);
        frame.Height -= 1 / scale;
        var target = new Rect(bounds.X - frame.X, bounds.Y - frame.Y, bounds.Width, bounds.Height);
        // Где капсула видна сейчас. Окно могло переехать, но для глаза она должна начать движение отсюда.
        var from = Capsule.Margin;
        if (frame.X != Left || frame.Y != Top || frame.Width != Width || frame.Height != Height)
        {
            if (!double.IsNaN(Left)) from = new Thickness(from.Left + Left - frame.X, from.Top + Top - frame.Y, 0, 0);
            (Left, Top, Width, Height) = (frame.X, frame.Y, frame.Width, frame.Height);
            PlaceGlass();
        }
        else if (view == _view && target == _target) return;

        bool changed = view != _view || !_shown;
        (_view, _target, _shown) = (view, target, true);
        PlaceSide();
        // За мышью карточка идёт без анимации, иначе она отставала бы от курсора.
        Duration time = _moving ? TimeSpan.Zero : view == View.Expanded ? OpenTime : CloseTime;
        Animate(Capsule, WidthProperty, target.Width, time);
        Animate(Capsule, HeightProperty, target.Height, time);
        Capsule.BeginAnimation(MarginProperty, new ThicknessAnimation(from, new Thickness(target.X, target.Y, 0, 0), time) { EasingFunction = Ease });
        if (!_moving)
        {
            _morphEnd.Interval = time.TimeSpan + TimeSpan.FromMilliseconds(60);
            _morphEnd.Stop();
            _morphEnd.Start();
            CompositionTarget.Rendering -= OnFrame;
            CompositionTarget.Rendering += OnFrame;
        }
        if (!changed) return;
        _switching = !_moving;
        bool open = view == View.Expanded;
        // Пока карточка движется, она рисуется готовой картинкой: пересчёт всего текста на каждом кадре давал рывки.
        ExpandedPanel.CacheMode = new BitmapCache(scale);
        // Содержимое проявляется чуть позже стекла и выезжает вместе с ним, а не появляется сразу на полпути.
        Fade(ExpandedPanel, open, open ? 70 : 0);
        Animate(ExpandedScale, ScaleTransform.ScaleXProperty, open ? 1 : 0.94, time);
        Animate(ExpandedScale, ScaleTransform.ScaleYProperty, open ? 1 : 0.94, time);
        Animate(ExpandedSlide, TranslateTransform.YProperty, open ? 0 : -10, time);
        Fade(CompactPanel, view == View.Compact, view == View.Compact ? 110 : 0);
        Fade(PeekFill, view == View.Peek);
        ExpandedPanel.IsHitTestVisible = view == View.Expanded;
        UpdateWave();
    }

    private static void Animate(IAnimatable element, DependencyProperty property, double to, Duration time) =>
        element.BeginAnimation(property, new DoubleAnimation(to, time) { EasingFunction = Ease });

    private static void Fade(UIElement element, bool visible, int delay = 0) =>
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(visible ? 1 : 0, TimeSpan.FromMilliseconds(visible ? 260 : 150)) { BeginTime = TimeSpan.FromMilliseconds(delay) });

    /// <summary>В покое капсула показывает время и дату; если что-то происходит, дата уступает место.</summary>
    private void ArrangeCompact()
    {
        bool busy = new UIElement[] { CompactMedia, CompactEvent, CompactFocus, CompactHint, CompactMic, CompactVolume }.Any(item => item.Visibility == Visibility.Visible);
        CompactDivider.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CompactDate.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Уменьшает карточку, если она не помещается на экран по высоте.</summary>
    private void FitToScreen()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double zoom = ExpandedPanel.ActualHeight == 0 ? 1 : Math.Min(1, (AreaOf(CurrentScreen(), scale).Height - ScreenGap - 2) / ExpandedPanel.ActualHeight);
        if (Math.Abs(zoom - _zoom) < 0.001) return;
        _zoom = zoom;
        ExpandedPanel.LayoutTransform = new ScaleTransform(zoom, zoom);
    }

    /// <summary>Подгоняет скругления, содержимое и стекло под текущее место и размер капсулы.</summary>
    private void SyncShape()
    {
        double width = Capsule.ActualWidth, height = Capsule.ActualHeight;
        double radius = Math.Min(height / 2, MaxRadius);
        var shape = (new Rect(Capsule.TranslatePoint(default, this), new Size(width, height)), radius);
        Canvas.SetLeft(CompactPanel, (width - 2 - CompactPanel.ActualWidth) / 2);
        Canvas.SetLeft(ExpandedPanel, (width - 2 - ExpandedPanel.ActualWidth * _zoom) / 2);
        PlaceSparks();
        if (shape == _shape) return;
        _shape = shape;
        Capsule.CornerRadius = new CornerRadius(radius);
        Veil.CornerRadius = new CornerRadius(Surface.Radius = Math.Max(0, radius - 1));

        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var b = shape.Item1;
        bool morphing = _morphEnd.IsEnabled;
        // Содержимое не должно выглядывать прямыми углами из-за скругления.
        Stage.Clip = morphing ? new RectangleGeometry(new Rect(0, 0, Math.Max(0, width - 2), Math.Max(0, height - 2)), Math.Max(0, radius - 1), Math.Max(0, radius - 1)) : null;

        Action place = () => _glass.SetShape((float)(b.X * scale), (float)(b.Y * scale), (float)(width * scale), (float)(height * scale), (float)(radius * scale), (float)scale);
        if (!morphing) { _glassNext.Clear(); place(); return; }
        // Слой стекла попадает на экран раньше, чем кадр WPF. Без этой задержки стекло обгоняло бы карточку.
        _glassNext.Enqueue((_frame + GlassLag, place));
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        _frame++;
        while (_glassNext.TryPeek(out var next) && next.Frame <= _frame) _glassNext.Dequeue().Place();
    }

    private void Glow(bool on)
    {
        if (!on)
        {
            Capsule.BorderBrush = (Brush)FindResource("Rim");
            return;
        }
        var brush = new SolidColorBrush(_accent.Color);
        Capsule.BorderBrush = brush;
        brush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromSeconds(0.9))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }

    /// <summary>Заливка стекла для меню и окон: та же, что у капсулы сейчас.</summary>
    public static Brush GlassFill { get; private set; } = new SolidColorBrush(Color.FromArgb(0xF7, 0x24, 0x24, 0x24));
    public bool IsHiddenByFullscreen => _overFullscreen;

    private void ApplyTransparency()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        bool transparent = _transparent = key?.GetValue("EnableTransparency") is not 0;
        // Стекло без цвета, блики рисует Liquid. Затемнение слабое, на светлом фоне белому тексту помогает тень TextShade.
        Capsule.Background = transparent
            ? new SolidColorBrush(Color.FromArgb(0x4D, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(0xF7, 0x24, 0x24, 0x24));
        GlassFill = Capsule.Background;
        UpdateRain();
    }

    private void OnSystemChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        ApplyTransparency();
        UpdateView();
    });

    // ---------- Положение ----------

    private Placement CurrentPlace()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (_moving) return Placement.Free(_dragged);
        return Placement.OnScreen(AreaOf(CurrentScreen(), scale), _settings.X, _settings.Y);
    }

    private Forms.Screen CurrentScreen() => Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _settings.Monitor) ?? Forms.Screen.PrimaryScreen!;

    private static Rect AreaOf(Forms.Screen screen, double scale)
    {
        var area = screen.WorkingArea;
        return new Rect(area.X / scale, area.Y / scale, area.Width / scale, area.Height / scale);
    }

    private void PlaceGlass()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _glass.Place((int)Math.Round(Left * scale), (int)Math.Round(Top * scale), (int)(Width * scale), (int)(Height * scale), !_overFullscreen);
    }

    public void ResetPosition()
    {
        (_settings.Monitor, _settings.X, _settings.Y) = ("", 0.5, 0);
        UpdateView();
        _settings.Save();
    }

    /// <summary>Курсор в координатах экрана. Берётся у Windows: положение относительно окна отстаёт, пока окно само едет.</summary>
    private Point CursorPoint()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        GetCursorPos(out var point);
        return new Point(point.X / scale, point.Y / scale);
    }

    private bool CursorInside() => new Rect(Left + _target.X, Top + _target.Y, _target.Width, _target.Height).Contains(CursorPoint()) || _side?.Holds(CursorPoint()) == true;

    /// <summary>Не даёт утащить капсулу или карточку за край того экрана, где сейчас курсор: иначе она отпрыгнула бы назад при отпускании.</summary>
    private Point KeepOnScreen(Point anchor, Point cursor)
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _dragScreen = Forms.Screen.FromPoint(new System.Drawing.Point((int)(cursor.X * scale), (int)(cursor.Y * scale)));
        return Placement.Keep(AreaOf(_dragScreen, scale), anchor, DraggedSize());
    }

    private Size DraggedSize() => _open
        ? new Size(ExpandedPanel.Width * _zoom + 2, ExpandedPanel.ActualHeight * _zoom + 2)
        : new Size(CompactPanel.ActualWidth + 2, CompactHeight);

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        _openDelay.Stop(); // пока кнопка нажата, вид не меняется
        _pressPoint = CursorPoint();
        Capsule.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_pressPoint is not { } start) return;
        var cursor = CursorPoint();
        if (!_moving)
        {
            if ((cursor - start).Length < 5) return;
            // Капсулу и карточку тащат за то место, где взяли. Полоска слишком тонкая: она превращается в капсулу под курсором.
            _grip = _view == View.Peek
                ? new Vector(0, -CompactHeight / 2)
                : new Point(Left + _target.X + _target.Width / 2, Top + _target.Y) - start;
            _moving = true;
            // Стекло и содержимое Windows рисует независимо, и на ходу они расходятся на кадр. Поэтому в пути размытия нет, его заменяет плотный фон.
            _glassReturn.Stop();
            _glass.Hide();
            _side?.FadeTo(false); // вернётся, когда карточку поставят
            Veil.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(80)));
        }
        _dragged = KeepOnScreen(cursor + _grip, cursor);
        UpdateView();
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        bool click = _pressPoint is not null && !_moving;
        Capsule.ReleaseMouseCapture();
        if (click) OpenUnderMouse();
    }

    private void EndMove()
    {
        _pressPoint = null;
        if (!_moving) return;
        _moving = false;
        _dragScreen = null;
        _glassReturn.Start(); // когда капсула встанет на место

        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point((int)(_dragged.X * scale), (int)((_dragged.Y + CompactHeight / 2) * scale)));
        (_settings.X, _settings.Y) = Placement.Drop(AreaOf(screen, scale), _dragged, DraggedSize());
        _justDropped = !_open;
        _switching = true;
        if (_open) _closeDelay.Start();
        _settings.Monitor = screen.Primary ? "" : screen.DeviceName;
        UpdateView();
        if (!_morphEnd.IsEnabled) _switching = false; // осталась на том же месте
        CheckForeground();
        _settings.Save();
    }

    /// <summary>Узнаёт, не развёрнуто ли активное окно и не занимает ли оно весь экран.</summary>
    public void CheckForeground()
    {
        nint hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out int pid);
        if (hwnd == 0 || pid == Environment.ProcessId) return;

        var name = new StringBuilder(128);
        GetClassName(hwnd, name, name.Capacity);
        // Рабочий стол, «Пуск», поиск и Alt+Tab тоже занимают весь экран, но это не приложения.
        bool shell = name.ToString() is "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "ForegroundStaging" or "Shell_TrayWnd";

        bool fullscreen = false, maximized = false;
        nint monitor = MonitorFromWindow(hwnd, 2);
        if (!shell && monitor == CapsuleMonitor())
        {
            maximized = _settings.ShrinkOnMaximized && IsZoomed(hwnd);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            // У развёрнутого окна рамка выходит за экран, если панель задач скрыта, поэтому нужен заголовок.
            bool hasCaption = (GetWindowLong(hwnd, GwlStyle) & WsCaption) == WsCaption;
            if (GetMonitorInfo(monitor, ref info) && GetWindowRect(hwnd, out var r))
                fullscreen = !(hasCaption && IsZoomed(hwnd))
                    && r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
        }

        if (fullscreen != _overFullscreen)
        {
            _overFullscreen = fullscreen;
            Visibility = fullscreen ? Visibility.Hidden : Visibility.Visible;
            if (fullscreen) CloseSide();
            PlaceGlass();
            UpdateWave();
        }
        if (maximized != _overMaximized)
        {
            _overMaximized = maximized;
            UpdateView();
        }
    }

    private nint CapsuleMonitor()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int x = (int)((Left + _target.X + _target.Width / 2) * scale), y = (int)((Top + _target.Y + _target.Height / 2) * scale);
        return MonitorFromPoint(new Point32 { X = x, Y = y }, 2);
    }

    private void HideFromAltTab()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | 0x80 | 0x8000000); // TOOLWINDOW | NOACTIVATE
    }

    // ---------- Часы и фокус ----------

    private void UpdateClock()
    {
        var now = DateTime.Now;
        CompactTime.Text = ExpandedTime.Text = now.ToString("HH:mm");
        // Рядом с зарядом наушников полный день недели не помещается.
        ExpandedDate.Text = now.ToString(ExpandedPhones.Visibility == Visibility.Visible ? "ddd, d MMMM" : "dddd, d MMMM", Russian);
        CompactDate.Text = now.ToString("ddd, d MMM", Russian).TrimEnd('.');

        if (_focusEnd is { } end)
        {
            _focusLeft = end - now;
            if (_focusLeft <= TimeSpan.Zero) FinishFocus();
        }
        UpdateFocus();
        if (_open || CompactMedia.Visibility == Visibility.Visible && _ticks % 3 == 0) UpdateTimeline();
    }

    private void UpdateFocus()
    {
        bool active = _focusLeft > TimeSpan.Zero;
        FocusPresets.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        FocusControls.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        CompactFocus.Visibility = active || _focusDone ? Visibility.Visible : Visibility.Collapsed;
        FocusPauseButton.Content = _focusEnd is null ? "Продолжить" : "Пауза";

        // Округление вверх, чтобы 25 минут начинались с 25:00.
        string left = Format(TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, _focusLeft.TotalSeconds))));
        // Закрытая карточка хранится готовой картинкой: смена цифр в ней каждую секунду пересоздавала бы её целиком.
        if (_open) FocusText.Text = active ? $"Фокус  {left}" : "Фокус";

        double share = _focusDone ? 1 : active ? _focusLeft / _focusTotal : 0;
        UpdateCandle(active, share);
        PeekFill.Width = active ? share * (PeekWidth - 2) : 0;
    }

    private void OnFocusStart(object sender, RoutedEventArgs e)
    {
        _focusTotal = _focusLeft = TimeSpan.FromMinutes(int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture));
        _focusEnd = DateTime.Now + _focusLeft;
        UpdateFocus();
    }

    private void OnFocusPause(object sender, RoutedEventArgs e)
    {
        if (_focusEnd is { } end)
        {
            _focusLeft = end - DateTime.Now;
            _focusEnd = null;
        }
        else
        {
            _focusEnd = DateTime.Now + _focusLeft;
        }
        UpdateFocus();
    }

    private void OnFocusReset(object sender, RoutedEventArgs e)
    {
        _focusEnd = null;
        _focusLeft = TimeSpan.Zero;
        UpdateFocus();
    }

    private void FinishFocus()
    {
        _focusEnd = null;
        _focusLeft = TimeSpan.Zero;
        SystemSounds.Asterisk.Play();
        if (_open) return; // пользователь и так смотрит на виджет
        _focusDone = true;
        Glow(true);
        UpdateView();
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{(int)t.TotalMinutes}:{t:ss}";

    // ---------- Плеер ----------

    private void UpdateMedia()
    {
        var track = _media.Current;
        CompactMedia.Visibility = track is { IsPlaying: true } ? Visibility.Visible : Visibility.Collapsed;
        UpdateWave();
        UpdateActions();
        // Без музыки плеер нужен, только если есть что нажать: выбрать устройство или открыть видео.
        MediaSection.Visibility = track is null && !_hasActions ? Visibility.Collapsed : Visibility.Visible;
        SourceText.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
        track ??= new Track("Ничего не играет", "", "", false, false, false, false, false, 0);

        CompactTitle.Text = TitleText.Text = track.Title;
        ArtistText.Text = track.Artist;
        ArtistText.Visibility = track.Artist == "" ? Visibility.Collapsed : Visibility.Visible;
        SourceText.Text = track.SourceCount > 1 ? $"{track.Source}  ⇄" : track.Source;
        SourceText.Cursor = track.SourceCount > 1 ? Cursors.Hand : null;
        SourceText.ToolTip = track.SourceCount > 1 ? "Переключить источник" : null;

        PlayButton.Content = track.IsPlaying ? PauseGlyph : PlayGlyph;
        PlayButton.IsEnabled = track.CanToggle;
        PreviousButton.IsEnabled = track.CanPrevious;
        NextButton.IsEnabled = track.CanNext;
        Timeline.Cursor = track.CanSeek ? Cursors.Hand : null;

        Art.Background = CompactArt.Background = _media.Art is { } art
            ? new ImageBrush(art) { Stretch = Stretch.UniformToFill }
            : (Brush)FindResource("Soft");
        ArtPlaceholder.Visibility = _media.Art is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimeline();
    }

    private void UpdateTimeline()
    {
        var timeline = _media.GetTimeline();
        // Длина штриха измеряется в толщинах линии: окружность π·(28−2) при толщине 2. Шаг в градус, чтобы не перерисовывать капсулу зря.
        double share = timeline is { } p && p.Length > TimeSpan.Zero ? Math.Round(Math.Clamp(p.Position / p.Length, 0, 1) * 360) / 360 : 0;
        MediaRing.Visibility = share > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (share != _mediaShare) MediaRing.StrokeDashArray = [(_mediaShare = share) * Math.PI * 26 / 2, 100];
        if (!_open) return; // в закрытом виде видно только кольцо
        TimelineSection.Visibility = timeline is null ? Visibility.Collapsed : Visibility.Visible;
        if (timeline is not { } t) return;
        PositionText.Text = Format(t.Position);
        LengthText.Text = Format(t.Length);
        TimelineFill.Width = Timeline.ActualWidth * (t.Position / t.Length);
    }

    private async void OnToggle(object sender, RoutedEventArgs e) => await _media.ToggleAsync();
    private async void OnNext(object sender, RoutedEventArgs e) => await _media.NextAsync();
    private async void OnPrevious(object sender, RoutedEventArgs e) => await _media.PreviousAsync();

    private async void OnSeek(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // иначе начнётся перетаскивание капсулы
        if (_media.Current is { CanSeek: true })
            await _media.SeekAsync(e.GetPosition(Timeline).X / Timeline.ActualWidth);
    }

    private void OnSourceClick(object sender, MouseButtonEventArgs e)
    {
        if (_media.Current is not { SourceCount: > 1 }) return;
        e.Handled = true;
        _media.NextSource();
    }

    // ---------- Действия Spotify и браузера ----------

    private void UpdateActions()
    {
        static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        bool? liked = _media.Liked;
        Show(LikeButton, liked is not null);
        LikeButton.Content = liked == true ? "\uEB52" : "\uEB51";
        LikeButton.Foreground = liked == true ? _accent : Brushes.White;
        string likeName = liked == true ? "Убрать «Нравится»" : "Нравится";
        LikeButton.ToolTip = likeName;
        System.Windows.Automation.AutomationProperties.SetName(LikeButton, likeName);

        Show(PlaylistButton, _media.IsSpotify);
        Show(QueueButton, _media.IsSpotify);
        Show(DevicesButton, _media.Spotify.IsConnected);
        Show(OpenTabButton, _media.Tab is not null);

        int others = _media.AudibleTabs.Count(t => t.Id != _media.Tab?.Id);
        Show(TabsButton, others > 0);
        TabsButton.ToolTip = $"Другие вкладки со звуком: {others}";

        var video = _media.Video;
        Show(PipButton, video is not null);
        double? rate = _media.Controlled?.YouTube?.Rate;
        Show(VideoRow, rate is not null);
        RateText.Text = $"{rate:0.##}×";
        PipText.Text = video?.YouTube?.Pip == true ? "Вернуть видео во вкладку" : "Картинка в картинке";
        _hasActions = video is not null || _media.Spotify.IsConnected || others > 0;
    }

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        NoticeText.Visibility = Visibility.Visible;
        _noticeTime.Stop();
        _noticeTime.Start();
    }

    private async Task ShowListAsync(string title, string empty, Task<List<ListEntry>?> loading)
    {
        OpenList("media");
        int request = _listRequest;
        ListTitle.Text = loading.IsCompleted ? title : $"{title}: загрузка…";
        ListItems.Children.Clear();

        var entries = await loading;
        if (request != _listRequest) return;
        if (entries is null) { CloseList(); return; }
        ListTitle.Text = entries.Count == 0 ? empty : title;
        ListScroll.ScrollToTop();
        foreach (var entry in entries) ListItems.Children.Add(CreateRow(entry));
    }

    private UIElement CreateRow(ListEntry entry, bool closes = true)
    {
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        text.Inlines.Add(entry.Text);
        if (entry.Detail != "") text.Inlines.Add(new System.Windows.Documents.Run($"  {entry.Detail}") { Foreground = (Brush)FindResource("Muted") });
        if (entry.Action is not { } action)
        {
            text.Margin = new Thickness(8, 5, 8, 5);
            return text;
        }
        var row = new Button { Content = text, Height = 28, Padding = new Thickness(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(row, entry.Text);
        row.Click += async (_, _) => { if (closes) CloseList(); await action(); };
        return row;
    }

    private void OnListClose(object sender, RoutedEventArgs e) => CloseList();
    private async void OnLike(object sender, RoutedEventArgs e) => await _media.ToggleLikeAsync();
    private async void OnPlaylists(object sender, RoutedEventArgs e) => await ShowListAsync("Добавить в плейлист", "Нет плейлистов, в которые можно добавлять", _media.Spotify.GetPlaylistsAsync());
    private async void OnQueue(object sender, RoutedEventArgs e) => await ShowListAsync("Дальше в очереди", "Очередь пуста", _media.Spotify.GetQueueAsync());
    private async void OnDevices(object sender, RoutedEventArgs e) => await ShowListAsync("Где играть", "Откройте Spotify на каком-нибудь устройстве", _media.Spotify.GetDevicesAsync());

    private async void OnPip(object sender, RoutedEventArgs e)
    {
        PipButton.IsEnabled = false; // второй щелчок во время открытия сразу закрыл бы окно
        try { await _media.TogglePipAsync(); }
        finally { PipButton.IsEnabled = true; }
    }

    private async void OnOpenTab(object sender, RoutedEventArgs e)
    {
        if (_media.Tab is { } tab) await _media.Browser.FocusAsync(tab);
    }

    private async void OnTabs(object sender, RoutedEventArgs e)
    {
        List<ListEntry> tabs = [.. _media.AudibleTabs.Where(t => t.Id != _media.Tab?.Id)
            .Select(t => new ListEntry(t.Title, t.Site, () => _media.Browser.FocusAsync(t)))];
        await ShowListAsync("Вкладки со звуком", "Других вкладок со звуком нет", Task.FromResult<List<ListEntry>?>(tabs));
    }

    // ---------- Полка ----------

    private void OnDrag(object sender, DragEventArgs e)
    {
        bool accept = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop);
        // Link: источник видит, что файл никуда не переносится.
        e.Effects = !accept ? DragDropEffects.None
            : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.Copy;
        e.Handled = true;
        if (!accept) return;
        _closeDelay.Stop();
        ShelfArea.BorderBrush = _accent;
        if (_kind != "") CloseList(); // полка скрыта под списком
        SetOpen(true);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        OnDrag(sender, e);
        ShelfArea.BorderBrush = (Brush)FindResource("TileRim");
        if (e.Effects != DragDropEffects.None && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _settings.Shelf = [.. _settings.Shelf.Union(files, StringComparer.OrdinalIgnoreCase)];
            _settings.Save();
            UpdateShelf();
        }
        _closeDelay.Start();
    }

    private void OnShelfClear(object sender, RoutedEventArgs e)
    {
        _settings.Shelf.Clear();
        _settings.Save();
        UpdateShelf();
    }

    private void UpdateShelf()
    {
        int count = _settings.Shelf.Count;
        ShelfHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfHeader.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShelfCount.Text = $"На полке: {count}";
        ShelfItems.Children.Clear();
        foreach (string path in _settings.Shelf) ShelfItems.Children.Add(CreateChip(path));
    }

    private Border CreateChip(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var remove = new Button
        {
            Style = (Style)FindResource("Icon"), Content = "\uE711", FontSize = 9, Height = 20, MinWidth = 20, Margin = new Thickness(4, 0, 0, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(remove, $"Убрать с полки: {name}");
        remove.Click += (_, _) =>
        {
            _settings.Shelf.Remove(path);
            _settings.Save();
            UpdateShelf();
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = name == "" ? path : name, MaxWidth = 130, FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(remove);
        var chip = new Border
        {
            Background = (Brush)FindResource("Soft"), CornerRadius = new CornerRadius(13), Padding = new Thickness(10, 3, 4, 3),
            Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = path, Child = row,
        };
        EnableDragOut(chip, () => [path]);
        return chip;
    }

    private void EnableDragOut(Border source, Func<IEnumerable<string>> getPaths)
    {
        Point? press = null;
        source.MouseLeftButtonDown += (_, e) => { press = e.GetPosition(this); e.Handled = true; };
        source.MouseLeftButtonUp += (_, _) => press = null;
        source.MouseLeave += (_, _) => press = null;
        source.MouseMove += (_, e) =>
        {
            if (press is not { } start || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(this) - start).Length < 4) return;
            press = null;
            string[] existing = [.. getPaths().Where(p => File.Exists(p) || Directory.Exists(p))];
            if (existing.Length == 0)
            {
                source.Opacity = 0.4;
                source.ToolTip = "Файл не найден: его переместили или удалили";
                return;
            }
            _draggingOut = true;
            // Только копирование: Проводник иначе перенёс бы оригинал.
            try { DragDrop.DoDragDrop(source, new DataObject(DataFormats.FileDrop, existing), DragDropEffects.Copy); }
            finally { _draggingOut = false; }
            if (!Capsule.IsMouseOver) _closeDelay.Start();
        };
    }

    // ---------- Win32 ----------

    private const int GwlStyle = -16, GwlExStyle = -20, WsCaption = 0xC00000;

    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect32 Monitor, Work; public int Flags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point32 point);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point32 point, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect32 rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowLong(nint hwnd, int index, int value);
}
