using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using Drawing = System.Drawing;

namespace GlassIsland;

/// <summary>
/// Появление виджета при запуске: в центре экрана вода собирается в сферу, вытягивается в каплю,
/// падает к месту виджета и растекается в капсулу. Воду рисует видеокарта (Water.hlsl), преломляя снимок экрана под ней.
/// Снимок живёт только в памяти, пока идёт анимация.
/// </summary>
public sealed class Intro : Window
{
    private const double Radius = 72, Margin0 = 210; // сфера и запас вокруг неё для струй и тени
    // Когда заканчивается каждая часть, в секундах.
    private const double Gather = 1.35, Rest = 2.0, Pull = 2.4, Fall = 2.82, Reveal = 3.3, Settle = 3.55, End = 3.85;

    private readonly Rect _area;
    private readonly Point _center;
    private readonly Func<Rect> _target;
    private readonly WaterEffect _water = new();
    private readonly Stopwatch _watch = new();
    private TimeSpan _last;
    private double _time;
    private bool _revealed;

    /// <summary>Вода почти стала капсулой: пора показать под ней виджет.</summary>
    public event Action? Landed;

    public static bool IsSupported => SystemParameters.ClientAreaAnimation && RenderCapability.Tier >> 16 >= 2 && RenderCapability.IsPixelShaderVersionSupported(3, 0);

    /// <param name="center">Середина экрана в точках WPF.</param>
    /// <param name="target">Где сейчас капсула: пока идёт анимация, она может изменить ширину.</param>
    public Intro(Point center, Func<Rect> target, Rect screen, double scale)
    {
        (_center, _target) = (center, target);
        var goal = target();
        goal.Inflate(120, 60);
        var area = Rect.Union(new Rect(center.X - Margin0, center.Y - Margin0, 2 * Margin0, 2 * Margin0), goal);
        area.Intersect(screen);
        // Ровно по пикселям экрана, иначе снимок под водой был бы смазан.
        var pixels = new Int32Rect((int)(area.X * scale), (int)(area.Y * scale), (int)(area.Width * scale), (int)(area.Height * scale));
        _area = new Rect(pixels.X / scale, pixels.Y / scale, pixels.Width / scale, pixels.Height / scale);

        (WindowStyle, ResizeMode, AllowsTransparency, Background) = (WindowStyle.None, ResizeMode.NoResize, true, Brushes.Transparent);
        (Topmost, ShowInTaskbar, ShowActivated, IsHitTestVisible) = (true, false, false, false);
        (WindowStartupLocation, Left, Top, Width, Height) = (WindowStartupLocation.Manual, _area.X, _area.Y, _area.Width, _area.Height);
        Pose(0);
        Content = new Rectangle { Fill = new ImageBrush(Capture(pixels)) { Stretch = Stretch.Fill }, Effect = _water };

        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x8000000); // TRANSPARENT | TOOLWINDOW | NOACTIVATE
        };
        ContentRendered += (_, _) => { _watch.Start(); CompositionTarget.Rendering += OnFrame; };
        Closed += (_, _) => { CompositionTarget.Rendering -= OnFrame; Land(); };
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _watch.Elapsed;
        // После включения компьютер занят: при заминке анимация продолжается с того же места, а не перескакивает.
        _time += Math.Min((now - _last).TotalSeconds, 0.04);
        _last = now;
        if (_time >= Reveal) Land();
        if (_time >= End) Close();
        else Pose(_time);
    }

    private void Land()
    {
        if (_revealed) return;
        _revealed = true;
        Landed?.Invoke();
    }

    // ---------- Движение ----------

    private static double Share(double time, double from, double to) => Math.Clamp((time - from) / (to - from), 0, 1);
    private static double Smooth(double x) => x * x * (3 - 2 * x);
    private static double Mix(double a, double b, double share) => a + (b - a) * share;

    private void Pose(double time)
    {
        var goal = _target();
        var end = new Point(goal.X + goal.Width / 2, goal.Y + goal.Height / 2);
        var path = end - _center;
        var forward = path.Length < 1 ? new Vector(0, -1) : path / path.Length;
        double half = goal.Height / 2;

        double gather = Share(time, 0.25, Gather), stretch = Smooth(Share(time, Rest, Pull)), fall = Share(time, Pull, Fall), after = Math.Max(0, time - Fall);
        double drop = Math.Pow(fall, 2.3); // падение с ускорением

        // Перед падением капля чуть оседает назад, как перед прыжком.
        var head = _center - forward * 16 * Math.Sin(Math.PI * Share(time, Rest, Pull + 0.1)) * (1 - fall) + path * drop;
        double grown = Mix(-30, Radius, Smooth(gather)) + 5 * Math.Sin(gather * Math.PI) + 2.5 * Math.Sin(time * 5) * gather * (1 - stretch);
        double soak = Smooth(Share(after, 0, 0.3)); // капля впитывается в капсулу
        double radius = Mix(Mix(Mix(grown, 50, stretch), Math.Max(half + 8, 22), drop), -40, soak);
        double tip = Math.Min(radius, Mix(radius * 0.5, 3, Math.Min(1, stretch * 1.8)));
        double length = Math.Max(radius - tip, Mix(0, 125 + 60 * drop, stretch) * (1 - Smooth(Share(after, 0, 0.16)))) + 0.01;

        // Капсула растекается от места удара и один раз слегка пружинит.
        Point4D pill = new(-9999, -9999, 1, 1);
        if (after > 0)
        {
            double spread = 1 - Math.Exp(-9 * after) * Math.Cos(9.5 * after), squash = 1 + 0.35 * Math.Exp(-8 * after) * Math.Sin(16 * after);
            double settle = Smooth(Share(time, Reveal, Settle));
            pill = new Point4D(end.X - _area.X, end.Y - _area.Y, Math.Max(half, Mix(half, goal.Width / 2, Mix(spread, 1, settle))), Mix(half * squash, half, settle));
        }

        double calm = Smooth(Share(time, Fall, Reveal));
        _water.Area = new Point4D(_area.Width, _area.Height, time, Mix(Mix(2.6, 1.0, Smooth(Share(time, 1.0, 1.7))), 0, calm));
        _water.Head = new Point4D(head.X - _area.X, head.Y - _area.Y, radius, tip);
        _water.Tail = new Point4D(-forward.X, -forward.Y, length, Mix(Mix(Mix(11, 6, gather), 13, stretch), 2, calm));
        _water.Pill = pill;
        _water.Look = new Point4D(
            Mix(Mix(34, Radius, Smooth(gather)), Math.Max(half * 0.8, 3), Smooth(Share(time, Pull, Fall + 0.2))),
            Mix(0.04, 0.3, calm), Mix(0.5, 7, calm), Smooth(Share(time, 0, 0.3)) * (1 - Smooth(Share(time, Settle, End))));

        Span<double> x = stackalloc double[8], y = stackalloc double[8], r = stackalloc double[8];
        for (int i = 0; i < 8; i++)
        {
            if (after == 0)
            {
                // Четыре струи закручиваются к центру; у каждой голова и отстающий хвост.
                int stream = i / 2, lag = i % 2;
                double own = Share(time, 0.05 * stream + 0.13 * lag, Gather - 0.12 + 0.03 * stream), pull = Smooth(own);
                double angle = stream * Math.PI / 2 + 0.5 + 0.35 * Math.Sin(stream * 2.1) + 3.4 * pull - 0.2 * lag;
                double away = (165 - 14 * stream) * (1 - pull);
                (x[i], y[i]) = (_center.X + away * Math.Cos(angle), _center.Y + away * Math.Sin(angle));
                r[i] = Mix(-14, (lag == 0 ? 22 : 13) + 2 * (stream % 3), Smooth(Share(own, 0, 0.35))) - 60 * Smooth(Share(time, Gather, Rest));
            }
            else
            {
                // Брызги от удара: вылетают веером и втягиваются обратно.
                double life = Share(after, 0, 0.38 + 0.02 * i), fan = (i - 3.5) / 3.5 * 1.25, reach = (52 + 13 * (i * 5 % 4)) * Math.Sin(Math.PI * life);
                var side = new Vector(-forward.Y, forward.X);
                var at = end + side * Math.Sin(fan) * (reach + half) - forward * Math.Cos(fan) * reach * 0.8;
                (x[i], y[i], r[i]) = (at.X, at.Y, 5.5 + i % 3 - 40 * Smooth(Share(life, 0.55, 1)));
            }
            (x[i], y[i]) = (x[i] - _area.X, y[i] - _area.Y);
        }
        (_water.AX, _water.AY, _water.AR) = (new(x[0], x[1], x[2], x[3]), new(y[0], y[1], y[2], y[3]), new(r[0], r[1], r[2], r[3]));
        (_water.BX, _water.BY, _water.BR) = (new(x[4], x[5], x[6], x[7]), new(y[4], y[5], y[6], y[7]), new(r[4], r[5], r[6], r[7]));
    }

    private static BitmapSource Capture(Int32Rect area)
    {
        using var bitmap = new Drawing.Bitmap(area.Width, area.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Drawing.Graphics.FromImage(bitmap)) g.CopyFromScreen(area.X, area.Y, 0, 0, bitmap.Size);
        var data = bitmap.LockBits(new Drawing.Rectangle(default, bitmap.Size), Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            var image = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * area.Height, data.Stride);
            image.Freeze();
            return image;
        }
        finally { bitmap.UnlockBits(data); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowLong(nint hwnd, int index, int value);
}

