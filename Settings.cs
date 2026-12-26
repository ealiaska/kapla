using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace GlassIsland;

public sealed class Note
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

public sealed class Settings
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassIsland"); // прежнее название: так сохраняются настройки и входы
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string LogPath { get; } = Path.Combine(Folder, "error.log");

    /// <summary>Экран, на котором стоит капсула; пусто для основного.</summary>
    public string Monitor { get; set; } = "";
    /// <summary>Место на экране в долях: 0 у левого или верхнего края, 1 у правого или нижнего.</summary>
    public double X { get; set; } = 0.5;
    public double Y { get; set; }
    public bool ShrinkOnMaximized { get; set; } = true;
    public List<string> Shelf { get; set; } = [];
    public List<Note> Notes { get; set; } = [];
    /// <summary>Ключи скрытых частей карточки из <see cref="IslandWindow.Optional"/>.</summary>
    public List<string> Hidden { get; set; } = [];
    public string Hotkey { get; set; } = "Ctrl+Alt+W";
    public City? City { get; set; }
    /// <summary>Когда о чём предупреждали, чтобы не повторяться и после перезапуска.</summary>
    public Dictionary<string, DateTime> WeatherAlerts { get; set; } = [];
    public bool KeepClipboard { get; set; } = true;
    public bool ScreenshotsToShelf { get; set; } = true;

    public static Settings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new Settings();
            var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            loaded.Shelf ??= [];
            loaded.Notes ??= [];
            loaded.Hidden ??= [];
            loaded.WeatherAlerts ??= [];
            loaded.Hotkey ??= "";
            return loaded;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log(e);
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            // Через временный файл, чтобы сбой не оставил настройки наполовину записанными.
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log(e);
        }
    }

    public static void Log(Exception error)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(LogPath, $"{DateTime.Now:s} {error}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Записать журнал некуда, работа виджета от него не зависит.
        }
    }
}

public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GlassIsland"; // имя осталось от прежнего названия, чтобы не появилась вторая запись
    /// <summary>По этому слову виджет узнаёт, что его запустила Windows; его же пишет установщик.</summary>
    public const string Argument = "--startup";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is not null;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {Argument}");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Записи прежних версий были без слова --startup и вели к GlassIsland.exe, который лежал в этой же папке.</summary>
    public static void Refresh()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) is not string value) return;
        string old = Path.Combine(AppContext.BaseDirectory, "GlassIsland.exe");
        if (value == $"\"{Environment.ProcessPath}\"" || value.StartsWith($"\"{old}\"", StringComparison.OrdinalIgnoreCase)) Set(true);
    }
}
