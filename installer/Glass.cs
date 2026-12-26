// Стекло установщика: то же живое размытие, что у виджета (..\Glass.cs), но для .NET Framework и синтаксиса C# 5.
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using ContainerVisual = Windows.UI.Composition.ContainerVisual;
using Forms = System.Windows.Forms;

namespace GlassIsland.Installer
{
    /// <summary>Размытие и тень в отдельном окне под окном WPF.</summary>
    internal sealed class Backdrop : Forms.NativeWindow, IDisposable
    {
        private const int WsPopup = unchecked((int)0x80000000);
        private const int ExTransparent = 0x20, ExToolWindow = 0x80, ExLayered = 0x80000, ExNoRedirectionBitmap = 0x200000, ExNoActivate = 0x8000000;
        private const uint SwpNoZOrder = 0x4, SwpNoActivate = 0x10, SwpShow = 0x40, LwaAlpha = 2;
        private const int DwmUseHostBackdropBrush = 17;

        private static IntPtr _queue;
        private readonly Compositor _compositor;
        private readonly DesktopWindowTarget _target;
        private readonly ContainerVisual _root;
        private readonly SpriteVisual _visual;
        private readonly CompositionRoundedRectangleGeometry _shape;
        private readonly CompositionRoundedRectangleGeometry[] _shadow = new CompositionRoundedRectangleGeometry[10];

