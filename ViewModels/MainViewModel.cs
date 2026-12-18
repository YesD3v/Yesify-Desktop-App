// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    internal const string SettingsFile = "settings.json";

    private readonly Settings _settings = Storage.Load<Settings>(SettingsFile);
    private readonly SpotifyEmbedService _spotify = new();
    private readonly MusicLinks _links = new();
    private readonly CoverService _covers = new();
    private readonly LikedService _liked = new();
    private readonly YouTubeService _youtube;
    private readonly LyricsService _lyrics = new();
    private readonly AudioPlayer _player = new();
    private readonly DispatcherTimer _timer;

    // Playback queue: the collection playback started from, plus an optional shuffled order.
    private List<Track> _context = [];
    private List<int> _order = [];
    private int _orderPos = -1;
    private readonly List<Track> _upNext = [];
    private int _failures;

    private bool _viewIsLiked;
    private CancellationTokenSource? _viewCts;
    private CancellationTokenSource? _playCts;
    private CancellationTokenSource? _lyricsCts;

    public MainViewModel()
    {
        // Before the audio service starts: it trims the cache to this limit as it starts.
        YouTubeService.MaxCacheBytes = Math.Max(0, _settings.CacheLimitMb) * 1024 * 1024;
        _youtube = new YouTubeService();
        StartOffline();
        _player.Volume = (float)_settings.Volume;
        _volume = _settings.Volume;
        _showLyrics = _settings.ShowLyrics;
        _showQueue = _settings.ShowQueue && !_settings.ShowLyrics;
        _player.TrackEnded += (_, _) => OnTrackEnded();
        _player.PlaybackFailed += (_, ex) => _ = SkipBrokenTrackAsync(ex);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Tick(); // started by SetUiVisible

        Tracks.CollectionChanged += (_, e) => { OnPropertyChanged(nameof(HasTracks)); OnPropertyChanged(nameof(ViewIsEmptyPlaylist)); RefreshViewMeta(); MarkDownloaded(e.NewItems); if (OfflineMode) MarkAway(e.NewItems ?? Tracks); OnTracksChanged(e); };
        ApplySound();
        StartOutputs();
        ApplyCoverStyle();
        LoadThemes();
        LoadRecentSearches();
        LoadMissing();
        _libraryListMode = _settings.LibraryList;
        if (!_settings.PlaylistsDeduped)
        {
            _library.RemoveDoubles(); // once: songs older versions added to a playlist twice
            _settings.PlaylistsDeduped = true;
            SaveSettings();
        }
        RefreshSidebar();
        RestoreSession();
        RefreshQueue(); // the queue panel may be open from last time: fill it with the restored session
        LoadHome();
        StartLocalMusic();
        _youtube.PickedVideo = t => _songPrefs.Of(t)?.Video;
        _ = WatchReleasesAsync();
        _downloadPulse.Tick += (_, _) => ShowDownloading();
    }

    // ================================================================ bindable state

    public ObservableCollection<PlaylistInfo> Playlists { get; } = [];
    public BulkObservableCollection<Track> Tracks { get; } = new();
    public bool HasTracks => Tracks.Count > 0;
    public bool HasPlaylists => Playlists.Count > 0;
    public ObservableCollection<LyricLine> Lyrics { get; } = [];

    [ObservableProperty] private string _viewTitle = "";
    [ObservableProperty] private string _viewSubtitle = "";
    [ObservableProperty] private string? _viewImageUrl;
    [ObservableProperty] private bool _viewIsLikedHeader;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isLoading;

    [ObservableProperty] private PlaylistInfo? _selectedPlaylist;
    [ObservableProperty] private PlaylistInfo? _currentCollection;

    [ObservableProperty] private Track? _currentTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _isResolving;
    [ObservableProperty] private double _positionSeconds;
    [ObservableProperty] private double _durationSeconds = 1;
    [ObservableProperty] private string _positionText = "0:00";
    [ObservableProperty] private string _durationText = "0:00";
    [ObservableProperty] private double _volume;
    [ObservableProperty] private bool _shuffle;
    [ObservableProperty] private RepeatMode _repeat;
    [ObservableProperty] private bool _showLyrics;
    [ObservableProperty] private int _currentLyricIndex = -1;
    [ObservableProperty] private LyricLine? _currentLyric;
    [ObservableProperty] private bool _isLyricsLoading;

    /// <summary>The playing song has no lyrics (or nothing is playing): the lyrics button rests, and cinema centers the cover.</summary>
    [ObservableProperty] private bool _noLyrics = true;

    // The song (and audio length) the shown lyrics were fetched for, so they aren't fetched twice.
    private Track? _lyricsTrack;
    private TimeSpan _lyricsDuration;

    /// <summary>For the tray menu; reads the player directly since UI state isn't updated while hidden.</summary>
    public bool IsAudioPlaying => _player.IsPlaying;

    /// <summary>
    /// The UI-refresh timer only runs while a window shows it, so with the window closed nothing ticks
    /// besides the audio itself.
    /// </summary>
    public void SetUiVisible(bool visible)
    {
        if (visible)
        {
            Tick();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    // ================================================================ right panel (lyrics / queue)

    [ObservableProperty] private bool _showQueue;

    public bool IsRightPanelOpen => ShowLyrics || ShowQueue;

    /// <summary>Width of the lyrics/queue panel; the view resizes it and saves it here.</summary>
    public double RightPanelWidth
    {
        get => _settings.RightPanelWidth;
        set
        {
            _settings.RightPanelWidth = value;
            SaveSettings();
        }
    }

    // The two panels share one slot: opening one closes the other.
    partial void OnShowLyricsChanged(bool value)
    {
        if (value) ShowQueue = false;
        _settings.ShowLyrics = value;
        SaveSettings();
        OnPropertyChanged(nameof(IsRightPanelOpen));
    }

    partial void OnShowQueueChanged(bool value)
    {
        if (value)
        {
            ShowLyrics = false;
            RefreshQueue();
        }
        _settings.ShowQueue = value;
        SaveSettings();
        OnPropertyChanged(nameof(IsRightPanelOpen));
    }

    [RelayCommand]
    private void ToggleLyrics() => ShowLyrics = !ShowLyrics;

    [RelayCommand]
    private void ToggleQueue() => ShowQueue = !ShowQueue;

    // ================================================================ queue

    private readonly List<Track> _history = [];

    /// <summary>Queued songs first, then what's coming up in the playlist.</summary>
    public ObservableCollection<QueueItem> UpNextView { get; } = [];

    /// <summary>
    /// Oldest first: the last song played sits right above Now playing, so scrolling up from it goes back in time.
    /// </summary>
    public ObservableCollection<QueueItem> HistoryView { get; } = [];

    /// <summary>Up next lists this many songs to begin with, and some more each time its end comes into sight.</summary>
    private const int QueuePageSize = 50, QueueStep = 25;
    private int _queueShown = QueuePageSize;

    /// <summary>True when Up next has more songs than are currently shown.</summary>
    public bool HasMoreUpNext { get; private set; }

    // ---------------------------------------------------------------- saved session

    private const string SessionFile = "session.json";
    private DispatcherTimer? _sessionTimer;
    private Track? _resumeTrack;
    private TimeSpan _resumeAt;

    /// <summary>Saves the session shortly after a change (changes often come in bursts).</summary>
    private void ScheduleSessionSave()
    {
        _sessionTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
            (_, _) => { _sessionTimer!.Stop(); SaveSession(); }, Dispatcher.CurrentDispatcher);
        _sessionTimer.Stop();
        _sessionTimer.Start();
    }

    private void SaveSession()
    {
        var state = new SessionState
        {
            // Copies: the file is written on a background thread while these lists keep changing.
            Context = _context.ToList(),
            Order = _order.ToList(),
            OrderPos = _orderPos,
            UpNext = _upNext.ToList(),
            History = _history.ToList(),
            Current = CurrentTrack,
            PositionSeconds = _player.HasTrack ? _player.Position.TotalSeconds : _resumeAt.TotalSeconds,
            Shuffle = Shuffle,
            SmartShuffle = SmartShuffle,
            Picks = _context.Select((t, i) => _smartPicks.Contains(t) ? i : -1).Where(i => i >= 0).ToList(),
            Repeat = Repeat,
        };
        Storage.SaveInBackground(SessionFile, state);
    }

    /// <summary>Puts the last session back (paused); play continues from the saved position.</summary>
    private void RestoreSession()
    {
        var s = Storage.Load<SessionState>(SessionFile);
        if (s.Current == null) return;

        _context = s.Context;
        var valid = s.Order.Count == _context.Count && s.Order.All(i => i >= 0 && i < _context.Count);
        _order = valid ? s.Order : Enumerable.Range(0, _context.Count).ToList();
        _orderPos = Math.Clamp(s.OrderPos, -1, _order.Count - 1);
        _upNext.AddRange(s.UpNext);
        _history.AddRange(s.History);
        Shuffle = s.Shuffle;
        Repeat = s.Repeat;
        foreach (var i in s.Picks)
            if (i >= 0 && i < _context.Count && _smartPicks.Add(_context[i])) _context[i].IsSmartPick = true;
        SmartShuffle = s.Shuffle && s.SmartShuffle && _settings.Taste.SmartShuffle;
        if (!SmartShuffle && _smartPicks.Count > 0) DropSmartPicks(); // switched off since

        foreach (var t in _context.Concat(_upNext).Concat(_history).Append(s.Current))
        {
            t.IsLiked = _liked.Contains(t);
            if (t.SpotifyId != null) t.YouTubeId = null; // re-matched (and cached) when played
        }
        CurrentTrack = s.Current;
        _resumeTrack = s.Current;
        _resumeAt = TimeSpan.FromSeconds(Math.Max(0, s.PositionSeconds));
        DurationSeconds = Math.Max(1, s.Current.Duration.TotalSeconds);
        DurationText = s.Current.DurationText;
        PositionSeconds = _resumeAt.TotalSeconds;
        PositionText = Track.Format(_resumeAt);
        // Lyrics right away, so they're there (on the right line) before play is pressed. Fetched for the
        // song's listed length; play checks it against the real audio and refetches only if it differs.
        _ = LoadLyricsAsync(s.Current, s.Current.Duration);
    }

    private void RefreshQueue()
    {
        ScheduleSessionSave();
        // Kept up to date even while the Lyrics tab is showing (only what changed is touched, see Sync), so
        // switching to the queue shows it at once instead of building every row then. Cinema covers it: it
        // catches up when cinema closes.
        if (IsCinema) return;

        var cap = _queueShown;
        var total = _upNext.Count + Math.Max(0, _order.Count - _orderPos - 1);

        var upNext = new List<QueueItem>();
        for (var i = 0; i < _upNext.Count && upNext.Count < cap; i++)
            upNext.Add(new QueueItem(_upNext[i], QueueSource.Queued, i));
        for (var p = _orderPos + 1; p < _order.Count && upNext.Count < cap; p++)
            upNext.Add(new QueueItem(_context[_order[p]], QueueSource.Context, p));
        if (OfflineMode) MarkAway(upNext.Select(q => q.Track).ToList());
        Sync(UpNextView, upNext);

        HasMoreUpNext = total > UpNextView.Count;
        OnPropertyChanged(nameof(HasMoreUpNext));

        // (_history is newest first. A played song is its own key, so its row stays put while others come and go.)
        var played = new List<QueueItem>(_history.Count);
        for (var i = _history.Count - 1; i >= 0; i--) played.Add(new QueueItem(_history[i], QueueSource.History, 0));
        Sync(HistoryView, played);
    }

    /// <summary>
    /// Makes <paramref name="shown"/> match <paramref name="wanted"/> by moving, adding and removing only what
    /// differs, so rows that stay keep their built row (and its cover) instead of the whole list being rebuilt.
    /// </summary>
    private static void Sync<T>(ObservableCollection<T> shown, IReadOnlyList<T> wanted)
    {
        var comparer = EqualityComparer<T>.Default;
        if (shown.Count > 0)
        {
            var keep = new HashSet<T>(wanted);
            // Nothing in common (another playlist): starting over is cheaper than shuffling row by row.
            if (!shown.Any(keep.Contains)) shown.Clear();
            // What's gone goes first, so the rest lines up again instead of being moved over one by one.
            else
                for (var i = shown.Count - 1; i >= 0; i--)
                    if (!keep.Contains(shown[i])) shown.RemoveAt(i);
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && comparer.Equals(shown[i], wanted[i])) continue;
            var at = -1;
            for (var j = i + 1; j < shown.Count; j++)
                if (comparer.Equals(shown[j], wanted[i]))
                {
                    at = j;
                    break;
                }
            if (at >= 0) shown.Move(at, i);
            else shown.Insert(i, wanted[i]);
        }
        while (shown.Count > wanted.Count) shown.RemoveAt(shown.Count - 1);
    }

    /// <summary>The end of the list is in sight: it goes on.</summary>
    public void ShowMoreQueue()
    {
        if (!HasMoreUpNext) return;
        _queueShown = UpNextView.Count + QueueStep;
        RefreshQueue();
    }

    [RelayCommand]
    private void PlayNext(Track? track)
    {
        if (track == null) return;
        _upNext.Insert(0, track);
        Tell(L.F($"“{track.Title}” plays next"));
        if (CurrentTrack == null) _ = PlayNextAsync(manual: true);
        RefreshQueue();
    }

    [RelayCommand]
    private void PlayQueueItem(QueueItem? item)
    {
        if (item == null) return;
        switch (item.Source)
        {
            case QueueSource.Queued when item.Index < _upNext.Count:
                _upNext.RemoveAt(item.Index);
                break;
            case QueueSource.Context when item.Index < _order.Count:
                _orderPos = item.Index; // skip ahead in the playlist
                break;
        }
        _ = PlayTrackAsync(item.Track);
    }

    /// <summary>
    /// Moves an Up next row from one position to another. Everything up to the last song you queued
    /// becomes your queue (in the new order); playlist songs after that keep playing from the playlist,
    /// in the new order.
    /// </summary>
    public void MoveQueueItem(int from, int to)
    {
        var shown = UpNextView.ToList();
        if (from < 0 || from >= shown.Count || to < 0 || to >= shown.Count || from == to) return;
        var moved = shown[from];
        shown.RemoveAt(from);
        shown.Insert(to, moved);

        var lastQueued = shown.FindLastIndex(x => x.Source == QueueSource.Queued);
        var queuedPart = shown.Take(lastQueued + 1).ToList();
        var playlistPart = shown.Skip(lastQueued + 1).Where(x => x.Source == QueueSource.Context).Select(x => _order[x.Index]).ToList();

        // Rebuild the play order: what's already played, the shown playlist songs in their new order,
        // then the rest of the playlist past the shown window. Songs pulled into the queue leave the order.
        var shownPositions = UpNextView.Where(x => x.Source == QueueSource.Context).Select(x => x.Index).ToList();
        var lastShownPos = shownPositions.Count > 0 ? shownPositions.Max() : _orderPos;
        _order = _order.Take(_orderPos + 1).Concat(playlistPart).Concat(_order.Skip(lastShownPos + 1)).ToList();

        _upNext.Clear();
        _upNext.AddRange(queuedPart.Select(x => x.Track));
        RefreshQueue();
        _youtube.Prefetch(PeekNext());
    }

    /// <summary>
    /// Takes a song out of what's coming: one you queued, or one of the playlist's (it stays in the playlist and is
    /// just skipped this time). It can be put back for a while, at the same place.
    /// </summary>
    [RelayCommand]
    private void RemoveQueueItem(QueueItem? item)
    {
        var context = _context;
        Func<bool> putBack;
        switch (item)
        {
            case { Source: QueueSource.Queued } when item.Index < _upNext.Count && ReferenceEquals(_upNext[item.Index], item.Track):
            {
                var at = item.Index;
                _upNext.RemoveAt(at);
                putBack = () =>
                {
                    _upNext.Insert(Math.Min(at, _upNext.Count), item.Track);
                    return true;
                };
                break;
            }
            case { Source: QueueSource.Context } when item.Index > _orderPos && item.Index < _order.Count:
            {
                var at = item.Index;
                var song = _order[at];
                _order.RemoveAt(at);
                putBack = () =>
                {
                    if (!ReferenceEquals(context, _context)) return false; // another playlist plays by now
                    _order.Insert(Math.Clamp(at, _orderPos + 1, _order.Count), song);
                    return true;
                };
                break;
            }
            default:
                return;
        }
        RefreshQueue();
        _youtube.Prefetch(PeekNext());
        Offer(L.F($"“{item.Track.Title}” is out of the queue. Undo?"), () =>
        {
            // (Not once it has started playing some other way.)
            if (ReferenceEquals(CurrentTrack, item.Track) || !putBack()) return;
            RefreshQueue();
            _youtube.Prefetch(PeekNext());
        }, L.T("Click to put it back"));
    }

    // ================================================================ import (in Settings)

    [ObservableProperty] private string _importText = "";
    [ObservableProperty] private string _importHint = L.T(ImportHelp);
    [ObservableProperty] private string? _importService; // the app the pasted link is from, lit up under the box
    [ObservableProperty] private bool _canImport;
    [ObservableProperty] private bool _isImportBusy;
    private bool _saveNextCollection;
    private bool _importing; // an import is running: its pill counts the songs

    private const string ImportHelp = "Playlists and albums are added to your library. Songs play right away.";

    partial void OnImportTextChanged(string value)
    {
        var text = value.Trim();
        var link = text.Length > 0 ? MusicLinks.Parse(text) : null;
        ImportService = link?.ServiceName;
        CanImport = link != null && !IsImportBusy;
        ImportHint = text.Length == 0 ? L.T(ImportHelp)
            : link == null ? L.T("That isn’t a link Yesify can open. Copy the share link of a playlist, album or song.")
            : link switch
            {
                { Kind: "short" } => L.F($"A {link.ServiceName} share link. Import opens what it points to."),
                { Kind: "song" } => L.F($"{link.Description}. It plays right away."),
                { Service: MusicService.SoundCloud } => L.T("SoundCloud playlist. SoundCloud only shows visitors its first few songs, so those come in."),
                { Service: MusicService.AppleMusic, Kind: "playlist" } => L.T("Apple Music playlist. Apple shows visitors its first 50 songs, so up to 50 come in."),
                _ => L.F($"{link.Description}. It opens and is added to your library."),
            };
    }

    /// <summary>Opens the pasted link; playlists and albums are also saved to the library.</summary>
    [RelayCommand]
    private async Task ConfirmImportAsync()
    {
        if (IsImportBusy || MusicLinks.Parse(ImportText.Trim()) is not { } link) return;
        IsImportBusy = true;
        CanImport = false;
        Working(L.F($"Importing from {link.ServiceName}"));
        try
        {
            link = await _links.ExpandAsync(link, CancellationToken.None)
                   ?? throw new InvalidOperationException("that share link doesn’t lead to a playlist, album or song");
        }
        catch (Exception ex)
        {
            Fail(L.T("Couldn't open that link"), ex, "links");
            ImportHint = L.T("That link didn’t open. Check that the playlist is public, then try again.");
            IsImportBusy = false;
            CanImport = true;
            return;
        }
        ImportText = "";
        _saveNextCollection = _importing = link.Kind is "playlist" or "album";
        IsSettingsOpen = false; // what's coming in shows behind it
        try
        {
            await OpenLinkAsync(link);
            if (_importing && CurrentCollection is { } came)
            {
                WorkDone(L.F($"Added “{came.Name}” to your library"));
                if (ImportCheck && link.Service is not (MusicService.YouTube or MusicService.YouTubeMusic)) _ = CheckMatchesAsync(came.Name, Tracks.ToList(), quietly: true);
            }
            else WorkCancelled();
        }
        finally
        {
            _saveNextCollection = _importing = false;
            IsImportBusy = false;
            OnImportTextChanged(ImportText);
        }
    }

    /// <summary>Opens a playlist, album or song from any app Yesify reads; songs start playing.</summary>
    private async Task OpenLinkAsync(MusicLink link)
    {
        switch (link.Service, link.Kind)
        {
            case (MusicService.Spotify, "playlist" or "album"):
                await OpenSpotifyCollectionAsync(link.Kind, link.Id);
                return;
            case (MusicService.Spotify, _):
                await PlayOneAsync(async ct => (await _spotify.GetAsync("track", link.Id, ct)).Tracks[0]);
                return;
            case (MusicService.YouTube or MusicService.YouTubeMusic, "playlist"):
                if (PlaylistId.TryParse(link.Id) is { } yt) await OpenYouTubePlaylistAsync(yt);
                return;
            case (MusicService.YouTube or MusicService.YouTubeMusic, "album"):
                await OpenMusicAlbumAsync(link.Id);
                return;
            case (MusicService.YouTube or MusicService.YouTubeMusic, _):
                if (VideoId.TryParse(link.Id) is { } video) await PlayOneAsync(ct => _youtube.GetVideoAsync(video, ct));
                return;
            case (_, "playlist" or "album"):
                await OpenLinkCollectionAsync(link);
                return;
            default:
                await PlayOneAsync(ct => _links.GetSongAsync(link, ct));
                return;
        }
    }

    /// <summary>Shows one song on its own and plays it.</summary>
    private async Task PlayOneAsync(Func<CancellationToken, Task<Track>> get)
    {
        await LoadViewAsync(async ct =>
        {
            var t = await get(ct);
            return (t.Title, t.Artist, t.ImageUrl, new List<Track> { t });
        });
        if (Tracks.Count == 1) PlayFrom(Tracks[0]);
    }

    /// <summary>An Apple Music, SoundCloud or Deezer playlist or album.</summary>
    private Task OpenLinkCollectionAsync(MusicLink link)
    {
        Visit("link:" + link.Url, () => OpenLinkCollectionAsync(link));
        return LoadViewAsync(async ct =>
        {
            var c = await _links.GetCollectionAsync(link, ct);
            CurrentCollection = c.Info;
            var count = c.Note ?? $"{c.Tracks.Count} songs";
            return (c.Info.Name, $"{c.Info.Owner} · {count}", c.Info.ImageUrl, c.Tracks);
        });
    }

    // ================================================================ settings

    [ObservableProperty] private string _cacheSizeText = "";

    /// <summary>The cache sizes the Settings slider steps through, in MB (0 = keep nothing on disk).</summary>
    private static readonly long[] CacheSteps = [0, 100, 250, 500, 1024, 2048, 5120, 10240, 20480, 51200];

    private void UpdateCacheText()
    {
        var used = YouTubeService.CacheSize();
        CacheSizeText = YouTubeService.MaxCacheBytes <= 0
            ? used > 0 ? L.F($"{FormatSize(used)} on disk, cleared as songs change") : L.T("Nothing kept on disk: only the song playing and the next one, in memory")
            : L.F($"{FormatSize(used)} of {FormatSize(YouTubeService.MaxCacheBytes)} · keeps the songs you play most and the next one up");
    }

    public double CacheStepMax => CacheSteps.Length - 1;

    /// <summary>The Settings slider's position; it snaps to the nearest step.</summary>
    public double CacheStep
    {
        get
        {
            var i = Array.FindIndex(CacheSteps, s => s >= _settings.CacheLimitMb);
            return i < 0 ? CacheSteps.Length - 1 : i;
        }
        set
        {
            var mb = CacheSteps[(int)Math.Clamp(Math.Round(value), 0, CacheSteps.Length - 1)];
            if (mb != _settings.CacheLimitMb)
            {
                _settings.CacheLimitMb = mb;
                SaveSettings();
                YouTubeService.MaxCacheBytes = mb * 1024 * 1024;
                _youtube.ApplyCacheLimit();
                UpdateCacheText();
                OnPropertyChanged(nameof(CacheLimitText));
            }
            OnPropertyChanged(); // snap the knob
        }
    }

    public string CacheLimitText => _settings.CacheLimitMb <= 0 ? L.T("Off") : FormatSize(_settings.CacheLimitMb * 1024 * 1024);

    [RelayCommand]
    private void ClearAudioCache()
    {
        YouTubeService.ClearCache();
        UpdateCacheText();
        Tell(L.T("Song cache cleared"));
        _ = MeasureStorageAsync();
    }

    private static string FormatSize(long bytes) =>
        bytes is > 0 and < 1L << 20 ? L.T("<1 MB") :
        bytes >= 1L << 30 ? L.F($"{bytes / (double)(1L << 30):0.#} GB") : L.F($"{bytes / (double)(1L << 20):0} MB");

    // ================================================================ idle screen

    /// <summary>The choices on the idle slider, in seconds (0 = never), shortest first.</summary>
    private static readonly int[] IdleSteps = [30, 60, 120, 180, 300, 600, 900, 1800, 3600, 0];

    /// <summary>Seconds without any input before the idle screen shows; 0 = never.</summary>
    public int IdleSeconds => _settings.IdleSeconds;

    /// <summary>The idle slider's position (an index into <see cref="IdleSteps"/>).</summary>
    public double IdleStep
    {
        get
        {
            var i = Array.IndexOf(IdleSteps, _settings.IdleSeconds);
            return i >= 0 ? i : Array.IndexOf(IdleSteps, 180);
        }
        set
        {
            var seconds = IdleSteps[Math.Clamp((int)Math.Round(value), 0, IdleSteps.Length - 1)];
            if (seconds == _settings.IdleSeconds) return;
            _settings.IdleSeconds = seconds;
            SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IdleSeconds));
            OnPropertyChanged(nameof(IdleText));
        }
    }

    public double IdleStepMax => IdleSteps.Length - 1;

    public string IdleText => _settings.IdleSeconds switch
    {
        0 => L.T("Never"),
        < 60 => L.F($"{_settings.IdleSeconds} s"),
        < 3600 => L.F($"{_settings.IdleSeconds / 60} min"),
        _ => L.F($"{_settings.IdleSeconds / 3600} h"),
    };

    // ================================================================ appearance

    /// <summary>Discord Rich Presence: the song, artist, cover and progress on your Discord profile.</summary>
    public bool ShowOnDiscord
    {
        get => _settings.DiscordRpc;
        set
        {
            if (_settings.DiscordRpc == value) return;
            _settings.DiscordRpc = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>Discord status: the song's title and artist. Off, it only says "Listening to Yesify".</summary>
    public bool DiscordShowSong
    {
        get => _settings.DiscordShowSong;
        set
        {
            if (_settings.DiscordShowSong == value) return;
            _settings.DiscordShowSong = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>Discord status: the album cover (Yesify's icon otherwise). Only with the song shown.</summary>
    public bool DiscordShowCover
    {
        get => _settings.DiscordShowCover;
        set
        {
            if (_settings.DiscordShowCover == value) return;
            _settings.DiscordShowCover = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>Discord status: the progress bar (time into the song).</summary>
    public bool DiscordShowProgress
    {
        get => _settings.DiscordShowProgress;
        set
        {
            if (_settings.DiscordShowProgress == value) return;
            _settings.DiscordShowProgress = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>Discord status: the album's name under the artist.</summary>
    public bool DiscordShowAlbum { get => _settings.DiscordShowAlbum; set => Set(_settings.DiscordShowAlbum, value, v => _settings.DiscordShowAlbum = v); }

    /// <summary>Discord status: it stays (marked as paused) while the music is paused.</summary>
    public bool DiscordWhilePaused { get => _settings.DiscordWhilePaused; set => Set(_settings.DiscordWhilePaused, value, v => _settings.DiscordWhilePaused = v); }

    /// <summary>Discord status: links under it, to the song and to Yesify.</summary>
    public bool DiscordButtons { get => _settings.DiscordButtons; set => Set(_settings.DiscordButtons, value, v => _settings.DiscordButtons = v); }

    /// <summary>What's next to your name in Discord's lists: "app", "song" or "artist".</summary>
    public string DiscordStatus => _settings.DiscordStatus is "song" or "artist" ? _settings.DiscordStatus : "app";

    [RelayCommand]
    private void SetDiscordStatus(string? what)
    {
        if (what is "app" or "song" or "artist") Set(_settings.DiscordStatus, what, v => _settings.DiscordStatus = v, nameof(DiscordStatus));
        OnPropertyChanged(nameof(DiscordStatusLine));
    }

    /// <summary>The line in Discord's lists, for the preview.</summary>
    public string DiscordStatusLine => L.T("Listening to") + " " + (DiscordShowSong && CurrentTrack is { } t ? DiscordStatus switch { "song" => t.Title, "artist" => t.PrimaryArtist, _ => "Yesify" } : "Yesify");

    /// <summary>
    /// The artwork the background takes its colors from: the best match while searching, the page that's open
    /// (a playlist, album, artist, the album in Explore's spotlight), else the playing song. Cinema and the sleep screen are about the song.
    /// </summary>
    public string? BackdropImageUrl => IsCinema || IsAsleep ? CurrentTrack?.ImageUrl
        : Own(_searchBackdrop) ?? (CurrentView switch
        {
            ViewMode.Collection => Own(ViewImageUrl) ?? Own(CurrentCollection?.ImageUrl),
            ViewMode.Explore => Spot?.Cover,
            _ => null,
        }) ?? CurrentTrack?.ImageUrl;

    /// <summary>A picture with colors of its own: a cover that follows the background can't be what it follows.</summary>
    private static string? Own(string? url) => url != null && MixCovers.IsDynamic(url) ? null : url;

    /// <summary>Set by the window while the sleep screen shows.</summary>
    public bool IsAsleep
    {
        get => _isAsleep;
        set
        {
            if (_isAsleep == value) return;
            _isAsleep = value;
            OnPropertyChanged(nameof(BackdropImageUrl));
        }
    }
    private bool _isAsleep;

    /// <summary>Exact playback position, for per-frame lyric animation.</summary>
    public TimeSpan AudioPosition => _player.HasTrack ? _player.SmoothPosition : _resumeAt;

    /// <summary>Where playback is, read straight from the player (also while no window shows it).</summary>
    public TimeSpan PlaybackPosition => _player.HasTrack ? _player.Position : _resumeAt;

    /// <summary>Raised after a jump in the song, so the Windows media session can show the new position.</summary>
    public event Action? Seeked;

    /// <summary>Where the lyrics are: the song's position, less what they were nudged by.</summary>
    public TimeSpan LyricsPosition => AudioPosition - _lyricsShift;

    /// <summary>The position the active-lyric index is computed from (decoder position plus a small lead).</summary>
    public TimeSpan LyricIndexPosition => (_player.HasTrack ? _player.Position : _resumeAt) - _lyricsShift + TimeSpan.FromMilliseconds(250);

    partial void OnViewImageUrlChanged(string? value) => OnPropertyChanged(nameof(BackdropImageUrl));

    // Follow the playing song's cover too: playlist covers can arrive after the song starts.
    partial void OnCurrentTrackChanged(Track? oldValue, Track? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= OnCurrentTrackPropertyChanged;
        if (newValue != null) newValue.PropertyChanged += OnCurrentTrackPropertyChanged;
        FindArtistPhoto(newValue);
        TakeSongSound(newValue);
        OnPropertyChanged(nameof(DiscordStatusLine));
        OnPropertyChanged(nameof(BackdropImageUrl));
    }

    private void OnCurrentTrackPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Track.ImageUrl)) OnPropertyChanged(nameof(BackdropImageUrl));
    }

    // ================================================================ miniplayer

    /// <summary>Handled by App, which owns the windows.</summary>
    public event Action? MiniPlayerRequested;
    public event Action? FullPlayerRequested;

    [RelayCommand]
    private void OpenMiniPlayer() => MiniPlayerRequested?.Invoke();

    [RelayCommand]
    private void OpenFullPlayer() => FullPlayerRequested?.Invoke();

    public (double? Left, double? Top, double Width, double Height) MiniBounds =>
        (_settings.MiniLeft, _settings.MiniTop, _settings.MiniWidth, _settings.MiniHeight);

    public void SaveMiniBounds(double left, double top, double width, double height)
    {
        _settings.MiniLeft = left;
        _settings.MiniTop = top;
        _settings.MiniWidth = width;
        _settings.MiniHeight = height;
        SaveSettings();
    }

    /// <summary>True the first time only, so the "still playing in the tray" hint shows once.</summary>
    public bool ConsumeTrayHint()
    {
        if (_settings.TrayHintShown) return false;
        _settings.TrayHintShown = true;
        SaveSettings();
        return true;
    }

    /// <summary>Set by the view while the user drags the seek bar.</summary>
    public bool IsSeeking { get; set; }

    partial void OnVolumeChanged(double value)
    {
        OnPropertyChanged(nameof(IsMuted));
        _player.Volume = (float)value;
        _settings.Volume = value;
    }

    partial void OnSelectedPlaylistChanged(PlaylistInfo? value)
    {
        if (value != null) _ = OpenPlaylistAsync(value);
    }

    private void SaveSettings()
    {
        try { Storage.Save(SettingsFile, _settings); } catch { /* not fatal */ }
    }

    // ================================================================ liked songs

    [RelayCommand]
    private void ToggleLike(Track? track)
    {
        if (track == null) return;
        var like = !track.IsLiked;
        if (like) _liked.Add(track); else _liked.Remove(track);

        // The same song can be on screen, in the queue and in the player as different objects.
        foreach (var t in Tracks.Concat(SearchHits.Select(h => h.Track).OfType<Track>()).Concat(HotShelf.Tracks).Concat(ArtistShelf.Tracks)
                     .Concat(_context).Concat(_upNext).Concat(_liked.Tracks).Append(CurrentTrack))
            if (t != null && t.Key == track.Key) t.IsLiked = like;
        if (CurrentTrack != null && CurrentTrack.Key == track.Key) CurrentTrack.IsLiked = like;

        if (CurrentView == ViewMode.Library) RefreshLibrary(); // Liked Songs count
        if (_viewIsLiked)
        {
            if (like) Tracks.Insert(0, _liked.Tracks[0]);
            else foreach (var t in Tracks.Where(t => t.Key == track.Key).ToList()) Tracks.Remove(t);
            Renumber();
            ViewSubtitle = $"{Tracks.Count} songs · saved on this PC";
        }
    }

    [RelayCommand]
    private Task OpenLikedAsync()
    {
        Visit("liked", OpenLikedAsync);
        SelectedPlaylist = null;
        return LoadViewAsync(_ =>
        {
            _viewIsLiked = true;
            var tracks = _liked.Tracks.ToList();
            return Task.FromResult((L.T("Liked Songs"), $"{tracks.Count} songs · saved on this PC", (string?)null, tracks));
        });
    }

    // ================================================================ sidebar

    /// <summary>Sidebar = playlists and albums the user saved from links.</summary>
    private void RefreshSidebar()
    {
        Playlists.Clear();
        foreach (var p in _settings.SavedCollections) Playlists.Add(p);
        OnPropertyChanged(nameof(HasPlaylists));
        RefreshLibrary();
    }

    public bool IsCurrentSaved => CurrentCollection != null && _settings.SavedCollections.Any(s => s.Id == CurrentCollection.Id);

    partial void OnCurrentCollectionChanged(PlaylistInfo? value)
    {
        OnPropertyChanged(nameof(IsCurrentSaved));
        OnPropertyChanged(nameof(OpenPin));
        OnPropertyChanged(nameof(BackdropImageUrl));
        if (value != null && _saveNextCollection)
        {
            _saveNextCollection = false;
            if (!IsCurrentSaved) SaveOrRemoveCurrent();
        }
    }

    [RelayCommand]
    private void ToggleSaveCurrent()
    {
        if (CurrentCollection is not { } current) return;
        SaveOrRemoveCurrent();
        Tell(IsCurrentSaved ? L.F($"Added “{current.Name}” to your library") : L.F($"Removed “{current.Name}” from your library"));
    }

    private void SaveOrRemoveCurrent()
    {
        if (CurrentCollection is not { } current) return;
        if (IsCurrentSaved)
        {
            _settings.SavedCollections.RemoveAll(s => s.Id == current.Id);
            _library.ForgetImported(current.Id);
        }
        else
        {
            current.Added ??= DateTime.Now;
            _settings.SavedCollections.Insert(0, current);
        }
        SaveSettings();
        OnPropertyChanged(nameof(IsCurrentSaved));
        RememberImportedTracks();
        RefreshSidebar();
    }

    [RelayCommand]
    private void RemoveSaved(PlaylistInfo? p)
    {
        if (p == null || _settings.SavedCollections.RemoveAll(s => s.Id == p.Id) == 0) return;
        _library.ForgetImported(p.Id);
        SaveSettings();
        RefreshSidebar();
        OnPropertyChanged(nameof(IsCurrentSaved));
    }

    // ================================================================ browsing

    /// <summary>Numbers the open page's songs in the order they're listed.</summary>
    private void Renumber()
    {
        var songs = SortedTracks();
        for (var i = 0; i < songs.Count; i++) songs[i].Number = i + 1;
    }

    /// <summary>Runs a view load, cancelling whatever load was in progress.</summary>
    /// <param name="more">Optional follow-up that keeps adding to the view (e.g. the rest of a long playlist).</param>
    private async Task LoadViewAsync(
        Func<CancellationToken, Task<(string Title, string Subtitle, string? Image, List<Track> Tracks)>> load,
        Func<CancellationToken, Task>? more = null)
    {
        _viewCts?.Cancel();
        var cts = _viewCts = new CancellationTokenSource();
        _viewMore = null;
        IsLoading = true;
        CurrentCollection = null;
        CurrentUserPlaylist = null;
        ViewDescription = "";
        CurrentView = ViewMode.Collection;
        _viewIsLiked = false;
        ViewNotFound = false;
        ViewIsAlbum = ViewIsLocal = ViewIsDownloads = false;
        IsLoadingSongs = false;
        // Always let the loading skeleton paint first (even for pages that are ready at once, like Liked
        // Songs), so the click feels instant and the old page is torn down and the new one built behind it.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        if (cts.IsCancellationRequested) return;
        Tracks.Clear();
        ResetViewExtras();
        try
        {
            var (title, subtitle, image, tracks) = await load(cts.Token);
            if (cts.IsCancellationRequested) return;
            ViewTitle = title;
            ViewSubtitle = subtitle;
            ViewImageUrl = image;
            ViewIsLikedHeader = _viewIsLiked;
            for (var i = 0; i < tracks.Count; i++)
            {
                tracks[i].Number = i + 1;
                tracks[i].IsLiked = _liked.Contains(tracks[i]);
                tracks[i].IsDimmed = false;
            }
            ViewIsAlbum = CurrentCollection?.Kind.IsAlbum() == true;
            if (CurrentCollection is { } album && ViewIsAlbum) DimUnsaved(album, title, tracks);
            // One update for the whole list instead of one per song (hundreds of layout passes).
            Tracks.ReplaceAll(tracks);
            FindViewArtistPhoto();
            IsLoading = false;
            if (tracks.Count > 0) _youtube.Warm(tracks[0]); // the likely first click

            _viewMore = more?.Invoke(cts.Token);
            await Task.WhenAll(_covers.FillAsync(tracks, cts.Token), _viewMore ?? Task.CompletedTask);
            if (!cts.IsCancellationRequested) RememberImportedTracks();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) Fail(L.T("Couldn't open this page"), ex, "pages");
        }
        finally
        {
            if (_viewCts == cts) IsLoading = false;
        }
    }

    /// <summary>The open page is an album: its songs all have its cover, so they're listed without one.</summary>
    [ObservableProperty] private bool _viewIsAlbum;

    private Task OpenPlaylistAsync(PlaylistInfo p)
    {
        switch (p.Kind)
        {
            case CollectionKind.MusicAlbum: return OpenMusicAlbumAsync(p.Id);
            case CollectionKind.MusicPlaylist: return OpenMusicPlaylistAsync(p.Id);
        }
        if (p.Kind == CollectionKind.YouTubePlaylist && PlaylistId.TryParse(p.Id) is { } ytId)
            return OpenYouTubePlaylistAsync(ytId);
        if (MusicLinks.FromSaved(p) is { } link) return OpenLinkCollectionAsync(link);
        return OpenSpotifyCollectionAsync(p.Kind == CollectionKind.Album ? "album" : "playlist", p.Id);
    }

    private Task OpenSpotifyCollectionAsync(string kind, string id)
    {
        Visit($"spotify:{kind}:{id}", () => OpenSpotifyCollectionAsync(kind, id));
        PlaylistInfo? info = null;
        return LoadViewAsync(async ct =>
        {
            var result = await _spotify.GetAsync(kind, id, ct);
            info = result.Info;
            CurrentCollection = info;
            return (info.Name, $"{info.Owner} · {result.Tracks.Count} songs", info.ImageUrl, result.Tracks);
        }, kind == "playlist" ? ct => LoadRestOfPlaylistAsync(info!, ct) : null);
    }

    /// <summary>
    /// The embed page stops at 100 songs; fetch the full list and append whatever is missing, in batches.
    /// </summary>
    private async Task LoadRestOfPlaylistAsync(PlaylistInfo info, CancellationToken ct)
    {
        try
        {
            var uris = await _spotify.GetPlaylistUrisAsync(info.Id, ct);
            var have = Tracks.Select(t => t.SpotifyId).OfType<string>().ToHashSet();
            var missing = uris
                .Where(u => !u.StartsWith("spotify:episode:"))
                .Where(u => !(u.StartsWith("spotify:track:") && have.Contains(u["spotify:track:".Length..])))
                .ToList();
            if (missing.Count == 0) return;

            var total = Tracks.Count + missing.Count;
            for (var i = 0; i < missing.Count; i += 50)
            {
                ViewSubtitle = $"{info.Owner} · " + L.F($"loading songs… {Tracks.Count} of {total}");
                if (_importing) Working(L.F($"Importing “{info.Name}”: {Tracks.Count:N0} of {total:N0} songs"), Tracks.Count / (double)total);
                var batch = await _spotify.GetTracksAsync(missing.Skip(i).Take(50).ToList(), info.Id, ct);
                ct.ThrowIfCancellationRequested();
                foreach (var t in batch)
                {
                    t.Number = Tracks.Count + 1;
                    t.IsLiked = _liked.Contains(t);
                    Tracks.Add(t);
                }
            }
            ViewSubtitle = $"{info.Owner} · {Tracks.Count} songs";
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            // Undocumented backend; keep what the embed page gave us.
            if (Tracks.Count >= SpotifyEmbedService.PlaylistCap - 5)
                ViewSubtitle = $"{info.Owner} · " + L.F($"first {Tracks.Count} songs (Spotify wouldn't share the rest right now)");
        }
    }

    private Task OpenYouTubePlaylistAsync(PlaylistId id)
    {
        Visit("youtube:" + id.Value, () => OpenYouTubePlaylistAsync(id));
        return LoadYouTubePlaylistAsync(id);
    }

    private Task LoadYouTubePlaylistAsync(PlaylistId id) => LoadViewAsync(async ct =>
    {
        var (info, tracks) = await _youtube.GetPlaylistAsync(id, ct);
        CurrentCollection = info;
        return (info.Name, $"{info.Owner} · {tracks.Count} videos", info.ImageUrl, tracks);
    });

    // ================================================================ playback

    [RelayCommand]
    private void PlayFrom(Track? track)
    {
        if (track == null) return;
        var list = SortedTracks(); // in the order picked, and on past what the page's search shows
        StartContext(list, Math.Max(0, list.IndexOf(track)), IsMixOpen);
        EnsureFullContext(CurrentCollection);
    }

    /// <summary>The open page is a mix of Yesify's: its songs were picked, not chosen.</summary>
    private bool IsMixOpen => _hereKey.StartsWith("mix:", StringComparison.Ordinal);

    [RelayCommand]
    private void PlayAll()
    {
        if (!HasTracks) return;
        StartContext(ViewTracks(), Shuffle ? -1 : 0, IsMixOpen);
        EnsureFullContext(CurrentCollection);
        ContinueWithAllSongs();
    }

    [RelayCommand]
    private void ShuffleAll()
    {
        if (!HasTracks) return;
        Shuffle = true;
        StartContext(ViewTracks(), -1, IsMixOpen);
        EnsureFullContext(CurrentCollection);
        ContinueWithAllSongs();
    }

    [RelayCommand]
    private void AddToQueue(Track? track)
    {
        if (track == null) return;
        _upNext.Add(track);
        Tell(L.F($"Queued “{track.Title}”"));
        if (CurrentTrack == null) _ = PlayNextAsync(manual: true);
        RefreshQueue();
    }

    /// <summary>
    /// Adds a whole list of songs (a playlist, an album, Liked Songs) to the end of the queue, in order
    /// or shuffled. Shuffled uses the same draw as shuffle play: what you haven't heard lately comes first.
    /// </summary>
    /// <param name="next">Put them at the front of the queue ("Play Next") instead of the end.</param>
    public void QueueAll(IReadOnlyList<Track> tracks, bool shuffled, string? name = null, bool next = false)
    {
        if (tracks.Count == 0)
        {
            Tell(name != null ? L.F($"“{name}” has no songs to queue") : L.T("Nothing to queue"));
            return;
        }
        var list = tracks.ToList();
        if (shuffled)
        {
            var draw = FreshDraw();
            list = list.OrderByDescending(draw).ToList();
        }
        foreach (var t in list) t.IsLiked = _liked.Contains(t);
        if (next) _upNext.InsertRange(0, list);
        else _upNext.AddRange(list);

        var count = list.Count == 1 ? L.T("1 song") : L.F($"{list.Count} songs");
        var what = name != null ? $"“{name}” ({count})" : list.Count == 1 ? $"“{list[0].Title}”" : count;
        Tell(next ? L.F($"{what} plays next") : shuffled ? L.F($"Queued {what}, shuffled") : L.F($"Queued {what}"));
        if (CurrentTrack == null) _ = PlayNextAsync(manual: true);
        RefreshQueue();
        _youtube.Prefetch(PeekNext());
    }

    /// <summary>
    /// The songs behind a Library tile, without opening it. Imported playlists come from the open view or
    /// the remembered copy if there is one; otherwise from Spotify / YouTube. Null if they couldn't be loaded.
    /// </summary>
    public async Task<List<Track>?> LibraryItemTracksAsync(LibraryItem item)
    {
        switch (item.Kind)
        {
            case LibraryItemKind.Liked:
                return _liked.Tracks.ToList();
            case LibraryItemKind.UserPlaylist when _library.Find(item.Id!) is { } p:
                return p.Tracks.ToList();
            case LibraryItemKind.Local:
                return _local.Tracks.ToList();
            case LibraryItemKind.Downloads:
                return _youtube.Offline.Tracks;
            case LibraryItemKind.Saved when item.Saved is { } saved:
                var songs = CurrentCollection?.Id == saved.Id && !IsLoading ? Tracks.ToList() : _library.ImportedTracks(saved.Id);
                if (songs != null) return songs;
                Working(L.F($"Loading “{saved.Name}”"));
                try
                {
                    songs = await FetchCollectionTracksAsync(saved);
                    await _covers.FillAsync(songs, CancellationToken.None);
                    WorkCancelled();
                    return songs;
                }
                catch (Exception ex)
                {
                    Fail(L.F($"Couldn't load “{saved.Name}”"), ex, "library");
                    return null;
                }
        }
        return null;
    }

    /// <summary>Queues a playlist straight from its Library tile, without opening it.</summary>
    public async Task QueueLibraryItemAsync(LibraryItem item, bool shuffled)
    {
        if (await LibraryItemTracksAsync(item) is { } songs) QueueAll(songs, shuffled, item.Title);
    }

    /// <summary>Starts playing a list of songs (from a menu, without opening it), from the top or shuffled.</summary>
    public void PlayTracks(IReadOnlyList<Track> tracks, bool shuffled)
    {
        if (tracks.Count == 0) return;
        if (shuffled) Shuffle = true;
        foreach (var t in tracks) t.IsLiked = _liked.Contains(t);
        StartContext(tracks.ToList(), Shuffle ? -1 : 0);
    }

    public bool IsLiked(Track track) => _liked.Contains(track);

    /// <param name="startIndex">The song to start with, or -1 to let the shuffle pick one.</param>
    /// <param name="picked">Yesify picked these songs (a mix, a radio): ones you turn down later leave the queue.</param>
    private void StartContext(List<Track> tracks, int startIndex, bool picked = false)
    {
        _pickedFrom = picked ? 0 : int.MaxValue;
        _smartPicks.Clear(); // (they went with the list they were mixed into)
        _smartRun++;
        _contextFillCts?.Cancel(); // drop any background fill from the previous context
        _radioExhausted = false;
        _queueShown = QueuePageSize;
        _context = tracks;
        _upNext.Clear();
        if (startIndex < 0) startIndex = FreshShuffle(Enumerable.Range(0, _context.Count))[0];
        BuildOrder(startIndex);
        _ = PlayTrackAsync(_context[_order[_orderPos]]);
        if (SmartShuffle && Shuffle && !picked) _ = MixInPicksAsync(); // (a mix or a radio is picked for you already)
    }

    /// <summary>
    /// A Spotify playlist's embed page only lists its first 100 songs; the rest stream into the open view
    /// afterwards. If playback started before they arrived, the context would be just those 100 and loop.
    /// This fetches the complete list in the background and appends whatever is missing to the context, so
    /// a long playlist plays all the way through. Scoped to Spotify playlists — the only paginated case.
    /// </summary>
    private CancellationTokenSource? _contextFillCts;

    private void EnsureFullContext(PlaylistInfo? collection)
    {
        _contextFillCts?.Cancel();
        if (collection is not { Kind: CollectionKind.Playlist }) return;

        var cts = _contextFillCts = new CancellationTokenSource();
        var startedFrom = _context; // the exact list this fill is for
        var ui = Dispatcher.CurrentDispatcher;
        _ = Task.Run(async () =>
        {
            try
            {
                var all = await FetchCollectionTracksAsync(collection);
                await ui.InvokeAsync(() =>
                {
                    if (!cts.IsCancellationRequested && ReferenceEquals(_context, startedFrom))
                        AppendToContext(all);
                });
            }
            catch { /* keep whatever the view already loaded */ }
        });
    }

    /// <summary>Adds songs not already in the context to the end of the play order (or interspersed, when shuffled).</summary>
    private void AppendToContext(IReadOnlyList<Track> tracks)
    {
        var have = _context.Select(t => t.Key).ToHashSet();
        var added = new List<int>();
        foreach (var t in tracks)
        {
            if (!have.Add(t.Key)) continue;
            t.IsLiked = _liked.Contains(t);
            _context.Add(t);
            added.Add(_context.Count - 1);
        }
        if (added.Count == 0) return;

        if (Shuffle)
        {
            // Reshuffle everything still to come together with the new songs, so they're spread evenly
            // and the ones you haven't heard lately still come first.
            var upcoming = _order.Skip(_orderPos + 1).Concat(added).ToList();
            _order.RemoveRange(_orderPos + 1, _order.Count - _orderPos - 1);
            _order.AddRange(FreshShuffle(upcoming));
            if (SmartShuffle && _smartPicks.Count > 0)
            {
                SpreadPicks([]); // what smart shuffle mixed in is spread out again
                return;
            }
        }
        else
            _order.AddRange(added);

        RefreshQueue();
        _youtube.Prefetch(PeekNext());
    }

    /// <summary>Rebuilds the play order so that context index <paramref name="current"/> is at _orderPos.</summary>
    private void BuildOrder(int current)
    {
        _order = Enumerable.Range(0, _context.Count).ToList();
        if (!Shuffle)
        {
            _orderPos = current;
            return;
        }

        _order.Remove(current);
        _order = FreshShuffle(_order);
        _order.Insert(0, current);
        _orderPos = 0;
    }

    /// <summary>
    /// Shuffle that remembers what you've heard. A plain shuffle starts from scratch every time you press
    /// play, so in a big playlist some songs keep coming back while others never get their turn. Here every
    /// song gets a random draw plus a head start for how long ago it last played (from the listening
    /// history): songs never played, or not for a long time, land near the front; what you heard recently
    /// lands near the back. The order is still different every time.
    /// </summary>
    private List<int> FreshShuffle(IEnumerable<int> indices)
    {
        var draw = FreshDraw();
        return indices.OrderByDescending(i => draw(_context[i])).ToList();
    }

    /// <summary>A random draw per song for <see cref="FreshShuffle"/>: sort by it, highest first.</summary>
    private Func<Track, double> FreshDraw()
    {
        if (!_settings.Taste.FreshShuffle)
        {
            var chance = new Dictionary<Track, double>(ReferenceEqualityComparer.Instance);
            return t => chance.TryGetValue(t, out var d) ? d : chance[t] = Random.Shared.NextDouble();
        }
        // How many plays ago each song was last heard (0 = the latest play).
        var lastHeard = new Dictionary<string, int>();
        var plays = 0;
        foreach (var t in _history) lastHeard.TryAdd(t.Key, plays++);
        foreach (var e in _listening.Events)
        {
            if (e.Seconds < 10) continue; // skipped straight away: not really heard
            lastHeard.TryAdd(e.Key, plays++);
        }
        var span = Math.Max(1, plays);

        // Each song is drawn once, however often the sort asks.
        var draws = new Dictionary<Track, double>(ReferenceEqualityComparer.Instance);
        return t =>
        {
            if (draws.TryGetValue(t, out var d)) return d;
            // 0 = just heard ... 1 = never heard (or longer ago than the history goes back).
            var age = lastHeard.TryGetValue(t.Key, out var ago) ? (double)ago / span : 1.0;
            return draws[t] = age + Random.Shared.NextDouble() * 0.6;
        };
    }
    private async Task PlayTrackAsync(Track track)
    {
        _playCts?.Cancel();
        var cts = _playCts = new CancellationTokenSource();

        RecordListen();
        _player.Stop();
        if (CurrentTrack != null && !ReferenceEquals(CurrentTrack, track))
        {
            _history.Remove(CurrentTrack);
            _history.Insert(0, CurrentTrack);
            if (_history.Count > 50) _history.RemoveAt(_history.Count - 1);
        }
        if (!ReferenceEquals(track, _pickedUp)) _pickedUp = null;
        CurrentTrack = track;
        RefreshQueue();
        IsPlaying = false;
        IsResolving = true;
        PositionSeconds = 0;
        PositionText = "0:00";
        DurationSeconds = Math.Max(1, track.Duration.TotalSeconds);
        DurationText = track.DurationText;
        // Loaded once the audio is ready, matched to its exact length. Lyrics already shown (or on their
        // way) for this very song stay, e.g. the restored song or Repeat One.
        if (!ReferenceEquals(track, _lyricsTrack))
        {
            // Preloaded (or heard a moment ago): they're here before the sound is.
            if (track.Duration > TimeSpan.Zero && _lyrics.IsReady(track, track.Duration)) _ = LoadLyricsAsync(track, track.Duration);
            else ClearLyrics();
        }

        try
        {
            if (OfflineMode && !_youtube.IsHere(track))
            {
                await PlayHereInsteadAsync(track);
                return;
            }
            // The song itself if it's downloaded, otherwise it plays as it arrives.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var source = await _youtube.GetAudioAsync(track, cts.Token);
            if (cts.IsCancellationRequested) return;

            var opened = await AudioPlayer.OpenAsync(source, cts.Token);
            if (cts.IsCancellationRequested)
            {
                opened.Dispose(); // skipped again while it opened
                return;
            }
            _player.Play(opened, Loudness.Of(Loudness.KeyOf(track)));
            _playing = source;
            _ = KnowLoudnessAsync(track, source);
            if (clock.ElapsedMilliseconds > 3000)
                Log.Warn("play", $"\"{track.Title}\" ({track.YouTubeId}) took {clock.ElapsedMilliseconds} ms to start ({(source.Buffer != null ? "streamed" : "file")})");
            _listenTrack = track;
            if (ReferenceEquals(track, _resumeTrack) && _resumeAt > TimeSpan.FromSeconds(1))
                _player.Seek(_resumeAt); // continuing the restored session
            _resumeTrack = null;
            _resumeAt = TimeSpan.Zero;
            if (!ReferenceEquals(track, _lyricsTrack) || Math.Abs((_player.Duration - _lyricsDuration).TotalSeconds) > 1)
                _ = LoadLyricsAsync(track, _player.Duration);
            _failures = 0;
            if (source.Buffer != null) _saidOffline = false; // it came from the internet
            IsPlaying = true;
            DurationSeconds = Math.Max(1, _player.Duration.TotalSeconds);
            DurationText = Track.Format(_player.Duration);
            _youtube.Warm(PeekNext()); // look the next song up now; it's downloaded a moment later
            _youtube.NowPlaying(track, PeekNext());
            _ = PreloadLyricsAsync(PeekNext());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            await SkipBrokenTrackAsync(ex);
        }
        finally
        {
            if (_playCts == cts) IsResolving = false;
        }
    }

    private Track? _pickedUp;

    /// <summary>
    /// A streamed song that broke off in the middle (its download failed): fetched again and continued from
    /// the same spot, once, before it counts as unplayable.
    /// </summary>
    private bool PickUpAgain(Exception reason)
    {
        if (CurrentTrack is not { IsLocal: false } track || !_player.HasTrack || ReferenceEquals(_pickedUp, track)) return false;
        _pickedUp = track;
        var at = _player.Position;
        Log.Warn("play", $"\"{track.Title}\" ({track.YouTubeId}) broke off at {Track.Format(at)}, picking it up again: {Log.Describe(reason)}");
        _resumeTrack = track;
        _resumeAt = at;
        _ = PlayTrackAsync(track);
        return true;
    }

    /// <summary>
    /// Skips an unplayable track. Gives up after 5 in a row (e.g. offline) instead of racing through the playlist.
    /// </summary>
    private async Task SkipBrokenTrackAsync(Exception reason)
    {
        if (PickUpAgain(reason)) return;
        var cts = _playCts;
        if (CurrentTrack is { IsLocal: false } stuck)
        {
            // No internet: every other song would fail the same way, so this isn't the song's fault.
            var down = Connection.IsDown(reason)
                       || reason is not (YoutubeExplode.Exceptions.YoutubeExplodeException or YouTubeRefusedException) && !await _youtube.IsReachableAsync();
            if (cts != _playCts) return; // something else was picked meanwhile
            if (down)
            {
                await HoldForConnectionAsync(stuck, cts);
                return;
            }
        }
        var name = string.IsNullOrWhiteSpace(CurrentTrack?.Title) ? L.T("a song") : $"“{CurrentTrack.Title}”";
        Log.Warn("play", $"{name} ({CurrentTrack?.YouTubeId ?? CurrentTrack?.LocalPath}) couldn't play");
        if (++_failures < 5) Fail(L.F($"Couldn't fetch {name}"), reason, "play");
        else
        {
            _player.Stop();
            AudioGuard.Set(false);
            IsPlaying = false;
            Fail(L.T("5 songs in a row couldn't be fetched, so playback stopped"), reason, "play");
            _failures = 0;
            return;
        }
        await Task.Delay(800);
        if (cts == _playCts) await PlayNextAsync(manual: false);
    }

    private bool _saidOffline;

    /// <summary>
    /// The internet is gone. Music that's on this PC goes on playing (downloads, cached songs, your files), with
    /// this song next in line; without any, the song waits and starts by itself when the connection is back.
    /// </summary>
    private async Task HoldForConnectionAsync(Track song, CancellationTokenSource? cts)
    {
        if (TakeNextHere() is { } here)
        {
            Log.Warn("play", $"no connection: \"{here.Title}\" is on this PC, so it plays before \"{song.Title}\"");
            _upNext.Insert(0, song);
            if (!_saidOffline) Offer(L.T("No internet, playing what’s on this PC"), () => { }, L.T("Songs that aren’t downloaded play when it’s back"));
            _saidOffline = true;
            await PlayTrackAsync(here);
            return;
        }

        Log.Warn("play", $"no connection: waiting to play \"{song.Title}\"");
        var since = System.Diagnostics.Stopwatch.StartNew();
        int? pill = null;
        while (since.Elapsed < TimeSpan.FromMinutes(15))
        {
            Working(L.F($"No internet, waiting to play “{song.Title}”"));
            pill = _working?.Id;
            await Task.Delay(since.Elapsed < TimeSpan.FromSeconds(30) ? 2000 : 5000);
            var back = cts == _playCts && await _youtube.IsReachableAsync();
            if (cts != _playCts)
            {
                if (_working?.Id == pill) WorkCancelled(); // another song was picked
                return;
            }
            if (!back) continue;
            Log.Info("play", $"back online after {since.Elapsed.TotalSeconds:0} s");
            WorkDone(L.T("Back online"));
            await PlayTrackAsync(song);
            return;
        }
        _player.Stop();
        AudioGuard.Set(false);
        IsPlaying = false;
        Fail(L.T("No internet for a while, so playback stopped"), area: "play");
    }

    /// <summary>The next song in line that can play without the internet, taken out of the line; null if there's none.</summary>
    private Track? TakeNextHere()
    {
        var queued = _upNext.FindIndex(_youtube.IsHere);
        if (queued >= 0)
        {
            var next = _upNext[queued];
            _upNext.RemoveAt(queued);
            return next;
        }
        for (var p = _orderPos + 1; p < _order.Count; p++)
        {
            var next = _context[_order[p]];
            if (!_youtube.IsHere(next)) continue;
            _order.RemoveAt(p); // (the playlist keeps its place: it goes on from where it was)
            return next;
        }
        return null;
    }

    private Track? PeekNext()
    {
        if (_upNext.Count > 0) return _upNext[0];
        if (_order.Count == 0) return null;
        if (_orderPos + 1 < _order.Count) return _context[_order[_orderPos + 1]];
        return Repeat == RepeatMode.All ? _context[_order[0]] : null;
    }

    private void OnTrackEnded()
    {
        // A file that stops long before its length didn't really play; don't treat it as a normal end.
        if (_player.Duration - _player.Position > TimeSpan.FromSeconds(5))
        {
            _ = SkipBrokenTrackAsync(new InvalidOperationException("the audio stopped early"));
            return;
        }
        RecordListen();
        if (CurrentTrack != null) _youtube.Finished(CurrentTrack);
        if (Repeat == RepeatMode.One && CurrentTrack != null)
            _ = PlayTrackAsync(CurrentTrack);
        else
            _ = PlayNextAsync(manual: false);
    }

    [RelayCommand]
    private Task NextAsync() => PlayNextAsync(manual: true);

    private Task PlayNextAsync(bool manual)
    {
        if (_upNext.Count > 0)
        {
            var queued = _upNext[0];
            _upNext.RemoveAt(0);
            return PlayTrackAsync(queued);
        }
        if (_order.Count == 0) return Task.CompletedTask;

        if (_orderPos + 1 < _order.Count)
            _orderPos++;
        else if (Repeat == RepeatMode.All || manual)
            _orderPos = 0;
        else if (ExtendWithRadio())
            _orderPos++;
        else
        {
            // End of the list and nothing recommended to carry on with.
            _player.Stop();
            AudioGuard.Set(false);
            IsPlaying = false;
            PositionSeconds = 0;
            return Task.CompletedTask;
        }
        return PlayTrackAsync(_context[_order[_orderPos]]);
    }

    private bool _radioExhausted;

    /// <summary>
    /// The playlist finished and repeat is off: keep the music going with recommended songs (autoplay),
    /// drawn from Home's picks. Appends a shuffled batch of fresh songs to the end of the play order.
    /// Returns false when there's nothing new to recommend, so playback stops cleanly.
    /// </summary>
    private bool ExtendWithRadio()
    {
        if (_radioExhausted || !_settings.Taste.KeepPlaying) return false;

        var seen = _context.Select(t => t.Key).Concat(_history.Select(t => t.Key)).ToHashSet();
        var rules = TasteRules();
        var here = OfflineMode ? _youtube.WhatIsHere() : _ => true;
        var pool = RecommendedPool().Where(t => seen.Add(t.Key) && rules.Allows(t) && here(t)).ToList();
        if (pool.Count == 0) { _radioExhausted = true; return false; }

        for (var i = pool.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        _pickedFrom = Math.Min(_pickedFrom, _context.Count);
        foreach (var t in pool.Take(QueuePageSize))
        {
            t.IsLiked = _liked.Contains(t);
            _context.Add(t);
            _order.Add(_context.Count - 1);
        }
        Tell(L.T("That was all. Playing songs picked for you"));
        return true;
    }

    /// <summary>Recommended songs to draw autoplay radio from: everything Home has surfaced for you.</summary>
    private List<Track> RecommendedPool() =>
        _home.Sections.SelectMany(s => s.Items)
                    .SelectMany(i => i.Tracks ?? Enumerable.Empty<Track>())
                    .ToList();

    [RelayCommand]
    private Task PreviousAsync()
    {
        if (_player.Position.TotalSeconds > 3 || _order.Count == 0)
        {
            _player.Seek(TimeSpan.Zero);
            return Task.CompletedTask;
        }
        _orderPos = _orderPos > 0 ? _orderPos - 1 : _order.Count - 1;
        return PlayTrackAsync(_context[_order[_orderPos]]);
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (!_player.HasTrack)
        {
            if (CurrentTrack != null) _ = PlayTrackAsync(CurrentTrack);
            else if (Tracks.Count > 0) PlayAll();
            return;
        }
        _pausedWithout = null;
        if (_player.IsPlaying) _player.Pause();
        else if (!_player.Resume()) Fail(L.T("No speakers or headphones to play on"), area: "audio");
        IsPlaying = _player.IsPlaying;
        ScheduleSessionSave(); // remember where we paused
    }

    /// <summary>Off, shuffle, smart shuffle (when it's on in Settings), off again.</summary>
    [RelayCommand]
    private void ToggleShuffle()
    {
        if (Shuffle && !SmartShuffle && _settings.Taste.SmartShuffle)
        {
            // The order stays as it is; songs like these are looked for and come in between.
            SmartShuffle = true;
            ScheduleSessionSave();
            _ = MixInPicksAsync();
            return;
        }
        var at = SmartShuffle ? DropSmartPicks() : _orderPos >= 0 && _orderPos < _order.Count ? _order[_orderPos] : -1;
        SmartShuffle = false;
        Shuffle = !Shuffle;
        if (_order.Count == 0) return;
        if (at >= 0 || !Shuffle) BuildOrder(at); // (off from the very start: the list from its top)
        _youtube.Prefetch(PeekNext());
        RefreshQueue();
    }

    [RelayCommand]
    private void CycleRepeat()
    {
        Repeat = Repeat switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off,
        };
        ScheduleSessionSave();
    }

    public void SeekTo(double seconds)
    {
        if (!_player.HasTrack && CurrentTrack != null && ReferenceEquals(CurrentTrack, _resumeTrack))
        {
            // The restored song isn't loaded yet: move where play will pick up.
            _resumeAt = TimeSpan.FromSeconds(Math.Max(0, seconds));
            ShowRestoredLyricLine();
            ScheduleSessionSave();
        }
        _player.Seek(TimeSpan.FromSeconds(seconds));
        PositionSeconds = seconds;
        PositionText = Track.Format(TimeSpan.FromSeconds(seconds));
        Seeked?.Invoke();
    }

    public void SeekToLyric(LyricLine line)
    {
        if (line.Time is { } t) SeekTo(Math.Max(0, (t + _lyricsShift).TotalSeconds));
    }

    private void Tick()
    {
        if (!_player.HasTrack) return;
        IsPlaying = _player.IsPlaying;
        var pos = _player.Position;
        if (!IsSeeking)
        {
            PositionSeconds = pos.TotalSeconds;
            PositionText = Track.Format(pos);
        }

        FollowLyrics();
    }

    /// <summary>Lights the line being sung.</summary>
    private void FollowLyrics()
    {
        var at = LyricIndexPosition;
        var idx = -1;
        for (var i = 0; i < Lyrics.Count; i++)
        {
            if (Lyrics[i].Time is { } t && t <= at) idx = i;
            else if (Lyrics[i].Time != null) break;
        }
        if (idx == CurrentLyricIndex) return;
        CurrentLyric = idx >= 0 ? Lyrics[idx] : null;
        CurrentLyricIndex = idx;
    }

    private void ClearLyrics()
    {
        _lyricsCts?.Cancel();
        _lyricsTrack = null;
        Lyrics.Clear();
        CurrentLyric = null;
        CurrentLyricIndex = -1;
        NoLyrics = false;
        IsLyricsLoading = true;
        OnPropertyChanged(nameof(CanShiftLyrics));
    }

    /// <summary>
    /// Fetches the song's lyrics for the given audio length. Lyrics already showing for the same song stay
    /// up until the new ones arrive (a refetch for the exact length then swaps them in place).
    /// </summary>
    private async Task LoadLyricsAsync(Track track, TimeSpan audioDuration)
    {
        _lyricsCts?.Cancel();
        var cts = _lyricsCts = new CancellationTokenSource();
        var refetch = ReferenceEquals(track, _lyricsTrack) && Lyrics.Count > 0;
        _lyricsTrack = track;
        TakeLyricsShift(track);
        _lyricsDuration = audioDuration;
        if (!refetch)
        {
            Lyrics.Clear();
            CurrentLyric = null;
            CurrentLyricIndex = -1;
            NoLyrics = false;
            IsLyricsLoading = true;
        }
        try
        {
            var set = await FindLyricsAsync(track, audioDuration, cts.Token);
            if (cts.IsCancellationRequested) return;
            var found = PickLyrics(track, set);
            var lines = found?.Lines ?? [];
            if (refetch && lines.Count == 0 && set.Options.Count == 0) return; // keep what's showing
            ShowLyricsSource(set, found);
            Lyrics.Clear();
            CurrentLyric = null;
            CurrentLyricIndex = -1;
            for (var i = 0; i < lines.Count; i++)
            {
                Lyrics.Add(lines[i]);
                // A few lines per frame: each line is a row of word blocks, and building a whole song's worth
                // at once froze the window for up to half a second (worst in cinema).
                if (i >= 5 && i % 3 == 2 && i < lines.Count - 1)
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    if (cts.IsCancellationRequested) return;
                }
            }
            NoLyrics = lines.Count == 0;
            OnPropertyChanged(nameof(CanShiftLyrics));
            _ = TranslateShownAsync();
            if (!_player.HasTrack) ShowRestoredLyricLine(); // paused restored song: its line, not the first
        }
        catch (Exception e) when (!cts.IsCancellationRequested)
        {
            Log.Warn("lyrics", $"\"{track.Title}\": {Log.Describe(e)}"); // the music is what matters: no notification
            if (!refetch)
            {
                NoLyrics = true;
                _lyricsTrack = null; // try again next time it plays
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_lyricsCts == cts) IsLyricsLoading = false;
        }
    }

    /// <summary>Before play is pressed on the restored song, light the line where it will pick up.</summary>
    private void ShowRestoredLyricLine()
    {
        CurrentLyricIndex = -1;
        FollowLyrics();
    }

    public void Dispose()
    {
        _sessionTimer?.Stop();
        RecordListen();
        SaveSession();
        SaveSettings();
        _timer.Stop();
        _player.Dispose();
        _downloadCts?.Cancel();
        _local.Dispose();
        _songPrefs.Flush();
        Storage.Flush(); // session and listening history are written in the background
    }
}
