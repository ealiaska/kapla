using System.Windows;
using System.Windows.Media.Animation;

namespace GlassIsland;

/// <summary>Пружина без отскока: мягко трогается с места и так же мягко останавливается.</summary>
public sealed class Glide : EasingFunctionBase
{
    private const double Stiffness = 9;
    private static readonly double End = Curve(1);

    public Glide() => EasingMode = EasingMode.EaseIn; // кривая уже готовая, WPF не должен её переворачивать

    private static double Curve(double t) => 1 - (1 + Stiffness * t) * Math.Exp(-Stiffness * t);

    protected override double EaseInCore(double normalizedTime) => Curve(normalizedTime) / End;

    protected override Freezable CreateInstanceCore() => new Glide();
}

/// <summary>Скругление кнопки: шаблон у всех кнопок общий, а форма разная.</summary>
public static class Shape
{
    public static readonly DependencyProperty RadiusProperty =
        DependencyProperty.RegisterAttached("Radius", typeof(CornerRadius), typeof(Shape), new PropertyMetadata(new CornerRadius(16)));

    public static CornerRadius GetRadius(DependencyObject element) => (CornerRadius)element.GetValue(RadiusProperty);
    public static void SetRadius(DependencyObject element, CornerRadius value) => element.SetValue(RadiusProperty, value);
}
