using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace GlassIsland;

public sealed record Track(
    string Title, string Artist, string Source, bool IsPlaying,
    bool CanToggle, bool CanPrevious, bool CanNext, bool CanSeek, int SourceCount, bool IsBrowser = false);

/// <summary>
/// Читает общий медиаслой Windows: туда о себе сообщают Spotify, браузеры и другие плееры.
/// Все публичные члены вызываются из потока интерфейса.
/// </summary>
/// <param name="accepts">Отбор плееров по идентификатору; проверкам он не даёт трогать чужую музыку.</param>
public sealed class MediaService(Dispatcher dispatcher, Func<string, bool>? accepts = null)
{
    /// <summary>Сколько ждать замолчавший плеер: между треками он ненадолго встаёт на паузу или пропадает из списка.</summary>
    private static readonly TimeSpan TrackGap = TimeSpan.FromSeconds(3);
    /// <summary>Сколько помнить пропавший плеер, если остальные на паузе: браузер исчезает, пока открывается следующее видео.</summary>
    private static readonly TimeSpan GoneGap = TimeSpan.FromSeconds(60);
    private static readonly (string Id, string Name)[] Browsers =
    [
        ("chrome", "Chrome"), ("msedge", "Edge"), ("firefox", "Firefox"), ("308046B0AF4A39CB", "Firefox"),
        ("opera", "Opera"), ("brave", "Brave"), ("vivaldi", "Vivaldi"),
    ];

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private IReadOnlyList<Session> _sessions = [];
    private Session? _active;
    private string? _pinnedId;
    private string _artKey = "", _siteKey = "", _site = "";
    private bool _refreshQueued, _refreshing, _reloadSessions = true;

    /// <summary>Активный плеер играл; <see cref="_silentSince"/> отмечает, когда он замолчал.</summary>
    private bool _wasPlaying;
    private DateTimeOffset? _silentSince;

    /// <summary>Позиция после перемотки, пока плеер не сообщит свою.</summary>
    private (Session Session, TimeSpan Position, DateTimeOffset At, DateTimeOffset Reported)? _seek;

    public Track? Current { get; private set; }
    public ImageSource? Art { get; private set; }
    public event Action? Changed;
    public event Action? TimelineChanged;

