using System.Windows;

namespace GlassIsland;

/// <summary>
/// Считает, где на экране стоит капсула и куда раскрывается карточка.
/// Капсула в верхней половине экрана раскрывается вниз, в нижней вверх; за край экрана карточка не выходит.
/// </summary>
public readonly struct Placement
{
    private const double Gap = 8, Snap = 14, CompactHeight = 40;

    private readonly Rect? _area; // null, пока капсулу тащат: тогда её ничто не держит
    private readonly Point _anchor; // середина верха компактной капсулы

    private Placement(Rect? area, Point anchor) => (_area, _anchor) = (area, anchor);

    public static Placement Free(Point anchor) => new(null, anchor);

    /// <param name="x">Доля ширины экрана, 0…1.</param>
    /// <param name="y">Доля высоты экрана, 0…1.</param>
    public static Placement OnScreen(Rect area, double x, double y) => new(area, new Point(
        area.X + Math.Clamp(x, 0, 1) * area.Width,
        area.Y + Gap + Math.Clamp(y, 0, 1) * (area.Height - 2 * Gap - CompactHeight)));

    /// <summary>Сдвигает середину верха так, чтобы фигура целиком осталась на экране.</summary>
    public static Point Keep(Rect area, Point anchor, Size size) => new(
        Limit(anchor.X, area.X + Gap + size.Width / 2, area.Right - Gap - size.Width / 2),
        Limit(anchor.Y, area.Y + Gap, area.Bottom - Gap - size.Height));

    /// <summary>Переводит место, где отпустили капсулу или раскрытую карточку, в доли экрана. Рядом с краями и центром она прилипает.</summary>
    public static (double X, double Y) Drop(Rect area, Point anchor, Size size)
    {
        double width = size.Width;
        // В нижней половине карточка растёт вверх, поэтому капсула встаёт у её нижнего края и карточка остаётся на месте.
        if (anchor.Y + CompactHeight / 2 > area.Y + area.Height / 2) anchor.Y += size.Height - CompactHeight;
        double left = anchor.X - width / 2 - area.X - Gap, right = area.Right - Gap - anchor.X - width / 2;
        double x = left < Snap ? 0 : right < Snap ? 1
            : Math.Abs(anchor.X - area.X - area.Width / 2) < Snap ? 0.5
            : (anchor.X - area.X) / area.Width;
        double free = area.Height - 2 * Gap - CompactHeight, top = anchor.Y - area.Y - Gap;
        double y = top < Snap ? 0 : free - top < Snap ? 1 : top / free;
        return (x, y);
    }

    private bool GrowsDown => _area is not { } area || _anchor.Y + CompactHeight / 2 <= area.Y + area.Height / 2;

    public Rect Compact(double width) => Fit(_anchor.Y, new Size(width, CompactHeight));

    public Rect Expanded(Size size) => Fit(GrowsDown ? _anchor.Y : _anchor.Y + CompactHeight - size.Height, size);

    /// <summary>Полоска вплотную к верхнему или нижнему краю.</summary>
    public Rect Peek(Size size)
    {
        var fitted = Fit(_anchor.Y, size);
        if (_area is { } area) fitted.Y = GrowsDown ? area.Y : area.Bottom - size.Height;
        return fitted;
    }

    private Rect Fit(double top, Size size)
    {
        double left = _anchor.X - size.Width / 2;
        if (_area is { } area)
        {
            left = Limit(left, area.X + Gap, area.Right - Gap - size.Width);
            top = Limit(top, area.Y + Gap, area.Bottom - Gap - size.Height);
        }
        return new Rect(left, top, size.Width, size.Height);
    }

    // Если места меньше, чем нужно, важнее левый верхний угол.
    private static double Limit(double value, double min, double max) => Math.Max(min, Math.Min(value, max));
}
