using System.Windows.Media;

namespace GlassIsland;

/// <summary>Строка раскрывающегося списка: плейлист, устройство, вкладка.</summary>
public sealed record ListEntry(string Text, string Detail, Func<Task>? Action);

/// <summary>
/// Сводит три источника в одну карточку: медиаслой Windows (что играет на этом компьютере),
/// Spotify (что играет на любом устройстве) и расширение (какая именно вкладка).
/// </summary>
public sealed class PlayerHub
{
    private enum Choice { Auto, Local, Spotify }

    private static readonly double[] Rates = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];

    private readonly MediaService _local;
    private Choice _choice;
    private string _lastLocalTitle = "";
    private bool _isRemote;

    public SpotifyClient Spotify { get; }
    public BrowserBridge Browser { get; }

    public Track? Current { get; private set; }
    /// <summary>Вкладка, из которой идёт текущий трек.</summary>
    public BrowserTab? Tab { get; private set; }
    /// <summary>Видео YouTube, которое можно открыть поверх окон или уже открыто.</summary>
    public BrowserTab? Video
    {
        get
        {
            var videos = Browser.Tabs.Select(t => t.Tab).Where(t => t.YouTube is { CanPip: not false }).ToList();
            return videos.Find(t => t.YouTube!.Pip) ?? videos.Find(t => t.Id == Tab?.Id) ?? videos.Find(t => t.YouTube!.Playing);
        }
    }
    /// <summary>Видео YouTube, которым управляют перемотка и скорость.</summary>
    public BrowserTab? Controlled => Tab?.YouTube is not null ? Tab : Video;
    /// <summary>Текущий трек известен Spotify, значит, доступны лайк, плейлисты и очередь.</summary>
    public bool IsSpotify { get; private set; }

    /// <summary>Музыка играет не на этом компьютере.</summary>
    public bool IsRemote => _isRemote;
    public ImageSource? Art => _isRemote ? Spotify.Art : _local.Art;
    /// <summary>null, если лайк недоступен.</summary>
    public bool? Liked => IsSpotify ? Spotify.Liked : Tab?.YouTube is { CanLike: true } video ? video.Liked : null;
    public IReadOnlyList<BrowserTab> AudibleTabs => [.. Browser.Tabs.Select(t => t.Tab).Where(t => t.Audible)];

    public event Action? Changed;
    public event Action? TimelineChanged;
    public event Action<string>? Notice;

    public PlayerHub(MediaService local, SpotifyClient spotify, BrowserBridge browser)
    {
        (_local, Spotify, Browser) = (local, spotify, browser);
        _local.Changed += OnLocalChanged;
        _local.TimelineChanged += () => TimelineChanged?.Invoke();
        Spotify.Changed += Merge;
        Spotify.Notice += text => Notice?.Invoke(text);
        Browser.Changed += Merge;
    }

    public Task StartAsync()
    {
        Browser.Start();
        return _local.StartAsync();
    }

    public void QueueRefresh() => _local.QueueRefresh();
    public void Tick(bool open, bool hidden) => Spotify.Tick(open, hidden);

    private void OnLocalChanged()
    {
        string title = _local.Current?.Title ?? "";
        if (title != _lastLocalTitle)
        {
            _lastLocalTitle = title;
            Spotify.PollSoon(); // возможно, трек сменился именно в Spotify
        }
        Merge();
    }

    private void Merge()
    {
        var local = _local.Current;
        var remote = Spotify.Track;
        bool same = local is not null && remote is not null && SameTrack(local, remote);
        if (remote is null || same || local is null) _choice = Choice.Auto;

        if (remote is null || same) _isRemote = false;
        else if (local is null || _choice == Choice.Spotify) _isRemote = true;
        else if (_choice == Choice.Local || local.IsPlaying) _isRemote = false;
        else if (remote.IsPlaying) _isRemote = true;
        // Иначе всё на паузе: остаёмся на прежнем источнике, чтобы «пуск» продолжил то, что остановили.
        IsSpotify = _isRemote || same;
        int sources = (local?.SourceCount ?? 0) + (remote is not null && !same ? 1 : 0);

        if (_isRemote)
        {
            Tab = null;
            Current = new Track(remote!.Title, remote.Artist, remote.Device == "" ? "Spotify" : $"Spotify · {remote.Device}", remote.IsPlaying,
                remote.CanToggle, remote.CanPrevious, remote.CanNext, remote.CanSeek, sources);
        }
        else
        {
            var match = local is { IsBrowser: true } ? FindTab(local) : null;
            Tab = match?.Tab;
            Current = local is null ? null : local with
            {
                SourceCount = sources,
                Source = match is { } m ? $"{m.Tab.Site} · {m.Browser}" : local.Source,
            };
        }
        Changed?.Invoke();
    }

    private static bool SameTrack(Track local, SpotifyTrack remote)
    {
        static string First(string artists) => artists.Split(',')[0].Trim();
        return string.Equals(local.Title, remote.Title, StringComparison.OrdinalIgnoreCase)
            && (local.Artist == "" || remote.Artist == ""
                || remote.Artist.Contains(First(local.Artist), StringComparison.OrdinalIgnoreCase)
                || local.Artist.Contains(First(remote.Artist), StringComparison.OrdinalIgnoreCase));
    }

    private (BrowserTab Tab, string Browser)? FindTab(Track track)
    {
        var tabs = Browser.Tabs.ToList();
        // Сначала точное название, затем заголовок вкладки, затем единственная вкладка со звуком.
        var found = tabs.Where(t => t.Tab.YouTube?.Title == track.Title).OrderByDescending(t => t.Tab.YouTube!.Playing).ToList();
        if (found.Count == 0) found = [.. tabs.Where(t => t.Tab.Title.Contains(track.Title, StringComparison.OrdinalIgnoreCase))];
        if (found.Count == 0 && track.IsPlaying && tabs.Count(t => t.Tab.Audible) == 1) found = [tabs.First(t => t.Tab.Audible)];
        return found.Count > 0 ? found[0] : null;
    }

    public void NextSource()
    {
        if (_isRemote)
        {
            _choice = Choice.Local;
            Merge();
            return;
        }
        bool toSpotify = Spotify.Track is not null && !IsSpotify && _local.IsLastSource;
        _choice = toSpotify ? Choice.Spotify : Choice.Local;
        _local.NextSource(); // при переходе к Spotify возвращает круг к первому источнику
        if (toSpotify) Merge();
    }

    public Task ToggleAsync() => _isRemote ? Spotify.ToggleAsync() : _local.ToggleAsync();
    public Task NextAsync() => _isRemote ? Spotify.NextAsync() : _local.NextAsync();
    public Task PreviousAsync() => _isRemote ? Spotify.PreviousAsync() : _local.PreviousAsync();
    public Task SeekAsync(double fraction) => _isRemote ? Spotify.SeekAsync(fraction) : _local.SeekAsync(fraction);
    public Task ToggleLikeAsync() => IsSpotify ? Spotify.ToggleLikeAsync() : Tab is { } tab ? Browser.LikeAsync(tab) : Task.CompletedTask;

    public Task SeekVideoAsync(double seconds) => Controlled is { } tab ? Browser.SeekAsync(tab, seconds) : Task.CompletedTask;
    public Task NextVideoAsync() => Controlled is { } tab ? Browser.NextAsync(tab) : Task.CompletedTask;

    /// <param name="step">+1 быстрее, −1 медленнее.</param>
    public Task ChangeRateAsync(int step)
    {
        if (Controlled is not { YouTube.Rate: { } rate } tab) return Task.CompletedTask;
        int index = Array.FindIndex(Rates, r => r >= rate - 0.01);
        return Browser.SetRateAsync(tab, Rates[Math.Clamp((index < 0 ? Rates.Length - 1 : index) + step, 0, Rates.Length - 1)]);
    }

    public async Task TogglePipAsync()
    {
        if (Video is { } tab && await Browser.TogglePipAsync(tab) is { } error) Notice?.Invoke(error);
    }

    public (TimeSpan Position, TimeSpan Length)? GetTimeline() =>
        !_isRemote ? _local.GetTimeline()
        : Spotify.Track is { } t && t.Length > TimeSpan.Zero ? (SpotifyClient.Position(t), t.Length)
        : null;
}
