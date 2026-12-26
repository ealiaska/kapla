using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace GlassIsland;

/// <summary>Рисованные значки погоды: символы шрифта в WPF одноцветные и разного размера.</summary>
public static class WeatherIcon
{
    private static readonly Brush Sun = Frozen(new LinearGradientBrush(Color.FromRgb(0xFF, 0xE0, 0x8A), Color.FromRgb(0xFF, 0xB3, 0x3D), 90));
    private static readonly Brush Moon = Frozen(new LinearGradientBrush(Color.FromRgb(0xF4, 0xF0, 0xFF), Color.FromRgb(0xB9, 0xC4, 0xF2), 90));
    private static readonly Brush Cloud = Frozen(new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xC3, 0xCF, 0xE0), 90));
    private static readonly Brush Water = Frozen(new SolidColorBrush(Color.FromRgb(0x7C, 0xC4, 0xFF)));
    private static readonly Brush Snow = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Geometry CloudShape = Geometry.Parse("M7,19 H17.5 A4,4 0 0 0 18.2,11.1 A6,6 0 0 0 6.7,9.7 A4.7,4.7 0 0 0 7,19 Z");
    private static readonly Geometry MoonShape = Geometry.Parse("M20,14.5 A8.5,8.5 0 1 1 9.5,4 A6.8,6.8 0 0 0 20,14.5 Z");

    private static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }

    public static FrameworkElement Create(int code, bool day, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        bool clear = code == 0, partly = code is 1 or 2, fog = code is 45 or 48, storm = code >= 95;
        bool snow = code is >= 71 and <= 77 or 85 or 86, rain = !snow && !storm && code >= 51;
        if (clear) AddSky(canvas, day, 12, 12, 1);
        else
        {
            if (partly) AddSky(canvas, day, 16.5, 8, 0.72);
            double lift = rain || snow || storm || fog ? -4 : 0;
            canvas.Children.Add(new Path { Data = CloudShape, Fill = Cloud, RenderTransform = new TranslateTransform(partly ? -1 : 0, lift + (partly ? 1.5 : 0)) });
        }
        if (rain) foreach (double x in new[] { 8.5, 12.5, 16.5 }) Stroke(canvas, x, 17.5, x - 1.4, 21.5, Water, 1.7);
        if (snow)
            foreach (var (x, y) in new[] { (8.0, 18.0), (12.5, 18.0), (17.0, 18.0), (10.2, 21.6), (14.8, 21.6) })
                canvas.Children.Add(new Ellipse { Width = 2.1, Height = 2.1, Fill = Snow, Margin = new Thickness(x - 1, y - 1, 0, 0) });
        if (fog) { Stroke(canvas, 5, 18, 19, 18, Cloud, 1.6); Stroke(canvas, 7.5, 21.3, 16.5, 21.3, Cloud, 1.6); }
        if (storm) canvas.Children.Add(new Path { Data = Geometry.Parse("M13.5,13.5 L9.5,18.8 H12.3 L11,23 L15.6,17.2 H12.7 Z"), Fill = Sun });
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    private static void AddSky(Canvas canvas, bool day, double x, double y, double scale)
    {
        var sky = new Canvas { RenderTransform = new TransformGroup { Children = { new TranslateTransform(-12, -12), new ScaleTransform(scale, scale), new TranslateTransform(x, y) } } };
        if (day)
        {
            sky.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = Sun, Margin = new Thickness(7, 7, 0, 0) });
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                Stroke(sky, 12 + 7.6 * Math.Cos(a), 12 + 7.6 * Math.Sin(a), 12 + 10 * Math.Cos(a), 12 + 10 * Math.Sin(a), Sun, 1.7);
            }
        }
        else sky.Children.Add(new Path { Data = MoonShape, Fill = Moon });
        canvas.Children.Add(sky);
    }

    // Заливка из цвета: у горизонтальной линии нет высоты, и градиент на ней не рисуется.
    private static void Stroke(Canvas canvas, double x1, double y1, double x2, double y2, Brush brush, double width) => canvas.Children.Add(new Line
    {
        X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        Stroke = brush is LinearGradientBrush gradient ? new SolidColorBrush(gradient.GradientStops[1].Color) : brush,
    });
}
