using System.Numerics;
using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using Forms = System.Windows.Forms;

namespace GlassIsland;

/// <summary>
/// Подложка с настоящим размытием. Это отдельное окно под окном WPF: так скругления
/// остаются сглаженными и плавно меняют размер, чего системный Acrylic не умеет.
/// </summary>
public sealed class Glass : Forms.NativeWindow, IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int ExTopmost = 0x8, ExTransparent = 0x20, ExToolWindow = 0x80, ExLayered = 0x80000,
        ExNoRedirectionBitmap = 0x200000, ExNoActivate = 0x8000000;
    private const uint SwpNoZOrder = 0x4, SwpNoActivate = 0x10, SwpShow = 0x40, SwpHide = 0x80;
    private const int DwmUseHostBackdropBrush = 17;
    private const uint LwaAlpha = 2;
    private static readonly nint HwndTopmost = -1;

    private static nint _queue; // очередь одна на поток, её делят все окна
    private readonly bool _topmost;
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly SpriteVisual _visual;
    private readonly ContainerVisual _root;
    private readonly CompositionRoundedRectangleGeometry[] _shadow = new CompositionRoundedRectangleGeometry[10];
    private readonly CompositionRoundedRectangleGeometry _shape;
    private ContainerVisual? _rain;
    private Forms.NativeWindow? _layer;

    public Glass(bool topmost = true)
    {
        _topmost = topmost;
        CreateWindow(this, 0, topmost);
        int on = 1;
        Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(Handle, DwmUseHostBackdropBrush, ref on, sizeof(int)));

        if (_queue == 0)
        {
            var options = new DispatcherQueueOptions { Size = Marshal.SizeOf<DispatcherQueueOptions>(), ThreadType = 2, ApartmentType = 2 };
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out _queue));
        }

        _compositor = new Compositor();
        _target = TargetFor(Handle);

        _shape = _compositor.CreateRoundedRectangleGeometry();
        _visual = _compositor.CreateSpriteVisual();
        _visual.Brush = _compositor.CreateHostBackdropBrush();
        _visual.Clip = _compositor.CreateGeometricClip(_shape);

        // Мягкая тень: вложенные почти прозрачные фигуры под стеклом. Середину закрывает само стекло.
        // DropShadow здесь не подходит: его слой рисуется со сдвигом.
        var shadow = _compositor.CreateShapeVisual();
        shadow.RelativeSizeAdjustment = Vector2.One;
        var ink = _compositor.CreateColorBrush(Windows.UI.Color.FromArgb(9, 0, 0, 0));
        for (int i = 0; i < _shadow.Length; i++)
        {
            _shadow[i] = _compositor.CreateRoundedRectangleGeometry();
            var figure = _compositor.CreateSpriteShape(_shadow[i]);
            figure.FillBrush = ink;
            shadow.Shapes.Add(figure);
        }

        _root = _compositor.CreateContainerVisual();
        _root.RelativeSizeAdjustment = Vector2.One;
        _root.Children.InsertAtTop(shadow);
        _root.Children.InsertAtTop(_visual);
        _target.Root = _root;
    }

    private static void CreateWindow(Forms.NativeWindow window, nint owner, bool topmost = true)
    {
        window.CreateHandle(new Forms.CreateParams
        {
            Caption = "GlassIsland.Backdrop",
            Style = WsPopup,
            ExStyle = (topmost ? ExTopmost : 0) | ExTransparent | ExToolWindow | ExLayered | ExNoRedirectionBitmap | ExNoActivate,
            Parent = owner,
        });
        SetLayeredWindowAttributes(window.Handle, 0, 255, LwaAlpha);
    }

    private DesktopWindowTarget TargetFor(nint window)
    {
        _compositor.As<ICompositorDesktopInterop>().CreateDesktopWindowTarget(window, 0, out nint target);
        try { return DesktopWindowTarget.FromAbi(target); }
        finally { Marshal.Release(target); }
    }

    /// <summary>Ещё один прозрачный слой, который Windows держит над окном-владельцем.</summary>
    public void CreateLayer(Forms.NativeWindow window, nint owner, out Compositor compositor, out DesktopWindowTarget target)
    {
        CreateWindow(window, owner);
        _layer = window;
        (compositor, target) = (_compositor, TargetFor(window.Handle));
    }

    /// <summary>Положение окна и слоя над ним в физических пикселях.</summary>
    public void Place(int x, int y, int width, int height, bool visible)
    {
        uint flags = SwpNoActivate | (visible ? SwpShow : SwpHide);
        SetWindowPos(Handle, HwndTopmost, x, y, width, height, _topmost ? flags : flags | SwpNoZOrder);
        if (_layer is { Handle: not 0 } layer) SetWindowPos(layer.Handle, HwndTopmost, x, y, width, height, flags);
    }

    public void Hide()
    {
        _root.StopAnimation("Opacity");
        _root.Opacity = 0;
    }

    /// <summary>Плавно возвращает стекло.</summary>
    public void Show() => Fade(1);

    public void Fade(float opacity)
    {
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, opacity);
        fade.Duration = TimeSpan.FromMilliseconds(180);
        _root.StartAnimation("Opacity", fade);
    }

    /// <summary>Форма стекла внутри окна в физических пикселях.</summary>
    public void SetShape(float x, float y, float width, float height, float radius, float scale)
    {
        var size = new Vector2(width, height);
        _visual.Offset = new Vector3(x, y, 0);
        _visual.Size = size;
        _shape.Size = size;
        if (_rain is not null) _rain.Offset = new Vector3(width / 2, 0, 0);
        _shape.CornerRadius = new Vector2(radius);
        for (int i = 0; i < _shadow.Length; i++)
        {
            float spread = (i + 1) * 1.7f * scale;
            _shadow[i].Offset = new Vector2(x - spread, y - spread + 4 * scale);
            _shadow[i].Size = size + new Vector2(2 * spread);
            _shadow[i].CornerRadius = new Vector2(radius + spread);
        }
    }

    /// <summary>Редкие капли, которые стекают по стеклу. Их двигает сама Windows, виджет на это время не тратит.</summary>
    public void SetRain(bool on, float scale)
    {
        if (on == _rain is not null) return;
        if (!on)
        {
            _visual.Children.Remove(_rain);
            _rain!.Dispose();
            _rain = null;
            return;
        }
        _rain = _compositor.CreateContainerVisual();
        _rain.Offset = new Vector3(_visual.Size.X / 2, 0, 0);
        var trail = _compositor.CreateLinearGradientBrush();
        (trail.StartPoint, trail.EndPoint) = (Vector2.Zero, Vector2.UnitY);
        trail.ColorStops.Add(_compositor.CreateColorGradientStop(0, Windows.UI.Color.FromArgb(0, 255, 255, 255)));
        trail.ColorStops.Add(_compositor.CreateColorGradientStop(1, Windows.UI.Color.FromArgb(150, 255, 255, 255)));
        var water = _compositor.CreateColorBrush(Windows.UI.Color.FromArgb(235, 255, 255, 255));

        const int drops = 16;
        const float width = 400, height = 900; // раскрытая карточка целиком
        var random = new Random();
        for (int i = 0; i < drops; i++)
        {
            float size = (2.6f + random.NextSingle() * 1.6f) * scale, tail = (12 + random.NextSingle() * 16) * scale;
            var drop = _compositor.CreateContainerVisual();
            drop.Children.InsertAtTop(Bead(trail, size * 0.5f, tail, new Vector3(size * 0.25f, -tail, 0)));
            drop.Children.InsertAtTop(Bead(water, size, size * 1.35f, new Vector3(0, -size * 0.7f, 0)));

            // Капля то задерживается, то соскальзывает дальше.
            float x = ((i + random.NextSingle()) / drops - 0.5f) * width * scale, y = -10 * scale;
            var fall = _compositor.CreateVector3KeyFrameAnimation();
            var smooth = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.5f, 0), new Vector2(0.6f, 1));
            const int slips = 18;
            fall.InsertKeyFrame(0, new Vector3(x, y, 0));
            for (int step = 1; step <= slips; step++)
            {
                y += (height + 60) / slips * scale * (0.5f + random.NextSingle());
                fall.InsertKeyFrame((float)step / slips, new Vector3(x, step == slips ? (height + 60) * scale : Math.Min(y, (height + 50) * scale), 0), smooth);
            }
            fall.Duration = TimeSpan.FromSeconds(16 + random.NextDouble() * 12);
            fall.DelayTime = TimeSpan.FromSeconds(random.NextDouble() * 18);
            fall.IterationBehavior = AnimationIterationBehavior.Forever;
            drop.Offset = new Vector3(x, -100 * scale, 0);
            drop.StartAnimation("Offset", fall);
            _rain.Children.InsertAtTop(drop);
        }
        _visual.Children.InsertAtTop(_rain);
    }

    private SpriteVisual Bead(CompositionBrush brush, float width, float height, Vector3 offset)
    {
        var shape = _compositor.CreateRoundedRectangleGeometry();
        shape.Size = new Vector2(width, height);
        shape.CornerRadius = new Vector2(width / 2);
        var bead = _compositor.CreateSpriteVisual();
        (bead.Brush, bead.Size, bead.Offset, bead.Clip) = (brush, shape.Size, offset, _compositor.CreateGeometricClip(shape));
        return bead;
    }

    public void Dispose()
    {
        _target.Dispose();
        _compositor.Dispose();
        DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;
        public int ThreadType;
        public int ApartmentType;
    }

    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(nint hwnd, int isTopmost, out nint target);
    }

    [DllImport("coremessaging.dll")] private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out nint controller);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
}
