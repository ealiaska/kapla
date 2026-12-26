using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Windows.Devices.Bluetooth;
using Path = System.Windows.Shapes.Path;

namespace GlassIsland;

public enum PhoneKind { OverEar, Headset, Earbuds, Speaker }

/// <summary>Значок по типу наушников: полноразмерные, с микрофоном, вкладыши или колонка.</summary>
public static partial class PhoneIcon
{
    private const string Band = "M4.6,14.5 V12 A7.4,7.4 0 0 1 19.4,12 V14.5";
    private const string Cups = "M5,13 H6 A1.8,1.8 0 0 1 7.8,14.8 V18.2 A1.8,1.8 0 0 1 6,20 H5 A2.2,2.2 0 0 1 2.8,17.8 V15.2 A2.2,2.2 0 0 1 5,13 Z M19,13 H18 A1.8,1.8 0 0 0 16.2,14.8 V18.2 A1.8,1.8 0 0 0 18,20 H19 A2.2,2.2 0 0 0 21.2,17.8 V15.2 A2.2,2.2 0 0 0 19,13 Z";
    private const string Boom = "M19,20 C19,21.8 17,22.3 14.2,22.3";
    private const string Microphone = "M11.2,22.3 A1.5,1.5 0 1 1 14.2,22.3 A1.5,1.5 0 1 1 11.2,22.3 Z";
    private const string Buds = "M6.6,4 A3.8,3.8 0 0 1 10.4,7.8 V18.8 A1.5,1.5 0 0 1 7.4,18.8 V11.5 A3.8,3.8 0 1 1 6.6,4 Z M17.4,4 A3.8,3.8 0 0 0 13.6,7.8 V18.8 A1.5,1.5 0 0 0 16.6,18.8 V11.5 A3.8,3.8 0 1 0 17.4,4 Z";
    private const string Box = "M9,2.5 H15 A3,3 0 0 1 18,5.5 V18.5 A3,3 0 0 1 15,21.5 H9 A3,3 0 0 1 6,18.5 V5.5 A3,3 0 0 1 9,2.5 Z";
    private const string Cones = "M8.8,14.6 A3.2,3.2 0 1 1 15.2,14.6 A3.2,3.2 0 1 1 8.8,14.6 Z M10.8,7 A1.2,1.2 0 1 1 13.2,7 A1.2,1.2 0 1 1 10.8,7 Z";

    /// <summary>Bluetooth различает наушники, гарнитуры и колонки, но не вкладыши: их выдаёт только название.</summary>
    public static PhoneKind KindOf(string name, BluetoothMinorClass type)
    {
        if (EarbudName().IsMatch(name)) return PhoneKind.Earbuds;
        return type switch
        {
            BluetoothMinorClass.AudioVideoLoudspeaker or BluetoothMinorClass.AudioVideoPortableAudio or BluetoothMinorClass.AudioVideoHifiAudioDevice => PhoneKind.Speaker,
            BluetoothMinorClass.AudioVideoHandsFree => PhoneKind.Headset,
            _ => PhoneKind.OverEar, // так же представляются и полноразмерные с микрофоном
        };
    }

    [GeneratedRegex(@"buds|airpods(?!.*max)|\bear(pods|phones?|fun)?\b|\btws\b|\bpods\b|\bWF-|momentum true|true wireless|вкладыш", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EarbudName();

    public static FrameworkElement Create(PhoneKind kind, double size, Brush ink)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        void Fill(string shape) => canvas.Children.Add(new Path { Data = Geometry.Parse(shape), Fill = ink });
        void Line(string shape) => canvas.Children.Add(new Path { Data = Geometry.Parse(shape), Stroke = ink, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        switch (kind)
        {
            case PhoneKind.Earbuds: Fill(Buds); break;
            case PhoneKind.Speaker: Line(Box); Fill(Cones); break;
            default:
                Line(Band);
                Fill(Cups);
                if (kind == PhoneKind.Headset) { Line(Boom); Fill(Microphone); }
                break;
        }
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }
}
