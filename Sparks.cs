using System.Numerics;
using System.Windows;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Forms = System.Windows.Forms;

namespace GlassIsland;

/// <summary>
/// Прозрачное окно над виджетом для того, что движется постоянно: столбиков эквалайзера и мерцания свечи.
/// Их рисует сама Windows. В окне WPF каждый такой кадр перерисовывал бы весь экран и занимал процессор.
/// </summary>
public sealed class Sparks : Forms.NativeWindow, IDisposable
{
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly ShapeVisual _wave;
    private readonly CompositionColorBrush _ink;
    private readonly CompositionRoundedRectangleGeometry[] _bars = new CompositionRoundedRectangleGeometry[SoundWave.Bands];
    private readonly SpriteVisual _glow;
    private Rect _wavePlace, _glowPlace;
    private double[] _levels = new double[SoundWave.Bands];

    public Sparks(Glass glass, nint owner)
    {
        glass.CreateLayer(this, owner, out _compositor, out _target);
        var root = _compositor.CreateContainerVisual();
        root.RelativeSizeAdjustment = Vector2.One;

        _wave = _compositor.CreateShapeVisual();
        _ink = _compositor.CreateColorBrush();
        for (int i = 0; i < _bars.Length; i++)
        {
            _bars[i] = _compositor.CreateRoundedRectangleGeometry();
            var bar = _compositor.CreateSpriteShape(_bars[i]);
            bar.FillBrush = _ink;
            _wave.Shapes.Add(bar);
        }

        var light = _compositor.CreateRadialGradientBrush();
        light.ColorStops.Add(_compositor.CreateColorGradientStop(0, Windows.UI.Color.FromArgb(150, 255, 214, 120)));
        light.ColorStops.Add(_compositor.CreateColorGradientStop(0.35f, Windows.UI.Color.FromArgb(70, 255, 160, 60)));
        light.ColorStops.Add(_compositor.CreateColorGradientStop(1, Windows.UI.Color.FromArgb(0, 255, 150, 50)));
        _glow = _compositor.CreateSpriteVisual();
        _glow.Brush = light;
        _wave.IsVisible = _glow.IsVisible = false;
        root.Children.InsertAtTop(_wave);
        root.Children.InsertAtTop(_glow);
        _target.Root = root;
    }

    /// <summary>Место столбиков в физических пикселях; null, если их не видно.</summary>
    public void PlaceWave(Rect? place, System.Windows.Media.Color color)
    {
        _ink.Color = Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);
        _wave.IsVisible = place is not null;
        if (place is not { } p || p == _wavePlace) return;
        _wavePlace = p;
        _wave.Offset = new Vector3((float)p.X, (float)p.Y, 0);
        _wave.Size = new Vector2((float)p.Width, (float)p.Height);
        ShowLevels(_levels);
    }

    public void ShowLevels(double[] levels)
    {
        _levels = levels;
        for (int i = 0; i < _bars.Length; i++)
        {
            var bar = Equalizer.BarAt(i, levels, _wavePlace.Size);
            _bars[i].Offset = new Vector2((float)bar.X, (float)bar.Y);
            _bars[i].Size = new Vector2((float)bar.Width, (float)bar.Height);
            _bars[i].CornerRadius = new Vector2((float)bar.Width / 2);
        }
    }

    /// <summary>Мерцание вокруг огонька; null, если свеча не горит.</summary>
    public void PlaceGlow(Rect? place)
    {
        bool lit = place is not null;
        if (lit != _glow.IsVisible)
        {
            _glow.IsVisible = lit;
            if (lit) Flicker();
            else
            {
                _glow.StopAnimation("Opacity");
                _glow.StopAnimation("Scale");
            }
        }
        if (place is not { } p || p == _glowPlace) return;
        _glowPlace = p;
        _glow.Offset = new Vector3((float)p.X, (float)p.Y, 0);
        _glow.Size = new Vector2((float)p.Width, (float)p.Height);
        _glow.CenterPoint = new Vector3((float)p.Width / 2, (float)p.Height / 2, 0);
    }

    private void Flicker()
    {
        // Разная длина у яркости и размера, чтобы повтор не бросался в глаза.
        var bright = _compositor.CreateScalarKeyFrameAnimation();
        float[] light = [0.85f, 0.55f, 1, 0.7f, 0.95f, 0.5f, 0.85f];
        for (int i = 0; i < light.Length; i++) bright.InsertKeyFrame(i / 6f, light[i]);
        bright.Duration = TimeSpan.FromSeconds(2.3);
        bright.IterationBehavior = AnimationIterationBehavior.Forever;
        var sway = _compositor.CreateVector3KeyFrameAnimation();
        float[] size = [1, 1.12f, 0.92f, 1.06f, 0.88f, 1];
        for (int i = 0; i < size.Length; i++) sway.InsertKeyFrame(i / 5f, new Vector3(size[i], 2 - size[i], 1));
        sway.Duration = TimeSpan.FromSeconds(3.1);
        sway.IterationBehavior = AnimationIterationBehavior.Forever;
        _glow.StartAnimation("Opacity", bright);
        _glow.StartAnimation("Scale", sway);
    }

    public void Dispose()
    {
        _target.Dispose();
        DestroyHandle();
    }
}