        public Backdrop()
        {
            CreateHandle(new Forms.CreateParams
            {
                Caption = "GlassIsland.Backdrop",
                Style = WsPopup,
                ExStyle = ExTransparent | ExToolWindow | ExLayered | ExNoRedirectionBitmap | ExNoActivate,
            });
            SetLayeredWindowAttributes(Handle, 0, 255, LwaAlpha);
            int on = 1;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(Handle, DwmUseHostBackdropBrush, ref on, sizeof(int)));
            if (_queue == IntPtr.Zero)
            {
                var options = new QueueOptions { Size = Marshal.SizeOf(typeof(QueueOptions)), ThreadType = 2, ApartmentType = 2 };
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out _queue));
            }

            _compositor = new Compositor();
            IntPtr target;
            ((ICompositorDesktopInterop)(object)_compositor).CreateDesktopWindowTarget(Handle, 0, out target);
            try { _target = (DesktopWindowTarget)Marshal.GetObjectForIUnknown(target); }
            finally { Marshal.Release(target); }

            _shape = _compositor.CreateRoundedRectangleGeometry();
            _visual = _compositor.CreateSpriteVisual();
            _visual.Brush = _compositor.CreateHostBackdropBrush();
            _visual.Clip = _compositor.CreateGeometricClip(_shape);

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
            _root.Opacity = 0;
            _target.Root = _root;
        }

        public void Hide()
        {
            _root.StopAnimation("Opacity");
            _root.Opacity = 0;
        }

        public void Show()
        {
            var fade = _compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, 1);
            fade.Duration = TimeSpan.FromMilliseconds(180);
            _root.StartAnimation("Opacity", fade);
        }

        public void Place(int x, int y, int width, int height)
        {
            SetWindowPos(Handle, IntPtr.Zero, x, y, width, height, SwpNoActivate | SwpNoZOrder | SwpShow);
        }

        public void SetShape(float x, float y, float width, float height, float radius, float scale)
        {
            var size = new Vector2(width, height);
            _visual.Offset = new Vector3(x, y, 0);
            _visual.Size = size;
            _shape.Size = size;
            _shape.CornerRadius = new Vector2(radius);
            for (int i = 0; i < _shadow.Length; i++)
            {
                float spread = (i + 1) * 1.7f * scale;
                _shadow[i].Offset = new Vector2(x - spread, y - spread + 4 * scale);
                _shadow[i].Size = size + new Vector2(2 * spread);
                _shadow[i].CornerRadius = new Vector2(radius + spread);
            }
        }

        public void Dispose()
        {
            _target.Dispose();
            _compositor.Dispose();
            DestroyHandle();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueueOptions
        {
            public int Size, ThreadType, ApartmentType;
        }

        [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICompositorDesktopInterop
        {
            void CreateDesktopWindowTarget(IntPtr hwnd, int isTopmost, out IntPtr target);
        }

        [DllImport("coremessaging.dll")] private static extern int CreateDispatcherQueueController(QueueOptions options, out IntPtr controller);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }

    /// <summary>Окно установщика из того же стекла, что виджет.</summary>
    internal abstract class GlassWindow : Window
    {
        private const double ShadowRoom = 22, Radius = 22;

        private readonly Backdrop _glass;
        private readonly Border _frame;
        private readonly Border _veil = new Border { Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x1C, 0x1C, 0x1C)), CornerRadius = new CornerRadius(Radius - 1), Opacity = 0, IsHitTestVisible = false };

        protected readonly StackPanel Body = new StackPanel { Margin = new Thickness(28, 0, 28, 26) };

        protected GlassWindow(string heading, double width)
        {
            Resources = Look.Load();
            Title = Program.Title;
            Icon = Look.AppIcon();
            Width = width + 2 * ShadowRoom;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.CanMinimize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            UseLayoutRounding = true;
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            var close = new Button { Content = "\uE711", Style = (Style)Resources["Chrome"], IsCancel = true, VerticalAlignment = VerticalAlignment.Top };
            System.Windows.Automation.AutomationProperties.SetName(close, "Закрыть");
            close.Click += delegate { Close(); };
            DockPanel.SetDock(close, Dock.Right);
            var header = new DockPanel { Margin = new Thickness(28, 14, 12, 4) };
            header.Children.Add(close);
            header.Children.Add(new TextBlock { Text = heading, FontSize = 24, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            var page = new StackPanel();
            page.Children.Add(header);
            page.Children.Add(Body);

            var layers = new Grid();
            layers.Children.Add(_veil);
            layers.Children.Add(new Liquid { Radius = Radius - 1 });
            layers.Children.Add(page);
            _frame = new Border
            {
                Margin = new Thickness(ShadowRoom), CornerRadius = new CornerRadius(Radius), BorderThickness = new Thickness(1), BorderBrush = Liquid.Rim,
                Background = new SolidColorBrush(Look.Transparent ? Color.FromArgb(0x8A, 0, 0, 0) : Color.FromArgb(0xF7, 0x24, 0x24, 0x24)), Child = layers,
            };
            Content = _frame;

            _glass = new Backdrop();
            new WindowInteropHelper(this).Owner = _glass.Handle;
            LayoutUpdated += delegate { PlaceGlass(); };
            LocationChanged += delegate { PlaceGlass(); };
            Loaded += delegate
            {
                PlaceGlass();
                _glass.Show();
                _frame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
                Activate();
            };
            StateChanged += delegate
            {
                if (WindowState == WindowState.Minimized) _glass.Hide();
                else _glass.Show();
            };
            Closed += delegate { _glass.Dispose(); };
            // На ходу стекло и содержимое расходятся на кадр, поэтому размытие в пути заменяет плотный фон.
            _frame.MouseLeftButtonDown += delegate
            {
                _glass.Hide();
                _veil.Opacity = 1;
                DragMove();
                _veil.Opacity = 0;
                _glass.Show();
            };
        }

        protected TextBlock AddText(string text, bool dim, double bottom)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, bottom) };
            if (dim)
            {
                block.Foreground = (Brush)Resources["Muted"];
                block.FontSize = 13;
            }
            Body.Children.Add(block);
            return block;
        }

        protected static Button CreateButton(string text, bool primary, Action click)
        {
            var button = new Button { Content = text, IsDefault = primary, Margin = new Thickness(8, 0, 0, 0) };
            button.Click += delegate { click(); };
            return button;
        }

        private void PlaceGlass()
        {
            var source = PresentationSource.FromVisual(this);
            if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized || source == null || _glass.Handle == IntPtr.Zero) return;
            double scale = source.CompositionTarget.TransformToDevice.M11;
            _glass.Place((int)Math.Round(Left * scale), (int)Math.Round(Top * scale), (int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale));
            Point at = _frame.TranslatePoint(new Point(), this);
            _glass.SetShape((float)(at.X * scale), (float)(at.Y * scale), (float)(_frame.ActualWidth * scale), (float)(_frame.ActualHeight * scale), (float)(Radius * scale), (float)scale);
        }
    }

    internal static class Look
    {
        public static bool Transparent
        {
            get
            {
                object value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1);
                return !(value is int) || (int)value != 0;
            }
        }

        public static ResourceDictionary Load()
        {
            using (var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Look.xaml"))
                return (ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        }

        public static ImageSource AppIcon()
        {
            using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath))
                return Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        }
    }
}
