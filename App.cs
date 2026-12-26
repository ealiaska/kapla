using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace GlassIsland;

/// <summary>Точка входа, значок в трее и меню.</summary>
public static class App
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Так браузер запускает мост для расширения: первым аргументом идёт адрес расширения.
        if (args.Length > 0 && args[0].StartsWith("chrome-extension://", StringComparison.Ordinal))
        {
            NativeHost.Run();
            return;
        }

        using var mutex = new Mutex(true, @"Local\GlassIsland.SingleInstance", out bool isFirst);
        if (!isFirst) return;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += OnUnhandled;
        app.Resources = new ResourceDictionary { Source = new Uri("/Kapla;component/Theme.xaml", UriKind.Relative) };

        Autostart.Refresh();
        var settings = Settings.Load();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var bridge = new BrowserBridge(app.Dispatcher);
        var spotify = new SpotifyClient(http, Path.Combine(Settings.Folder, "spotify.dat"));
        spotify.Load();
        if (BrowserSetup.IsRegistered) TryRegisterBrowser(); // программу могли перенести в другую папку
        var calendar = new CalendarClient(http, Path.Combine(Settings.Folder, "calendar.dat"));
        calendar.Load();
        var island = new IslandWindow(settings, new PlayerHub(new MediaService(app.Dispatcher), spotify, bridge), http, calendar);
        using var icon = CreateIcon();
        using var tray = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "Kapla",
            Visible = true,
        };
        void ShowMenu() => GlassMenu.Open(BuildMenu(app, island, settings, spotify, bridge));
        island.MenuRequested += ShowMenu;
        tray.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Right) ShowMenu(); };

        void Notify(string text, Forms.ToolTipIcon kind)
        {
            // Поверх игры или фильма своё окно не показываем: Windows сама придержит уведомление.
            if (island.IsHiddenByFullscreen) tray.ShowBalloonTip(5000, "Kapla", text, kind);
            else GlassToast.Show(text);
        }

        spotify.Notice += text =>
        {
            // Карточка закрыта, а вход истёк: иначе пользователь об этом не узнает.
            if (!spotify.IsConnected) Notify(text, Forms.ToolTipIcon.Info);
        };

        island.Alert += text => Notify(text, Forms.ToolTipIcon.Warning);

        using var converter = Converter.Start();
        island.ArriveAsDrop(withWindows: args.Contains(Autostart.Argument));
        island.Show();
        island.StartServices(ScreenshotWatcher.DefaultFolder);
        if (!island.SetHotkey(settings.Hotkey))
            Notify($"Сочетание {settings.Hotkey} занято другой программой. Выберите другое в меню «Горячая клавиша…»", Forms.ToolTipIcon.Info);
        app.Run();
        tray.Visible = false;
        settings.Save();
    }

    private static List<MenuEntry?> BuildMenu(Application app, IslandWindow island, Settings settings, SpotifyClient spotify, BrowserBridge bridge)
    {
        MenuEntry Switch(string glyph, string text, Func<bool> get, Action<bool> set) => new(glyph, text, () => set(!get()), get);

        List<MenuEntry?> parts = [.. IslandWindow.Optional.Select(part => Switch("", part.Name, () => !settings.Hidden.Contains(part.Key), on =>
        {
            settings.Hidden.Remove(part.Key);
            if (!on) settings.Hidden.Add(part.Key);
            settings.Save();
            island.UpdateParts();
        }))];

        return
        [
            new("\uE8D6", spotify.IsConnected ? "Отключить Spotify" : "Подключить Spotify…", () =>
            {
                if (spotify.IsConnected) spotify.Disconnect();
                else ShowDialogOnce(() => new SpotifyDialog(spotify));
            }),
            new("\uEA86", "Расширение для браузера…", () => { if (TryRegisterBrowser()) ShowDialogOnce(() => new BrowserDialog(bridge)); }),
            new("\uE753", settings.City is { } city ? $"Погода: {city.Name}" : "Погода: выбрать город", island.OpenWeather),
            new("\uE787", "Календарь…", () => ShowDialogOnce(() => new CalendarDialog(island.Calendar, island.ReloadOnline))),
            new("\uE765", "Горячая клавиша…", () => ShowDialogOnce(() => new HotkeyDialog(settings, island.SetHotkey))),
            null,
            new("\uE7B3", "Что показывать", null, Children: parts),
            Switch("\uE77F", "Запоминать буфер обмена", () => settings.KeepClipboard, on =>
            {
                settings.KeepClipboard = on;
                settings.Save();
                if (island.Clips is not { } clips) return;
                clips.Enabled = on;
                if (!on) clips.Clear();
            }),
            Switch("\uE7A8", "Складывать снимки на полку", () => settings.ScreenshotsToShelf, on => { settings.ScreenshotsToShelf = on; settings.Save(); }),
            Switch("\uE73F", "Сжимать при развёрнутых окнах", () => settings.ShrinkOnMaximized, on =>
            {
                settings.ShrinkOnMaximized = on;
                settings.Save();
                island.CheckForeground();
            }),
            Switch("\uE945", "Запускать вместе с Windows", () => Autostart.IsEnabled, Autostart.Set),
            new("\uE74A", "Вернуть наверх в центр", island.ResetPosition),
            null,
            new("\uE7E8", "Выход", app.Shutdown),
        ];
    }

    private static void ShowDialogOnce<T>(Func<T> create) where T : Window
    {
        var window = Application.Current.Windows.OfType<T>().FirstOrDefault() ?? create();
        window.Show();
        window.Activate();
    }

    private static bool TryRegisterBrowser()
    {
        try
        {
            BrowserSetup.Register();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Settings.Log(e);
            MessageDialog.Show($"Не удалось подготовить связь с браузером:\n{e.Message}");
            return false;
        }
    }

    private static Drawing.Icon CreateIcon()
    {
        using var file = Application.GetResourceStream(new Uri("/Kapla;component/Kapla.ico", UriKind.Relative)).Stream;
        return new Drawing.Icon(file, Forms.SystemInformation.SmallIconSize);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Settings.Log(e.Exception);
        MessageDialog.Show($"Виджет остановлен из-за ошибки:\n{e.Exception.Message}\n\nПодробности: {Settings.LogPath}");
        e.Handled = true;
        Application.Current.Shutdown(1);
    }
}
