using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace GlassIsland;

/// <summary>Окно из того же стекла, что и капсула: размытие, кромка, скругление и мягкая тень.</summary>
public abstract class GlassWindow : Window
{
    protected const double ShadowRoom = 22; // поля вокруг стекла, в которых видна тень
    private const double Radius = 22;

    private readonly Glass _glass;
    private readonly Border _veil = new() { Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x1C, 0x1C, 0x1C)), CornerRadius = new CornerRadius(Radius - 1), Opacity = 0, IsHitTestVisible = false };
    private readonly ContentPresenter _inner = new();
    private readonly Border _frame;

    protected GlassWindow(bool topmost)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        UseLayoutRounding = true;
        Topmost = topmost;
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var layers = new Grid();
        layers.Children.Add(_veil);
        layers.Children.Add(new Liquid { Radius = Radius - 1 });
        _inner.Effect = (System.Windows.Media.Effects.Effect)FindResource("TextShade");
        layers.Children.Add(_inner);
        _frame = new Border
        {
            Margin = new Thickness(ShadowRoom), CornerRadius = new CornerRadius(Radius), BorderThickness = new Thickness(1),
            BorderBrush = (Brush)FindResource("Rim"), Background = IslandWindow.GlassFill, Child = layers,
        };
        Content = _frame;

        _glass = new Glass(topmost);
        _glass.Hide();
        new WindowInteropHelper(this).Owner = _glass.Handle; // Windows держит стекло строго под окном
        LayoutUpdated += (_, _) => PlaceGlass();
        LocationChanged += (_, _) => PlaceGlass();
        Loaded += (_, _) =>
        {
            PlaceGlass();
            _frame.Opacity = 0;
            FadeTo(true);
        };
        Closed += (_, _) => _glass.Dispose();
    }

    protected UIElement Inner { set => _inner.Content = value; }

    public void FadeTo(bool visible)
    {
        _glass.Fade(visible ? 1 : 0);
        _frame.BeginAnimation(OpacityProperty, new DoubleAnimation(visible ? 1 : 0, TimeSpan.FromMilliseconds(180)));
    }

    /// <summary>Закрывает окно, когда оно растает.</summary>
    public void FadeOut()
    {
        IsHitTestVisible = false;
        FadeTo(false);
        var end = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        end.Tick += (_, _) => { end.Stop(); Close(); };
        end.Start();
    }

    /// <summary>Позволяет таскать окно за любое свободное место.</summary>
    protected void AllowDrag() => _frame.MouseLeftButtonDown += (_, _) =>
    {
        // Стекло и содержимое на ходу расходятся на кадр, поэтому размытие в пути заменяет плотный фон, как у капсулы.
        _glass.Hide();
        _veil.Opacity = 1;
        DragMove();
        _veil.Opacity = 0;
        _glass.Show();
    };

    private void PlaceGlass()
    {
        if (!IsLoaded || !IsVisible || _glass.Handle == 0) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _glass.Place((int)Math.Round(Left * scale), (int)Math.Round(Top * scale), (int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale), true);
        var at = _frame.TranslatePoint(default, this);
        _glass.SetShape((float)(at.X * scale), (float)(at.Y * scale), (float)(_frame.ActualWidth * scale), (float)(_frame.ActualHeight * scale), (float)(Radius * scale), (float)scale);
    }
}

/// <param name="Checked">Состояние переключателя; null, если это обычная команда.</param>
/// <param name="Children">Пункты следующей страницы.</param>
public sealed record MenuEntry(string Glyph, string Text, Action? Run, Func<bool>? Checked = null, List<MenuEntry?>? Children = null);

/// <summary>Меню капсулы и значка в трее. Пустая запись в списке рисует черту.</summary>
public sealed class GlassMenu : GlassWindow
{
    private static GlassMenu? _current;

    private readonly StackPanel _rows = new() { Margin = new Thickness(6) };
    private readonly List<MenuEntry?> _root;
    private readonly Forms.Screen _screen;
    private readonly System.Drawing.Point _cursor;
    private bool _closing;

