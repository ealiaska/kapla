using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GlassIsland;

/// <summary>Появление каплей при запуске. До приземления капли сам виджет скрыт.</summary>
public partial class IslandWindow
{
    // Виджет, а после включения компьютера и рабочий стол успевают загрузиться.
    private static readonly TimeSpan Calm = TimeSpan.FromSeconds(0.4), CalmWithWindows = TimeSpan.FromSeconds(1.2);

    private bool _arriving;

    /// <summary>Вызывается до показа окна.</summary>
    public void ArriveAsDrop(bool withWindows)
    {
        if (!IsShown("intro") || !Intro.IsSupported) return;
        _arriving = true;
        Capsule.IsHitTestVisible = false;
        Capsule.Opacity = 0;
        _glass.Hide();
        Loaded += async (_, _) =>
        {
            await Task.Delay(withWindows ? CalmWithWindows : Calm);
            StartIntro();
        };
    }

    private void StartIntro()
    {
        CheckForeground();
        if (_overFullscreen) { Arrive(); return; } // поверх игры или фильма капля мешала бы
        try
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var b = CurrentScreen().Bounds;
            var screen = new Rect(b.X / scale, b.Y / scale, b.Width / scale, b.Height / scale);
            var intro = new Intro(new Point(screen.X + screen.Width / 2, screen.Y + screen.Height / 2),
                () => new Rect(Left + _target.X, Top + _target.Y, _target.Width, _target.Height), screen, scale);
            intro.Landed += Arrive;
            Closed += (_, _) => intro.Close();
            intro.Show();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException)
        {
            Settings.Log(e); // например, экран заблокирован и снимок не сделать
            Arrive();
        }
    }

    private void Arrive()
    {
        if (!_arriving) return;
        _arriving = false;
        Capsule.IsHitTestVisible = true;
        Capsule.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        _glass.Show();
        PlaceSparks();
    }
}
