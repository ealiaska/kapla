using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassIsland;

/// <summary>Полоса с белым бегунком, как в DragShift. Значение 0…1; <see cref="Moved"/> приходит, только когда его меняет человек.</summary>
public sealed class GlassSlider : RangeBase
{
    private const double Knob = 14, Thickness = 4;
    private static readonly Brush Track = Frozen(new SolidColorBrush(Color.FromArgb(0x38, 255, 255, 255)));
    private static readonly Brush Fill = Frozen(new SolidColorBrush(Color.FromArgb(0xD9, 255, 255, 255)));
    private static readonly Pen KnobEdge = new(new SolidColorBrush(Color.FromArgb(0x26, 0, 0, 0)), 1);

    public event Action<double>? Moved;

    public GlassSlider()
    {
        Maximum = 1;
        Height = 22;
        Focusable = false;
        Cursor = Cursors.Hand;
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext context)
    {
        double y = (ActualHeight - Thickness) / 2, center = Knob / 2 + Math.Max(0, ActualWidth - Knob) * Value;
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        context.DrawRoundedRectangle(Track, null, new Rect(0, y, ActualWidth, Thickness), Thickness / 2, Thickness / 2);
        context.DrawRoundedRectangle(Fill, null, new Rect(0, y, center, Thickness), Thickness / 2, Thickness / 2);
        context.DrawEllipse(Brushes.White, KnobEdge, new Point(center, ActualHeight / 2), Knob / 2, Knob / 2);
    }

    /// <summary>Середина бегунка ходит не от края до края, а внутри полосы.</summary>
    private double ValueAt(MouseEventArgs e) => (e.GetPosition(this).X - Knob / 2) / Math.Max(1, ActualWidth - Knob);

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        InvalidateVisual();
    }

    private void Move(double value)
    {
        value = Math.Clamp(value, 0, 1);
        if (value == Value) return;
        Value = value;
        Moved?.Invoke(value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true; // иначе вместе с ползунком поедет вся карточка
        CaptureMouse();
        Move(ValueAt(e));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        e.Handled = true;
        Move(ValueAt(e));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        e.Handled = true;
        Move(Value + e.Delta / 120.0 * 0.04);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RangeBaseAutomationPeer(this);
}
