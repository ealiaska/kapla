using System.Buffers.Text;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassIsland;

public sealed record SpotifyTrack(
    string Uri, string Title, string Artist, string? ArtUrl, bool IsPlaying,
    TimeSpan Progress, TimeSpan Length, DateTimeOffset At, string Device,
    bool CanToggle, bool CanPrevious, bool CanNext, bool CanSeek);

/// <summary>Ошибка с текстом, который можно показать пользователю.</summary>
public sealed class SpotifyException(string message) : Exception(message);

/// <summary>
/// Spotify Web API. Вход по PKCE: секрет приложения не нужен и нигде не хранится.
/// Все члены вызываются из потока интерфейса.
/// </summary>
public sealed class SpotifyClient(HttpClient http, string storePath)
{
    public const int CallbackPort = 43127;
    public static readonly string RedirectUri = $"http://127.0.0.1:{CallbackPort}/callback";
    private const string Api = "https://api.spotify.com/v1";
    private const string TokenUrl = "https://accounts.spotify.com/api/token";
    private const string Scopes = "user-read-playback-state user-modify-playback-state user-library-read user-library-modify " +
        "playlist-read-private playlist-read-collaborative playlist-modify-private playlist-modify-public";

    private sealed record Saved(string ClientId, string? RefreshToken);

    private Saved? _saved;
    private string? _accessToken;
    private DateTimeOffset _accessExpires, _blockedUntil, _nextPoll;
    private Task<string>? _refreshing;
    private bool _polling;
    private int _failures;
    private string? _userId, _artUrl;

    public bool IsConnected => _saved?.RefreshToken is not null;
    public string ClientId => _saved?.ClientId ?? "";
    public SpotifyTrack? Track { get; private set; }
    public bool? Liked { get; private set; }
    public BitmapSource? Art { get; private set; }

    public event Action? Changed;
    public event Action<string>? Notice;

    // ---------- Вход ----------