/// <summary>Параметры Water.hlsl; порядок совпадает с номерами регистров.</summary>
public sealed class WaterEffect : ShaderEffect
{
    private static readonly PixelShader Shader = new() { UriSource = new Uri("/Kapla;component/Water.ps", UriKind.Relative), ShaderRenderMode = ShaderRenderMode.HardwareOnly };

    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(WaterEffect), 0, SamplingMode.Bilinear);
    private static readonly DependencyProperty[] Constants =
        [.. new[] { "Area", "Head", "Tail", "Pill", "Look", "AX", "AY", "AR", "BX", "BY", "BR" }.Select((name, index) =>
            DependencyProperty.Register(name, typeof(Point4D), typeof(WaterEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(index))))];

    public WaterEffect()
    {
        PixelShader = Shader;
        UpdateShaderValue(InputProperty);
        foreach (var constant in Constants) UpdateShaderValue(constant);
    }

    public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }
    public Point4D Area { set => SetValue(Constants[0], value); }
    public Point4D Head { set => SetValue(Constants[1], value); }
    public Point4D Tail { set => SetValue(Constants[2], value); }
    public Point4D Pill { set => SetValue(Constants[3], value); }
    public Point4D Look { set => SetValue(Constants[4], value); }
    public Point4D AX { set => SetValue(Constants[5], value); }
    public Point4D AY { set => SetValue(Constants[6], value); }
    public Point4D AR { set => SetValue(Constants[7], value); }
    public Point4D BX { set => SetValue(Constants[8], value); }
    public Point4D BY { set => SetValue(Constants[9], value); }
    public Point4D BR { set => SetValue(Constants[10], value); }
}
