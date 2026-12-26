using System.Windows;
using System.Windows.Media;

namespace GlassIsland;

/// <summary>Место эквалайзера в разметке. Здесь рисуются только неподвижные точки, живые столбики поверх них показывает <see cref="Sparks"/>.</summary>
public sealed class Equalizer : FrameworkElement
{
    private const double BarWidth = 2.5, Gap = 2, BarHeight = 16;
    // Басы посередине: так рисунок похож на волну, а не на лестницу.
    private static readonly int[] Order = [3, 1, 0, 2, 4];
    private static readonly double[] Quiet = new double[SoundWave.Bands];

    public Brush Stroke { get; set; } = Brushes.White;

    protected override Size MeasureOverride(Size available) => new(Order.Length * BarWidth + (Order.Length - 1) * Gap, BarHeight);

    /// <summary>Столбик с данным номером внутри места такого размера.</summary>
    public static Rect BarAt(int index, double[] levels, Size size)
    {
        double scale = size.Height / BarHeight, width = BarWidth * scale;
        double height = width + levels[Order[index]] * (size.Height - width);
        return new Rect(index * (BarWidth + Gap) * scale, (size.Height - height) / 2, width, height);
    }

    protected override void OnRender(DrawingContext context)
    {
        for (int i = 0; i < Order.Length; i++) context.DrawRoundedRectangle(Stroke, null, BarAt(i, Quiet, RenderSize), BarWidth / 2, BarWidth / 2);
    }
}