    public void Load()
    {
        try
        {
            if (!File.Exists(storePath)) return;
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(storePath), null, DataProtectionScope.CurrentUser);
            _saved = JsonSerializer.Deserialize<Saved>(data);
        }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            Settings.Log(e);
        }
    }

    private void Save(Saved saved)
    {
        _saved = saved;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
            // Шифруется ключом учётной записи Windows: другой пользователь или компьютер файл не прочитает.
            File.WriteAllBytes(storePath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(saved), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
        {
            Settings.Log(e);
        }
    }

    public async Task ConnectAsync(string clientId, Action<string> openBrowser, CancellationToken cancel)
    {
        string verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(64));
        string challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));

        using var listener = StartListener();
        // Для адреса 127.0.0.1 Spotify принимает любой порт, важен только путь.
        string redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";
        openBrowser("https://accounts.spotify.com/authorize?response_type=code&code_challenge_method=S256" +
            $"&client_id={Uri.EscapeDataString(clientId)}&scope={Uri.EscapeDataString(Scopes)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirect)}&code_challenge={challenge}&state={state}");

        string code = await WaitForCodeAsync(listener, state, cancel);
        var token = await RequestTokenAsync(new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect,
            ["client_id"] = clientId, ["code_verifier"] = verifier,
        }, cancel);

        _blockedUntil = default;
        _userId = null;
        Accept(token, clientId, null);
        await PollAsync();
    }

    private static TcpListener StartListener()
    {
        var listener = new TcpListener(IPAddress.Loopback, CallbackPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            listener = new TcpListener(IPAddress.Loopback, 0); // порт занят другой программой
            listener.Start();
        }
        return listener;
    }

    private static async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken cancel)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(3)); // браузер открывает и пустые соединения «про запас»
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                string[] request = (await reader.ReadLineAsync(limit.Token) ?? "").Split(' ');
                while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 }) { }
                if (request.Length < 2 || !request[1].StartsWith("/callback?", StringComparison.Ordinal))
                {
                    await ReplyAsync(stream, "404 Not Found", "Не найдено");
                    continue;
                }

                var query = HttpUtility.ParseQueryString(request[1]["/callback?".Length..]);
                if (query["state"] != state)
                {
                    await ReplyAsync(stream, "400 Bad Request", "Этот ответ не от текущего входа");
                    continue;
                }
                if (query["code"] is { Length: > 0 } code)
                {
                    await ReplyAsync(stream, "200 OK", "Готово! Вернитесь к виджету, эту вкладку можно закрыть.");
                    return code;
                }
                await ReplyAsync(stream, "200 OK", "Вход отменён. Эту вкладку можно закрыть.");
                throw new SpotifyException("Spotify не дал доступ: вход отменён.");
            }
            catch (Exception e) when (e is IOException || e is OperationCanceledException && !cancel.IsCancellationRequested)
            {
                // Пустое или оборванное соединение, ждём настоящее.
            }
        }
    }

    private static async Task ReplyAsync(Stream stream, string status, string text)
    {
        string html = $"<!doctype html><meta charset=utf-8><title>Kapla</title><body style=\"font:20px 'Segoe UI';display:grid;place-items:center;height:90vh\">{text}";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(html)}\r\nConnection: close\r\n\r\n{html}"));
    }

    public void Disconnect()
    {
        if (_saved is not null) Save(_saved with { RefreshToken = null });
        _accessToken = null;
        SetTrack(null);
    }

    private async Task<JsonElement> RequestTokenAsync(Dictionary<string, string> form, CancellationToken cancel = default)
    {
        try
        {
            using var response = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(form), cancel);
            var json = ParseJson(await response.Content.ReadAsStringAsync(cancel));
            if (response.IsSuccessStatusCode && json is { } token) return token;

            string error = json is { ValueKind: JsonValueKind.Object } root ? Text(root, "error") : "";
            if (error == "invalid_grant" && form["grant_type"] == "refresh_token")
            {
                // Spotify требует входить заново раз в полгода.
                Disconnect();
                throw new SpotifyException("Вход в Spotify истёк. Подключите его снова в меню виджета.");
            }
            throw new SpotifyException(error == "invalid_client"
                ? "Spotify не узнал Client ID. Проверьте, что он скопирован целиком."
                : $"Spotify отклонил вход ({(error == "" ? (int)response.StatusCode : error)}).");
        }
        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException && !cancel.IsCancellationRequested)
        {
            throw new SpotifyException("Нет связи со Spotify.");
        }
    }

    private void Accept(JsonElement token, string clientId, string? previousRefresh)
    {
        _accessToken = token.GetProperty("access_token").GetString();
        _accessExpires = DateTimeOffset.Now.AddSeconds(token.GetProperty("expires_in").GetInt32() - 60);
        string refresh = Text(token, "refresh_token");
        Save(new Saved(clientId, refresh == "" ? previousRefresh : refresh));
    }

    private async Task<string> GetTokenAsync()
    {
        if (_accessToken is { } token && DateTimeOffset.Now < _accessExpires) return token;
        // Одновременные запросы ждут одно обновление: старый ключ после замены перестаёт работать.
        var refreshing = _refreshing ??= RefreshTokenAsync();
        try { return await refreshing; }
        finally { if (_refreshing == refreshing) _refreshing = null; }
    }

    private async Task<string> RefreshTokenAsync()
    {
        if (_saved is not { RefreshToken: { } refresh, ClientId: var clientId }) throw new SpotifyException("Spotify не подключён.");
        var token = await RequestTokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = clientId });
        Accept(token, clientId, refresh);
        return _accessToken!;
    }

    // ---------- Запросы ----------

    private async Task<JsonElement?> CallAsync(HttpMethod method, string path, object? body = null)
    {
        if (DateTimeOffset.Now < _blockedUntil) throw LimitReached();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                string token = await GetTokenAsync();
                using var request = new HttpRequestMessage(method, Api + path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (body is not null) request.Content = JsonContent.Create(body);
                else if (method != HttpMethod.Get) request.Content = new ByteArrayContent([]); // иначе не будет Content-Length

                using var response = await http.SendAsync(request);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    if (_accessToken == token) _accessToken = null;
                    continue;
                }
                var json = ParseJson(await response.Content.ReadAsStringAsync());
                if (response.IsSuccessStatusCode) return json;
                throw Explain(response, json);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new SpotifyException("Нет связи со Spotify.");
        }
    }

    private SpotifyException LimitReached() => new($"Лимит запросов Spotify, пауза до {_blockedUntil.ToLocalTime():HH:mm:ss}.");

    private SpotifyException Explain(HttpResponseMessage response, JsonElement? json)
    {
        string reason = "", message = "";
        if (json is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            reason = Text(error, "reason");
            message = Text(error, "message");
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            // При исчерпанной квоте Spotify просит не повторять запросы автоматически.
            var wait = reason == "QUOTA_EXCEEDED" ? TimeSpan.FromHours(1) : response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
            _blockedUntil = DateTimeOffset.Now + wait;
            return LimitReached();
        }
        return new SpotifyException(
            reason == "NO_ACTIVE_DEVICE" ? "Spotify нигде не открыт. Выберите устройство." :
            reason == "PREMIUM_REQUIRED" || message.Contains("premium", StringComparison.OrdinalIgnoreCase) ? "Для этого нужен Spotify Premium." :
            response.StatusCode == HttpStatusCode.Forbidden ? "Spotify не разрешил это действие." :
            $"Ошибка Spotify {(int)response.StatusCode}. {message}".TrimEnd());
    }

    private static JsonElement? ParseJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null; // часть команд отвечает простым текстом
        }
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static bool Flag(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private static int Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : 0;
    private static IEnumerable<JsonElement> Items(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : [];
    private static string Artists(JsonElement item) => string.Join(", ", Items(item, "artists").Select(a => Text(a, "name")));

    // ---------- Опрос ----------

    /// <summary>
    /// Раз в секунду решает, пора ли спросить Spotify. Квота личных приложений не опубликована,
    /// поэтому часто спрашиваем только при раскрытой карточке.
    /// </summary>
    public void Tick(bool open, bool hidden)
    {
        var now = DateTimeOffset.Now;
        if (!IsConnected || _polling || now < _blockedUntil) return;
        if (open && _failures == 0 && _nextPoll > now.AddSeconds(5)) _nextPoll = now;
        if (now < _nextPoll) return;

        double wait = hidden ? 120 : open ? 5 : 60;
        if (!open && !hidden && Track is { IsPlaying: true } t)
            wait = Math.Clamp((t.Length - Position(t)).TotalSeconds + 1, 5, 30); // сразу после конца трека
        _nextPoll = now.AddSeconds(wait * (1 << Math.Min(_failures, 3)));
        _ = PollAsync();
    }

    /// <summary>Просит обновиться раньше, например когда сменился трек на этом компьютере.</summary>
    public void PollSoon()
    {
        var soon = DateTimeOffset.Now.AddSeconds(1);
        if (_nextPoll > soon) _nextPoll = soon;
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var state = await CallAsync(HttpMethod.Get, "/me/player?additional_types=track,episode");
            if (!IsConnected) return;
            var track = state is { ValueKind: JsonValueKind.Object } s ? ReadTrack(s) : null;
            SetTrack(track);
            _failures = 0;
            if (track is null) return;
            await LoadArtAsync(track.ArtUrl);
            if (Liked is null) await LoadLikedAsync(track.Uri);
        }
        catch (SpotifyException e)
        {
            // Фоновый опрос не беспокоит пользователя, кроме случая, когда нужен новый вход.
            _failures++;
            if (!IsConnected) Notice?.Invoke(e.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    private static SpotifyTrack? ReadTrack(JsonElement state)
    {
        if (!state.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) return null;
        state.TryGetProperty("device", out var device);
        JsonElement disallows = default;
        if (state.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Object) actions.TryGetProperty("disallows", out disallows);
        bool playing = Flag(state, "is_playing");
        bool allowed = !Flag(device, "is_restricted"); // такими устройствами нельзя управлять через API

        // У треков обложка и авторы лежат в album и artists, у подкастов в images и show.
        var holder = item.TryGetProperty("album", out var album) && album.ValueKind == JsonValueKind.Object ? album : item;
        string? art = Items(holder, "images").Where(i => Number(i, "height") is 0 or >= 144).Select(i => Text(i, "url")).LastOrDefault();
        string artist = item.TryGetProperty("show", out var show) && show.ValueKind == JsonValueKind.Object ? Text(show, "name") : Artists(item);

        return new SpotifyTrack(Text(item, "uri"), Text(item, "name"), artist, art, playing,
            TimeSpan.FromMilliseconds(Number(state, "progress_ms")), TimeSpan.FromMilliseconds(Number(item, "duration_ms")), DateTimeOffset.Now,
            device.ValueKind == JsonValueKind.Object ? Text(device, "name") : "",
            allowed && !Flag(disallows, playing ? "pausing" : "resuming"),
            allowed && !Flag(disallows, "skipping_prev"), allowed && !Flag(disallows, "skipping_next"), allowed && !Flag(disallows, "seeking"));
    }

    private void SetTrack(SpotifyTrack? track)
    {
        if (track?.Uri != Track?.Uri) Liked = null;
        if (track?.ArtUrl != _artUrl) (_artUrl, Art) = (null, null);
        Track = track;
        Changed?.Invoke();
    }

    private async Task LoadLikedAsync(string uri)
    {
        // Локальные файлы в медиатеку добавить нельзя.
        if (!uri.StartsWith("spotify:track:", StringComparison.Ordinal) && !uri.StartsWith("spotify:episode:", StringComparison.Ordinal)) return;
        var result = await CallAsync(HttpMethod.Get, "/me/library/contains?uris=" + Uri.EscapeDataString(uri));
        if (Track?.Uri != uri || result is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() == 0) return;
        Liked = list[0].ValueKind == JsonValueKind.True;
        Changed?.Invoke();
    }

    private async Task LoadArtAsync(string? url)
    {
        if (url is null || url == _artUrl || !url.StartsWith("https://", StringComparison.Ordinal)) return;
        _artUrl = url;
        try
        {
            using var data = new MemoryStream(await http.GetByteArrayAsync(url));
            var art = MediaService.DecodeArt(data);
            if (_artUrl != url) return;
            Art = art;
            Changed?.Invoke();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or NotSupportedException or FileFormatException)
        {
            _artUrl = null; // без обложки можно жить, попробуем при следующем опросе
        }
    }

    public static TimeSpan Position(SpotifyTrack t)
    {
        var position = t.IsPlaying ? t.Progress + (DateTimeOffset.Now - t.At) : t.Progress;
        return position < t.Length ? position : t.Length;
    }

    // ---------- Действия ----------

    /// <summary>Выполняет действие и показывает ошибку, если оно не удалось.</summary>
    private async Task<bool> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (SpotifyException e)
        {
            Notice?.Invoke(e.Message);
            return false;
        }
    }

    private async Task PlayerCommandAsync(HttpMethod method, string path, Func<SpotifyTrack, SpotifyTrack>? expected = null, object? body = null)
    {
        if (!await TryAsync(() => CallAsync(method, "/me/player" + path, body))) return;
        // Показываем результат сразу: состояние на серверах Spotify обновляется с задержкой.
        if (expected is not null && Track is { } t) SetTrack(expected(t));
        _nextPoll = DateTimeOffset.Now.AddSeconds(1);
    }

    public Task ToggleAsync() => Track is { } track
        ? PlayerCommandAsync(HttpMethod.Put, track.IsPlaying ? "/pause" : "/play",
            t => t with { IsPlaying = !track.IsPlaying, Progress = Position(t), At = DateTimeOffset.Now })
        : Task.CompletedTask;
    public Task NextAsync() => PlayerCommandAsync(HttpMethod.Post, "/next");
    public Task PreviousAsync() => PlayerCommandAsync(HttpMethod.Post, "/previous");

    public Task SeekAsync(double fraction)
    {
        if (Track is not { } track) return Task.CompletedTask;
        var target = track.Length * Math.Clamp(fraction, 0, 1);
        return PlayerCommandAsync(HttpMethod.Put, $"/seek?position_ms={(long)target.TotalMilliseconds}", t => t with { Progress = target, At = DateTimeOffset.Now });
    }

    public async Task ToggleLikeAsync()
    {
        if (Track is not { } track || Liked is not { } liked) return;
        bool done = await TryAsync(() => CallAsync(liked ? HttpMethod.Delete : HttpMethod.Put, "/me/library?uris=" + Uri.EscapeDataString(track.Uri)));
        if (!done || Track?.Uri != track.Uri) return;
        Liked = !liked;
        Changed?.Invoke();
    }

    /// <summary>Списки возвращают null, если Spotify ответил ошибкой: она уже показана.</summary>
    public async Task<List<ListEntry>?> GetQueueAsync()
    {
        JsonElement? json = null;
        if (!await TryAsync(async () => json = await CallAsync(HttpMethod.Get, "/me/player/queue"))) return null;
        return [.. Items(json, "queue").Select(item => new ListEntry(Text(item, "name"), Artists(item), null))];
    }

    public async Task<List<ListEntry>?> GetDevicesAsync()
    {
        JsonElement? json = null;
        if (!await TryAsync(async () => json = await CallAsync(HttpMethod.Get, "/me/player/devices"))) return null;
        return [.. Items(json, "devices").Where(d => Text(d, "id") != "" && !Flag(d, "is_restricted")).Select(d =>
        {
            string id = Text(d, "id");
            bool active = Flag(d, "is_active");
            return new ListEntry(Text(d, "name"), active ? "играет здесь" : "",
                active ? null : () => PlayerCommandAsync(HttpMethod.Put, "", body: new { device_ids = new[] { id }, play = true }));
        })];
    }

    /// <summary>Плейлисты, в которые пользователь может добавлять треки.</summary>
    public async Task<List<ListEntry>?> GetPlaylistsAsync()
    {
        if (Track is not { } track) return [];
        JsonElement? json = null;
        bool loaded = await TryAsync(async () =>
        {
            _userId ??= await CallAsync(HttpMethod.Get, "/me") is { } me ? Text(me, "id") : null;
            json = await CallAsync(HttpMethod.Get, "/me/playlists?limit=50");
        });
        if (!loaded) return null;
        return [.. Items(json, "items")
            .Where(p => Flag(p, "collaborative") || p.TryGetProperty("owner", out var owner) && Text(owner, "id") == _userId)
            .Select(p =>
            {
                string id = Text(p, "id"), name = Text(p, "name");
                return new ListEntry(name, "", async () =>
                {
                    if (await TryAsync(() => CallAsync(HttpMethod.Post, $"/playlists/{Uri.EscapeDataString(id)}/items", new { uris = new[] { track.Uri } })))
                        Notice?.Invoke($"Добавлено в «{name}»");
                });
            })];
    }
}
