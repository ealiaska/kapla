using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GlassIsland;

/// <param name="CanPip">null, если в браузере осталась прежняя версия расширения.</param>
/// <param name="Rate">Скорость видео; null у прежних версий расширения.</param>
public sealed record YouTubeState(string Title, bool Playing, bool CanLike, bool Liked, bool? CanPip = null, bool Pip = false, double? Rate = null);
public sealed record BrowserTab(int Id, string Title, string Host, bool Audible, YouTubeState? YouTube)
{
    public string Site => Host switch
    {
        "music.youtube.com" => "YouTube Music",
        "www.youtube.com" => "YouTube",
        "open.spotify.com" => "Spotify",
        _ => Host.StartsWith("www.", StringComparison.Ordinal) ? Host[4..] : Host,
    };
}

/// <summary>
/// Принимает вкладки от расширения. Браузер запускает копию этой программы в режиме моста
/// (<see cref="NativeHost"/>), а она передаёт сообщения сюда по каналу, доступному только текущему пользователю.
/// </summary>
public sealed class BrowserBridge(Dispatcher dispatcher, string pipeName = BrowserBridge.DefaultPipe) : IDisposable
{
    public const string DefaultPipe = "GlassIsland.Browser";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Message(string? Type, string? Browser, List<BrowserTab>? Tabs, string? Key, string? Error);
    private sealed class Connection(StreamWriter writer)
    {
        public StreamWriter Writer { get; } = writer;
        public string Browser { get; set; } = "";
        public List<BrowserTab> Tabs { get; set; } = [];
        public TaskCompletionSource<string>? Reply { get; set; }
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly List<Connection> _connections = []; // только из потока интерфейса

    public event Action? Changed;

    public IEnumerable<(BrowserTab Tab, string Browser)> Tabs => _connections.SelectMany(c => c.Tabs.Select(t => (t, c.Browser)));
    public IReadOnlyList<string> Connected => [.. _connections.Select(c => c.Browser).Where(b => b != "").Distinct()];

    public void Start() => _ = Task.Run(AcceptAsync);

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                _ = ServeAsync(pipe);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                pipe?.Dispose();
                Settings.Log(e);
                await Task.Delay(5000);
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        using var _ = pipe;
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        var connection = new Connection(new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true });
        await dispatcher.InvokeAsync(() => _connections.Add(connection));
        try
        {
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                Message? message;
                try { message = JsonSerializer.Deserialize<Message>(line, Json); }
                catch (JsonException e) { Settings.Log(e); continue; }
                if (message is { Type: "pip-key" or "pip-result" })
                {
                    await dispatcher.InvokeAsync(() => connection.Reply?.TrySetResult(message.Key ?? message.Error ?? ""));
                    continue;
                }
                if (message is not { Type: "tabs", Tabs: { } tabs }) continue;
                await dispatcher.InvokeAsync(() =>
                {
                    connection.Browser = message.Browser ?? "Браузер";
                    connection.Tabs = tabs;
                    Changed?.Invoke();
                });
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            // Браузер закрылся.
        }
        await dispatcher.InvokeAsync(() =>
        {
            _connections.Remove(connection);
            Changed?.Invoke();
        });
    }

    public Task FocusAsync(BrowserTab tab)
    {
        // Без разрешения Windows лишь мигнёт значком браузера на панели задач.
        AllowSetForegroundWindow(-1);
        return SendAsync("focus", tab);
    }

    public Task LikeAsync(BrowserTab tab) => SendAsync("like", tab);
    public Task SeekAsync(BrowserTab tab, double seconds) => SendAsync("seek", tab, seconds);
    public Task SetRateAsync(BrowserTab tab, double rate) => SendAsync("rate", tab, rate);
    public Task NextAsync(BrowserTab tab) => SendAsync("next", tab);

    /// <summary>Открывает или закрывает «картинку в картинке». Возвращает текст ошибки или null.</summary>
    public async Task<string?> TogglePipAsync(BrowserTab tab)
    {
        if (tab.YouTube is { Pip: true })
        {
            await SendAsync("pip-exit", tab);
            return null;
        }
        if (Find(tab) is not { } connection) return "Вкладка уже закрыта";

        // Браузер открывает такое окно только в ответ на действие человека, и команда от виджета им не считается.
        // Поэтому расширение запоминает вкладку, а виджет нажимает закреплённое за расширением сочетание клавиш.
        string? key = tab.YouTube?.CanPip is null ? null : await AskAsync(connection, () => SendAsync("pip", tab));
        if (key is null) return "Обновите расширение: откройте chrome://extensions и нажмите ↻ у Kapla";
        if (key == "" || Shortcut.Parse(key) is not { } codes)
            return "Назначьте расширению сочетание вида Ctrl+Shift+9 со значением «Глобально» на странице chrome://extensions/shortcuts";
        return await AskAsync(connection, () => { Shortcut.Press(codes); return Task.CompletedTask; }) switch
        {
            null => $"Браузер не отозвался на {key}. Возможно, сочетание занято другой программой",
            "" => null,
            var error => $"Не получилось открыть окно с видео: {error}",
        };
    }

    private static async Task<string?> AskAsync(Connection connection, Func<Task> send)
    {
        var reply = connection.Reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await send();
        return await Task.WhenAny(reply.Task, Task.Delay(3000)) == reply.Task ? await reply.Task : null;
    }

    private Connection? Find(BrowserTab tab) => _connections.FirstOrDefault(c => c.Tabs.Any(t => t.Id == tab.Id && t.Host == tab.Host));

    private async Task SendAsync(string command, BrowserTab tab, double value = 0)
    {
        if (Find(tab) is not { } connection) return;
        try { await connection.Writer.WriteLineAsync(JsonSerializer.Serialize(new { cmd = command, tabId = tab.Id, value })); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { Settings.Log(e); }
    }

    public void Dispose() => _stop.Cancel();

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}

