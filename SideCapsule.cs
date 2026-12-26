using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace GlassIsland;

/// <summary>Отдельная капсула рядом с карточкой: система, калькулятор, погода и календарь.</summary>
public sealed class SideCapsule : GlassWindow
{
    private const double Gap = 12, PanelWidth = 330;

    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _turn = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

    public StackPanel Items { get; } = new();
    /// <summary>Место стекла на экране.</summary>
    public Rect Bounds { get; private set; }

    public SideCapsule(RoutedEventHandler turnMonth, Action close) : base(topmost: true)
    {
        Title = "Kapla";
        Width = PanelWidth + 2 * ShadowRoom;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var cross = SmallButton("\uE711", "Закрыть", (_, _) => close());
        DockPanel.SetDock(cross, Dock.Right);
        _turn.Children.Add(SmallButton("\uE76B", "Предыдущий месяц", turnMonth, "-1"));
        _turn.Children.Add(SmallButton("\uE76C", "Следующий месяц", turnMonth, "1"));
        DockPanel.SetDock(_turn, Dock.Right);
        var header = new DockPanel { Margin = new Thickness(10, 0, 0, 6) };
        header.Children.Add(cross);
        header.Children.Add(_turn);
        header.Children.Add(_title);
        DockPanel.SetDock(header, Dock.Top);
        _scroll.Content = Items;
        var page = new DockPanel { Margin = new Thickness(12, 10, 12, 12) };
        page.Children.Add(header);
        page.Children.Add(_scroll);
        Inner = page;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) close(); };
        // Как и карточка, капсула не забирает фокус у программы, в которой работает человек.
        SourceInitialized += (_, _) => IslandWindow.SetActivatable(this, false);
    }

    private Button SmallButton(string glyph, string name, RoutedEventHandler click, string? tag = null)
    {
        var button = new Button { Style = (Style)FindResource("Icon"), Content = glyph, FontSize = 10, Height = 26, MinWidth = 26, Tag = tag, ToolTip = name };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += click;
        return button;
    }

    public void SetHeader(string title, bool month)
    {
        _title.Text = title;
        _turn.Visibility = month ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ScrollToTop() => _scroll.ScrollToTop();

    /// <summary>Ставит капсулу сбоку от карточки: справа, а если там тесно, слева.</summary>
    public void PlaceBy(Rect card, Rect area)
    {
        MaxHeight = area.Height + 2 * ShadowRoom;
        double height = Math.Max(0, ActualHeight - 2 * ShadowRoom);
        double right = area.Right - card.Right - Gap, left = card.Left - area.Left - Gap;
        double x = right >= PanelWidth || right >= left ? card.Right + Gap : card.Left - Gap - PanelWidth;
        // Карточка внизу экрана раскрывается вверх, поэтому там выравниваются нижние края.
        double y = card.Top + card.Height / 2 > area.Top + area.Height / 2 ? card.Bottom - height : card.Top;
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - PanelWidth));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height));
        Bounds = new Rect(x, y, PanelWidth, height);
        (Left, Top) = (x - ShadowRoom, y - ShadowRoom);
    }

    /// <summary>Курсор над капсулой или в промежутке между ней и карточкой.</summary>
    public bool Holds(Point cursor)
    {
        var zone = Bounds;
        zone.Inflate(Gap + 2, 0);
        return zone.Contains(cursor);
    }
}
