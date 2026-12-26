// Общий файл виджета и установщика. Установщик собирает компилятор .NET Framework, поэтому синтаксис здесь C# 5.
using System;
using System.Windows;
using System.Windows.Media;

namespace GlassIsland
{
    /// <summary>
    /// Поверхность чистого бесцветного стекла: блик сверху, отсвет справа внизу, свечение у края и белая кромка.
    /// Размытие и затемнение лежат под ней.
    /// </summary>
    public sealed class Liquid : FrameworkElement
    {
        public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register("Radius", typeof(double), typeof(Liquid),
            new FrameworkPropertyMetadata(21.0, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly Brush Edge = CreateRim();
        private static readonly Brush Glare = Frozen(new LinearGradientBrush(White(40), White(0), 90));
        private static readonly Brush Caustic = Frozen(new RadialGradientBrush(White(22), White(0))
        {
            Center = new Point(0.8, 0.85), GradientOrigin = new Point(0.8, 0.85), RadiusX = 0.55, RadiusY = 0.55,
        });
        // Толщина уже половинная: у DragShift внешняя половина линии обрезана.
        private static readonly Pen[] Bezel = { Line(White(10), 7), Line(White(16), 3.5), Line(White(26), 1.5) };
        private static readonly Pen InnerEdge = Line(CreateRim(), 0.7);

        public Liquid()
        {
            IsHitTestVisible = false;
        }

        /// <summary>Белая кромка: яркая со стороны света, слабее в середине.</summary>
        public static Brush Rim
        {
            get { return Edge; }
        }

        public double Radius
        {
            get { return (double)GetValue(RadiusProperty); }
            set { SetValue(RadiusProperty, value); }
        }

        protected override void OnRender(DrawingContext context)
        {
            double width = ActualWidth, height = ActualHeight, radius = Math.Min(Radius, Math.Min(width, height) / 2);
            if (width < 16 || height < 16) return; // полоске над развёрнутыми окнами отделка не нужна
            var all = new Rect(0, 0, width, height);
            context.DrawRoundedRectangle(Caustic, null, all, radius, radius);
            // На высокой карточке блик остаётся у верхнего края, иначе он высветлил бы полкарточки под текстом.
            context.PushClip(new RectangleGeometry(new Rect(0, 0, width, Math.Min(height * 0.55, 80))));
            context.DrawRoundedRectangle(GlareFor(height), null, all, radius, radius);
            context.Pop();
            foreach (Pen pen in Bezel) Outline(context, pen, all, radius);
            Outline(context, InnerEdge, all, radius);
        }

        private static Brush GlareFor(double height)
        {
            double share = Math.Min(height * 0.55, 80) / height;
            var brush = Glare.Clone();
            brush.RelativeTransform = new ScaleTransform(1, share);
            brush.Freeze();
            return brush;
        }

        private static void Outline(DrawingContext context, Pen pen, Rect all, double radius)
        {
            double inset = pen.Thickness / 2;
            var line = all;
            line.Inflate(-inset, -inset);
            context.DrawRoundedRectangle(null, pen, line, Math.Max(0, radius - inset), Math.Max(0, radius - inset));
        }

        private static Color White(byte alpha)
        {
            return Color.FromArgb(alpha, 255, 255, 255);
        }

        private static Pen Line(Color color, double thickness)
        {
            return Line(new SolidColorBrush(color), thickness);
        }

        private static Pen Line(Brush brush, double thickness)
        {
            var pen = new Pen(brush, thickness);
            pen.Freeze();
            return pen;
        }

        private static Brush Frozen(Brush brush)
        {
            brush.Freeze();
            return brush;
        }

        /// <summary>Свет падает слева сверху и отражается в правом нижнем углу.</summary>
        private static Brush CreateRim()
        {
            var stops = new GradientStopCollection
            {
                new GradientStop(White(240), 0), new GradientStop(White(105), 0.35), new GradientStop(White(80), 0.65), new GradientStop(White(185), 1),
            };
            return Frozen(new LinearGradientBrush(stops, new Point(0, 0), new Point(1, 1)));
        }
    }
}