/// <summary>Нажимает сочетание клавиш, записанное так, как его показывает браузер.</summary>
public static class Shortcut
{
    public static byte[]? Parse(string text)
    {
        var codes = text.Split('+').Select(part => part.Trim().ToUpperInvariant() switch
        {
            "CTRL" => (byte)0x11,
            "SHIFT" => (byte)0x10,
            "ALT" => (byte)0x12,
            [var c and (>= '0' and <= '9' or >= 'A' and <= 'Z')] => (byte)c,
            _ => (byte)0,
        }).ToArray();
        return codes.Length > 1 && !codes.Contains((byte)0) ? codes : null;
    }

    public static void Press(byte[] codes)
    {
        const uint keyUp = 2;
        foreach (byte code in codes) keybd_event(code, 0, 0, 0);
        foreach (byte code in codes.Reverse()) keybd_event(code, 0, keyUp, 0);
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
}

/// <summary>Режим моста: сообщения браузера (длина + JSON) превращаются в строки канала и обратно.</summary>
public static class NativeHost
{
    private const int MaxMessage = 4 * 1024 * 1024;

    public static void Run(string pipeName = BrowserBridge.DefaultPipe) => RunAsync(pipeName).GetAwaiter().GetResult();

    private static async Task RunAsync(string pipeName)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        StreamWriter? widget = null;

        var fromBrowser = Task.Run(async () =>
        {
            var header = new byte[4];
            while (await input.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false) == 4)
            {
                int length = BitConverter.ToInt32(header);
                if (length is <= 0 or > MaxMessage) return;
                var body = new byte[length];
                await input.ReadExactlyAsync(body);
                if (Volatile.Read(ref widget) is not { } target) continue; // виджет закрыт; при подключении он получит всё заново
                try { await target.WriteLineAsync(Encoding.UTF8.GetString(body)); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }
        });

        while (!fromBrowser.IsCompleted)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                pipe.Connect(0);
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                Volatile.Write(ref widget, new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true });
                await WriteAsync(output, """{"cmd":"hello"}""");
                while (true)
                {
                    var next = reader.ReadLineAsync();
                    if (await Task.WhenAny(next, fromBrowser) == fromBrowser) return; // браузер закрылся
                    if (await next is not { } line) break;
                    await WriteAsync(output, line);
                }
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
            {
                // Виджет не запущен или только что закрылся.
            }
            Volatile.Write(ref widget, null);
            await Task.WhenAny(fromBrowser, Task.Delay(2000));
        }
    }

    private static async Task WriteAsync(Stream output, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        await output.WriteAsync(BitConverter.GetBytes(body.Length));
        await output.WriteAsync(body);
        await output.FlushAsync();
    }
}

/// <summary>Регистрация моста в браузерах для текущего пользователя.</summary>
public static class BrowserSetup
{
    public const string ExtensionId = "ladegidkcbakgagfadakbkhdheomfmci"; // следует из key в extension/manifest.json
    private const string HostName = "com.glassisland.host";
    private static readonly string[] Browsers =
        [@"Google\Chrome", @"Microsoft\Edge", @"BraveSoftware\Brave-Browser", @"Chromium"];

    public static string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "extension");
    private static string ManifestPath => Path.Combine(Settings.Folder, HostName + ".json");

    private static string KeyFor(string browser) => $@"Software\{browser}\NativeMessagingHosts\{HostName}";

    public static bool IsRegistered
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyFor(Browsers[0]));
            return key is not null;
        }
    }

    public static void Register()
    {
        Directory.CreateDirectory(Settings.Folder);
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(new
        {
            name = HostName,
            description = "Kapla",
            path = Environment.ProcessPath,
            type = "stdio",
            allowed_origins = new[] { $"chrome-extension://{ExtensionId}/" },
        }));
        foreach (string browser in Browsers)
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyFor(browser));
            key.SetValue(null, ManifestPath);
        }
    }

    public static void Unregister()
    {
        foreach (string browser in Browsers) Registry.CurrentUser.DeleteSubKey(KeyFor(browser), throwOnMissingSubKey: false);
        File.Delete(ManifestPath);
    }
}