    private GlassMenu(List<MenuEntry?> root) : base(topmost: true)
    {
        _root = root;
        _cursor = Forms.Cursor.Position;
        _screen = Forms.Screen.FromPoint(_cursor);
        Title = "Меню";
        Width = 312 + 2 * ShadowRoom;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        KeyboardNavigation.SetDirectionalNavigation(_rows, KeyboardNavigationMode.Cycle);
        Inner = new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Fill(_root, null);

        SizeChanged += (_, _) => Place();
        Closing += (_, _) => _closing = true;
        Closed += (_, _) => { if (_current == this) _current = null; };
        Deactivated += (_, _) => Dismiss();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Dismiss();
            // Первая стрелка выбирает первый пункт.
            else if (e.Key is Key.Down or Key.Up && Keyboard.FocusedElement is not Button) { _rows.Children.OfType<Button>().First().Focus(); e.Handled = true; }
        };
    }

    public static void Open(List<MenuEntry?> entries)
    {
        _current?.Dismiss();
        _current = new GlassMenu(entries);
        _current.Show();
        _current.Activate();
        SetForegroundWindow(new WindowInteropHelper(_current).Handle); // иначе меню не закроется по щелчку мимо него
    }

    private void Dismiss()
    {
        if (!_closing) Close();
    }

    /// <summary>Ставит меню углом к курсору и не даёт ему выйти за край экрана.</summary>
    private void Place()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var area = _screen.WorkingArea;
        double left = area.Left / scale, top = area.Top / scale, right = area.Right / scale, bottom = area.Bottom / scale;
        double x = _cursor.X / scale, y = _cursor.Y / scale, width = ActualWidth - 2 * ShadowRoom, height = ActualHeight - 2 * ShadowRoom;
        MaxHeight = bottom - top + 2 * ShadowRoom;
        if (x + width > right) x -= width;
        if (y + height > bottom) y -= height;
        Left = Math.Clamp(x, left, Math.Max(left, right - width)) - ShadowRoom;
        Top = Math.Clamp(y, top, Math.Max(top, bottom - height)) - ShadowRoom;
    }

    private void Fill(List<MenuEntry?> entries, string? title)
    {
        bool byKeyboard = Keyboard.FocusedElement is Button { IsKeyboardFocused: true } && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        _rows.Children.Clear();
        if (title is not null)
        {
            _rows.Children.Add(Row(new MenuEntry("\uE76B", title, null, Children: _root), back: true));
            _rows.Children.Add(Line());
        }
        foreach (var entry in entries) _rows.Children.Add(entry is null ? Line() : Row(entry, back: false));
        if (byKeyboard) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _rows.Children.OfType<Button>().First().Focus());
    }

    private static Border Line() => new() { Height = 1, Margin = new Thickness(12, 5, 12, 5), Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)) };

    private Button Row(MenuEntry entry, bool back)
    {
        var content = new DockPanel();
        if (entry.Glyph != "")
        {
            var glyph = new TextBlock { Style = (Style)FindResource("Glyph"), Text = entry.Glyph, Width = 28, FontSize = back ? 11 : 15 };
            content.Children.Add(glyph);
        }
        Border? knob = null, track = null;
        if (entry.Checked is not null)
        {
            knob = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(3, 0, 3, 0) };
            track = new Border { Width = 32, Height = 18, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Child = knob };
            DockPanel.SetDock(track, Dock.Right);
            content.Children.Add(track);
        }
        else if (entry.Children is not null && !back)
        {
            var next = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "\uE76C", FontSize = 11, Margin = new Thickness(10, 0, 4, 0) };
            DockPanel.SetDock(next, Dock.Right);
            content.Children.Add(next);
        }
        content.Children.Add(new TextBlock { Text = entry.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = back ? FontWeights.SemiBold : FontWeights.Normal });

        var row = new Button { Content = content, Height = 34, Padding = new Thickness(12, 0, 10, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = true, FocusVisualStyle = (Style)FindResource("KeyFocus") };
        Shape.SetRadius(row, new CornerRadius(12));

        void ShowState()
        {
            if (entry.Checked is not { } check || track is null || knob is null) return;
            bool on = check();
            track.Background = (Brush)FindResource(on ? "Primary" : "Soft");
            knob.Background = on ? Brushes.White : (Brush)FindResource("Muted");
            knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            System.Windows.Automation.AutomationProperties.SetName(row, $"{entry.Text}: {(on ? "включено" : "выключено")}");
        }

        if (entry.Checked is null) System.Windows.Automation.AutomationProperties.SetName(row, back ? $"Назад: {entry.Text}" : entry.Text);
        ShowState();
        row.Click += (_, _) =>
        {
            if (entry.Children is { } children) { Fill(children, back ? null : entry.Text); return; }
            if (entry.Checked is null) Dismiss(); // переключатели меню не закрывают
            entry.Run?.Invoke();
            ShowState();
        };
        return row;
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
}

/// <summary>Короткое сообщение в углу экрана. Не забирает фокус и само исчезает.</summary>
public sealed class GlassToast : GlassWindow
{
    private static GlassToast? _current;

    private GlassToast(string text) : base(topmost: true)
    {
        Title = "Kapla";
        Width = 340 + 2 * ShadowRoom;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var body = new StackPanel { Margin = new Thickness(18, 14, 18, 16), Background = Brushes.Transparent };
        body.Children.Add(new TextBlock { Text = "Kapla", FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 4) });
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Inner = body;
        SizeChanged += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            (Left, Top) = (area.Right - ActualWidth + ShadowRoom - 14, area.Bottom - ActualHeight + ShadowRoom - 14);
        };
        var life = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        life.Tick += (_, _) => { if (!IsMouseOver) Close(); };
        MouseLeftButtonUp += (_, _) => Close();
        Closed += (_, _) => { life.Stop(); if (_current == this) _current = null; };
        life.Start();
    }

    public static void Show(string text)
    {
        _current?.Close();
        _current = new GlassToast(text);
        _current.Show();
    }
}