    public async Task StartAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.SessionsChanged += (_, _) => dispatcher.BeginInvoke(QueueReload);
        _manager.CurrentSessionChanged += (_, _) => QueueRefresh();
        QueueReload();
    }

    private void QueueReload()
    {
        _reloadSessions = true;
        QueueRefresh();
    }

    private void ReloadSessions()
    {
        foreach (var s in _sessions)
        {
            try
            {
                s.MediaPropertiesChanged -= OnProperties;
                s.PlaybackInfoChanged -= OnPlayback;
                s.TimelinePropertiesChanged -= OnTimeline;
            }
            catch (COMException)
            {
                // Этот плеер уже закрыт, отписываться не от чего.
            }
        }
        _sessions = [];
        _sessions = [.. _manager!.GetSessions().Where(s => accepts?.Invoke(s.SourceAppUserModelId) != false)];
        foreach (var s in _sessions)
        {
            s.MediaPropertiesChanged += OnProperties;
            s.PlaybackInfoChanged += OnPlayback;
            s.TimelinePropertiesChanged += OnTimeline;
        }
    }

    private void OnProperties(Session s, MediaPropertiesChangedEventArgs e) => dispatcher.BeginInvoke(() =>
    {
        _artKey = ""; // браузер часто присылает обложку позже названия
        QueueRefresh();
    });

    private void OnPlayback(Session s, PlaybackInfoChangedEventArgs e) => QueueRefresh();

    /// <summary>Без этой подписки Windows отдаёт устаревшую позицию после перемотки.</summary>
    private void OnTimeline(Session s, TimelinePropertiesChangedEventArgs e) =>
        dispatcher.BeginInvoke(() => TimelineChanged?.Invoke());

    /// <summary>Плееры шлют события пачками, поэтому обновления объединяются.</summary>
    public void QueueRefresh() => dispatcher.BeginInvoke(async () =>
    {
        _refreshQueued = true;
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            while (_refreshQueued)
            {
                _refreshQueued = false;
                if (_reloadSessions)
                {
                    _reloadSessions = false;
                    ReloadSessions();
                }
                await RefreshAsync();
            }
        }
        catch (Exception e) when (e is COMException or IOException or NotSupportedException or FileFormatException)
        {
            // Плеер закрылся во время чтения: перечитываем список чуть позже. Между треками карточка остаётся.
            _sessions = [.. _sessions.Where(s => s != _active)];
            if (!IsWaiting()) Clear();
            _ = RetryAsync();
        }
        finally
        {
            _refreshing = false;
        }
    });

    private async Task RetryAsync()
    {
        await Task.Delay(1000);
        QueueReload();
    }

    private Session? Own => _active is null ? null : _sessions.FirstOrDefault(s => s.SourceAppUserModelId == _active.SourceAppUserModelId);

    private static bool IsPlaying(Session session)
    {
        try { return session.GetPlaybackInfo().PlaybackStatus == Status.Playing; }
        catch (COMException) { return false; } // плеер только что закрылся
    }

    /// <summary>
    /// Плеер замолчал или пропал: скорее всего, меняется трек, и уходить к другому источнику рано.
    /// К играющему уходим через <see cref="TrackGap"/>, к стоящему на паузе только если прежний плеер не вернулся.
    /// </summary>
    private bool IsWaiting()
    {
        if (_active is null) return false;
        var own = Own;
        if (own is not null && (!_wasPlaying || IsPlaying(own)))
        {
            _silentSince = null;
            return false;
        }
        bool switched = _pinnedId is not null && _pinnedId != _active.SourceAppUserModelId && _sessions.Any(s => s.SourceAppUserModelId == _pinnedId);
        if (!switched)
        {
            if (_silentSince is null)
            {
                _silentSince = DateTimeOffset.Now;
                _ = RecheckAsync(TrackGap);
                _ = RecheckAsync(GoneGap);
            }
            var silent = DateTimeOffset.Now - _silentSince;
            if (_wasPlaying && silent < TrackGap) return true;
            if (own is null && silent < GoneGap && _sessions.Count > 0 && !_sessions.Any(IsPlaying)) return true;
        }
        (_wasPlaying, _silentSince) = (false, null);
        return false;
    }

    private async Task RecheckAsync(TimeSpan gap)
    {
        await Task.Delay(gap + TimeSpan.FromMilliseconds(100));
        QueueRefresh();
    }

    /// <summary>Плеера долго нет: название остаётся, но он больше не играет, и нажимать нечего.</summary>
    private void ShowGone()
    {
        if (Current is not { IsPlaying: true } || DateTimeOffset.Now - _silentSince < TrackGap) return;
        Current = Current with { IsPlaying = false, CanToggle = false, CanPrevious = false, CanNext = false, CanSeek = false, SourceCount = _sessions.Count + 1 };
        Changed?.Invoke();
    }

    private void Clear()
    {
        _active = null;
        (_wasPlaying, _silentSince) = (false, null);
        Current = null;
        _seek = null;
        _artKey = "";
        SetArt(null);
        Changed?.Invoke();
    }

    private async Task RefreshAsync()
    {
        bool waiting = IsWaiting();
        if (waiting && Own is null)
        {
            ShowGone();
            return;
        }
        if (!waiting && _sessions.All(s => s.SourceAppUserModelId != _pinnedId)) _pinnedId = null;
        var picked = waiting ? Own : PickSession();
        if (picked?.SourceAppUserModelId != _active?.SourceAppUserModelId) (_wasPlaying, _silentSince) = (false, null);
        _active = picked;
        if (_active is not { } session)
        {
            Clear();
            return;
        }

        var media = await session.TryGetMediaPropertiesAsync();
        var info = session.GetPlaybackInfo();
        var can = info.Controls;
        if (waiting && string.IsNullOrWhiteSpace(media.Title)) return;
        string title = string.IsNullOrWhiteSpace(media.Title) ? "Без названия" : media.Title;
        if (info.PlaybackStatus == Status.Playing) _wasPlaying = true;
        // Паузу показываем сразу, а промежуточные состояния при смене трека паузой не считаем.
        bool playing = info.PlaybackStatus == Status.Playing || waiting && info.PlaybackStatus != Status.Paused;

        Current = new Track(title, media.Artist ?? "", DescribeSource(session.SourceAppUserModelId, title), playing,
            playing ? can.IsPauseEnabled || can.IsPlayPauseToggleEnabled : can.IsPlayEnabled || can.IsPlayPauseToggleEnabled,
            can.IsPreviousEnabled, can.IsNextEnabled, can.IsPlaybackPositionEnabled, _sessions.Count, IsBrowser(session.SourceAppUserModelId));

        string key = $"{session.SourceAppUserModelId}|{title}|{media.Artist}";
        if (key != _artKey)
        {
            _artKey = key;
            _seek = null;
            SetArt(media.Thumbnail is { } thumbnail ? await LoadArtAsync(thumbnail) : null);
        }
        Changed?.Invoke();
    }

    private Session? PickSession()
    {
        if (_pinnedId is not null && _sessions.FirstOrDefault(s => s.SourceAppUserModelId == _pinnedId) is { } pinned) return pinned;
        // Если всё на паузе, остаёмся на прежнем источнике: «пуск» должен продолжить то, что остановили.
        string? preferred = _active?.SourceAppUserModelId ?? _manager!.GetCurrentSession()?.SourceAppUserModelId;
        // Играют двое: остаёмся на том, что уже показан, а не на первом в списке, порядок которого меняет Windows.
        if (Own is { } own && IsPlaying(own)) return own;
        return _sessions.FirstOrDefault(IsPlaying)
            ?? _sessions.FirstOrDefault(s => s.SourceAppUserModelId == preferred)
            ?? _sessions.FirstOrDefault();
    }

    public bool IsLastSource => _sessions.Count < 2 || _sessions[^1].SourceAppUserModelId == _active?.SourceAppUserModelId;

    public void NextSource()
    {
        if (_sessions.Count < (Own is null ? 1 : 2)) return;
        int index = _sessions.ToList().FindIndex(s => s.SourceAppUserModelId == _active?.SourceAppUserModelId);
        _pinnedId = _sessions[(index + 1) % _sessions.Count].SourceAppUserModelId;
        QueueRefresh();
    }

    public Task ToggleAsync() => Send(s =>
    {
        // Общий переключатель поддерживают не все плееры, поэтому сначала точные команды.
        var info = s.GetPlaybackInfo();
        bool playing = info.PlaybackStatus == Status.Playing;
        if (playing && info.Controls.IsPauseEnabled) return s.TryPauseAsync().AsTask();
        if (!playing && info.Controls.IsPlayEnabled) return s.TryPlayAsync().AsTask();
        return s.TryTogglePlayPauseAsync().AsTask();
    });
    public Task NextAsync() => Send(s => s.TrySkipNextAsync().AsTask());
    public Task PreviousAsync() => Send(s => s.TrySkipPreviousAsync().AsTask());

    public Task SeekAsync(double fraction) => Send(async s =>
    {
        var t = s.GetTimelineProperties();
        var target = t.StartTime + (t.EndTime - t.StartTime) * Math.Clamp(fraction, 0, 1);
        bool accepted = await s.TryChangePlaybackPositionAsync(target.Ticks);
        if (accepted) _seek = (s, target, DateTimeOffset.Now, t.LastUpdatedTime);
        return accepted;
    });

    private async Task Send(Func<Session, Task<bool>> command)
    {
        if (_active is null) return;
        try { await command(_active); }
        catch (COMException e) { Settings.Log(e); }
        QueueRefresh();
    }

    /// <summary>Текущая позиция. Плеер сообщает её редко, между сообщениями она досчитывается.</summary>
    public (TimeSpan Position, TimeSpan Length)? GetTimeline()
    {
        if (_active is null || Current is null) return null;
        try
        {
            var t = _active.GetTimelineProperties();
            var length = t.EndTime - t.StartTime;
            if (length <= TimeSpan.Zero) return null;
            var (reported, at) = (t.Position, t.LastUpdatedTime);
            if (_seek is { } seek && seek.Session == _active && seek.Reported == t.LastUpdatedTime)
                (reported, at) = (seek.Position, seek.At);
            var position = reported - t.StartTime;
            if (Current.IsPlaying && at.Year > 2000)
                position += (DateTimeOffset.Now - at) * (_active.GetPlaybackInfo().PlaybackRate ?? 1);
            return (TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, length.Ticks)), length);
        }
        catch (COMException)
        {
            return null; // плеер только что закрылся
        }
    }

    private static bool IsBrowser(string appId) =>
        Browsers.Any(b => appId.Contains(b.Id, StringComparison.OrdinalIgnoreCase))
        || appId.Contains("yandex", StringComparison.OrdinalIgnoreCase) && !appId.Contains("music", StringComparison.OrdinalIgnoreCase);

    private string DescribeSource(string appId, string title)
    {
        if (appId.Contains("spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (appId.Contains("yandex", StringComparison.OrdinalIgnoreCase))
            return appId.Contains("music", StringComparison.OrdinalIgnoreCase) ? "Яндекс Музыка" : WithSite("Яндекс Браузер", title);
        foreach (var (id, name) in Browsers)
            if (appId.Contains(id, StringComparison.OrdinalIgnoreCase)) return WithSite(name, title);

        string shortName = appId.Split('!')[0].Split('\\')[^1].Split('_')[0];
        return shortName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? shortName[..^4] : shortName;
    }

    /// <summary>Сайт виден только в заголовке окна, пока вкладка активна, поэтому находка запоминается для трека.</summary>
    private string WithSite(string browser, string title)
    {
        string key = browser + title;
        if (_siteKey != key) (_siteKey, _site) = (key, "");
        if (_site == "") _site = FindSite(title);
        return _site == "" ? browser : $"{_site} · {browser}";
    }

    private static string FindSite(string title)
    {
        string found = "";
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var text = new StringBuilder(512);
            GetWindowText(hwnd, text, text.Capacity);
            string caption = text.ToString();
            if (!caption.Contains(title, StringComparison.OrdinalIgnoreCase)) return true;
            string rest = caption.Replace(title, "", StringComparison.OrdinalIgnoreCase);
            foreach (string site in (string[])["YouTube Music", "YouTube", "SoundCloud", "Twitch", "VK", "Rutube"])
            {
                if (!rest.Contains(site, StringComparison.OrdinalIgnoreCase)) continue;
                found = site;
                return false;
            }
            return true;
        }, 0);
        return found;
    }

    private static async Task<BitmapSource?> LoadArtAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        using var source = await reference.OpenReadAsync();
        using var memory = new MemoryStream();
        await source.AsStreamForRead().CopyToAsync(memory);
        if (memory.Length == 0) return null;
        memory.Position = 0;
        return DecodeArt(memory);
    }

    public static BitmapSource DecodeArt(Stream data)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelHeight = 144;
        image.StreamSource = data;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void SetArt(BitmapSource? art) => Art = art;

    private delegate bool EnumWindowsProc(nint hwnd, nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
}
