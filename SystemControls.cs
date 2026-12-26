using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace GlassIsland;

/// <summary>Загрузка процессора, память, батарея и диск.</summary>
public sealed class SystemStats
{
    private long _idle, _total;

    /// <summary>Загрузка с прошлого вызова, 0…1. Первый вызов только запоминает точку отсчёта.</summary>
    public double Cpu()
    {
        GetSystemTimes(out long idle, out long kernel, out long user); // kernel уже включает idle
        long total = kernel + user, span = total - _total, busy = span - (idle - _idle);
        bool first = _total == 0;
        (_idle, _total) = (idle, total);
        return first || span <= 0 ? 0 : Math.Clamp((double)busy / span, 0, 1);
    }

    public static (double Used, double Total) Memory()
    {
        var status = new MemoryStatus { Length = Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref status);
        const double gb = 1 << 30;
        return ((status.Total - status.Available) / gb, status.Total / gb);
    }

    /// <summary>null, если батареи нет.</summary>
    public static (double Charge, bool Charging)? Battery()
    {
        var power = Forms.SystemInformation.PowerStatus;
        if (power.BatteryChargeStatus.HasFlag(Forms.BatteryChargeStatus.NoSystemBattery) || power.BatteryLifePercent > 1) return null;
        return (power.BatteryLifePercent, power.PowerLineStatus == Forms.PowerLineStatus.Online);
    }

    public static (double Free, double Total) Disk()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        const double gb = 1 << 30;
        return (drive.AvailableFreeSpace / gb, drive.TotalSize / gb);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public int Length, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

/// <summary>Замечает новые снимки в папке, куда их сохраняют «Ножницы» (Win+Shift+S) и Win+PrtScn.</summary>
public sealed class ScreenshotWatcher : IDisposable
{
    private static readonly string[] Images = [".png", ".jpg", ".jpeg"];
    private readonly FileSystemWatcher? _watcher;

    /// <summary>Приходит из фонового потока.</summary>
    public event Action<string>? Taken;

    public ScreenshotWatcher(string? folder)
    {
        if (!Directory.Exists(folder)) return;
        _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
        _watcher.Created += (_, e) => Report(e.FullPath);
        _watcher.Renamed += (_, e) =>
        {
            // Переименование готового снимка не новый снимок; новый приходит из временного файла.
            if (!IsImage(e.OldFullPath)) Report(e.FullPath);
        };
        _watcher.EnableRaisingEvents = true;
    }

    public static string? DefaultFolder =>
        SHGetKnownFolderPath(new Guid("B7BEDE81-DF94-4682-A7D8-57A52620B86F"), 0, 0, out string? path) == 0 ? path : null;

    private static bool IsImage(string path) => Images.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    private void Report(string path) { if (IsImage(path)) Taken?.Invoke(path); }
    public void Dispose() => _watcher?.Dispose();

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, int flags, nint token, [MarshalAs(UnmanagedType.LPWStr)] out string? path);
}

/// <summary>Глобальное сочетание клавиш, которое открывает и закрывает карточку.</summary>
public sealed class Hotkey : IDisposable
{
    private const int Id = 1, WmHotkey = 0x312, NoRepeat = 0x4000;
    private readonly HwndSource _source;
    private bool _registered;

    public event Action? Pressed;

    public Hotkey(HwndSource source)
    {
        _source = source;
        source.AddHook(Hook);
    }

    /// <summary>Пустая строка отключает сочетание. Возвращает false, если его уже заняла другая программа.</summary>
    public bool Set(string shortcut)
    {
        Clear();
        if (shortcut == "") return true;
        if (Shortcut.Parse(shortcut) is not { } codes) return false;
        int modifiers = NoRepeat;
        foreach (byte code in codes[..^1]) modifiers |= code switch { 0x12 => 1, 0x11 => 2, 0x10 => 4, _ => 0 };
        return _registered = RegisterHotKey(_source.Handle, Id, modifiers, codes[^1]);
    }

    private void Clear()
    {
        if (_registered) UnregisterHotKey(_source.Handle, Id);
        _registered = false;
    }

    private nint Hook(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == WmHotkey && wparam == Id) Pressed?.Invoke();
        return 0;
    }

    public void Dispose()
    {
        Clear();
        _source.RemoveHook(Hook);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, int modifiers, int key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
}
