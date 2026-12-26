using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GlassIsland;

public sealed record ClipEntry(string? Text, BitmapSource? Image, DateTime At);

/// <summary>Последние скопированные тексты и картинки. Живут только в памяти, на диск не попадают.</summary>
public sealed class ClipboardHistory : IDisposable
{
    private const int WmClipboardUpdate = 0x31D, MaxEntries = 15, MaxImages = 5, MaxText = 200_000;
    // Так менеджеры паролей просят не запоминать скопированное.
    private static readonly string[] Private = ["ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore"];

    private readonly HwndSource _source;
    private readonly DispatcherTimer _read = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private int _attempts;
    private ClipEntry? _own; // запись, которую мы только что вернули в буфер

    public List<ClipEntry> Entries { get; } = [];
    public bool Enabled { get; set; } = true;
    public event Action? Changed;

    public ClipboardHistory(HwndSource source)
    {
        _source = source;
        source.AddHook(Hook);
        AddClipboardFormatListener(source.Handle);
        _read.Tick += (_, _) => Read();
    }

    private nint Hook(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == WmClipboardUpdate && Enabled)
        {
            // Программы часто кладут данные в несколько приёмов, поэтому читаем чуть позже.
            _attempts = 0;
            _read.Stop();
            _read.Start();
        }
        return 0;
    }

    private void Read()
    {
        _read.Stop();
        if (_own is { } own)
        {
            _own = null;
            if (Entries.Remove(own)) Entries.Insert(0, own);
            Changed?.Invoke();
            return;
        }
        try
        {
            if (Clipboard.GetDataObject() is not { } data || IsPrivate(data)) return;
            if (data.GetDataPresent(DataFormats.UnicodeText))
            {
                if (data.GetData(DataFormats.UnicodeText) is string text && text.Trim() != "" && text.Length <= MaxText) Add(new ClipEntry(text, null, DateTime.Now));
            }
            else if (data.GetDataPresent(DataFormats.Bitmap) && Clipboard.GetImage() is { } image)
            {
                var copy = new WriteableBitmap(image); // исходник привязан к буферу обмена
                copy.Freeze();
                Add(new ClipEntry(null, copy, DateTime.Now));
            }
        }
        catch (Exception e) when (e is COMException or OutOfMemoryException or ArgumentException)
        {
            if (e is COMException && ++_attempts < 5) _read.Start(); // буфер занят другой программой
        }
    }

    private static bool IsPrivate(IDataObject data)
    {
        if (Private.Any(data.GetDataPresent)) return true;
        return data.GetDataPresent("CanIncludeInClipboardHistory")
            && data.GetData("CanIncludeInClipboardHistory") is MemoryStream { Length: >= 4 } stream && stream.ReadByte() == 0;
    }

    private void Add(ClipEntry entry)
    {
        if (entry.Text is { } text) Entries.RemoveAll(e => e.Text == text);
        Entries.Insert(0, entry);
        foreach (var extra in Entries.Where(e => e.Image is not null).Skip(MaxImages).ToList()) Entries.Remove(extra);
        if (Entries.Count > MaxEntries) Entries.RemoveRange(MaxEntries, Entries.Count - MaxEntries);
        Changed?.Invoke();
    }

    public void Clear()
    {
        Entries.Clear();
        Changed?.Invoke();
    }

    /// <summary>Возвращает запись в буфер. false, если буфер занят.</summary>
    public bool Put(ClipEntry entry)
    {
        try
        {
            if (Enabled) _own = entry;
            if (entry.Text is { } text) Clipboard.SetText(text);
            else Clipboard.SetImage(entry.Image!);
            return true;
        }
        catch (COMException e)
        {
            _own = null;
            Settings.Log(e);
            return false;
        }
    }

    public void Dispose()
    {
        _read.Stop();
        RemoveClipboardFormatListener(_source.Handle);
        _source.RemoveHook(Hook);
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(nint hwnd);
}
