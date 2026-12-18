// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>Whether the open page's songs are downloaded.</summary>
public enum DownloadState { None, Busy, Paused, All }

/// <summary>
/// Downloading songs to play offline: one song from its menu, or everything in a playlist. One queue for all
/// of it, with one pill that fills up as it goes; clicking the pill (or the playlist's button) pauses it.
/// </summary>
public sealed partial class MainViewModel
{
    private const int DownloadsAtOnce = 3; // quick enough, and YouTube doesn't mind
    private const int GiveUpAfter = 5;     // failures in a row: it's the connection, not the songs

    private readonly Queue<Track> _downloadQueue = new();
    private readonly Dictionary<string, double> _downloadActive = []; // how far along each one is
    private readonly HashSet<string> _downloadPending = [];           // waiting or on its way
    private readonly DispatcherTimer _downloadPulse = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private CancellationTokenSource? _downloadCts;
    private string? _downloadName; // the song or playlist; null for several at once
    private int _downloadTotal, _downloadDone, _downloadFailed, _downloadFailedInARow, _downloadWorkers;
    private bool _downloadSingle, _downloadCancelled;
    private readonly List<Track> _downloadRetry = [];            // failed: tried again when a paused download goes on
    private readonly HashSet<string> _downloadCalledOff = [];    // on their way when they were cancelled
    private Exception? _downloadError;
    private Task? _viewMore; // the rest of a long playlist, still arriving

    public bool IsDownloaded(Track track) => _youtube.Offline.Has(track);
    /// <summary>Waiting or on its way (also one that failed, while the rest is paused: it's tried again).</summary>
    public bool IsDownloading(Track track) => _downloadPending.Contains(track.Key) || DownloadsPaused && _downloadRetry.Any(t => t.Key == track.Key);

    /// <summary>Downloads are waiting to go on.</summary>
    public bool DownloadsPaused { get; private set; }

    private static bool CanDownload(Track t) => !t.IsLocal && !string.IsNullOrWhiteSpace(t.Title);

    /// <summary>Downloads songs to keep (skipping the ones that are). <paramref name="name"/>: the playlist they're from.</summary>
    public void Download(IReadOnlyList<Track> tracks, string? name = null)
    {
        var songs = tracks.Where(CanDownload).DistinctBy(t => t.Key).Where(t => !IsDownloaded(t) && !IsDownloading(t)).ToList();
        if (songs.Count == 0)
        {
            if (DownloadsPaused && tracks.Any(IsDownloading))
            {
                ResumeDownloads();
                return;
            }
            Tell(tracks.Any(IsDownloading) ? L.T("Already downloading") : tracks.Any(CanDownload) ? L.T("Already downloaded") : L.T("Nothing here to download"));
            return;
        }
        if (_downloading == null)
        {
            _downloadTotal = _downloadDone = _downloadFailed = _downloadFailedInARow = 0;
            _downloadError = null;
            _downloadSingle = name == null && songs.Count == 1;
            _downloadName = _downloadSingle ? songs[0].Title : name;
            _downloading = new Notice(++_noticeId, NoticeKind.Busy, "", 0);
        }
        else if (_downloadName != name || _downloadSingle)
        {
            _downloadName = null;
            _downloadSingle = false;
        }
        _downloadCancelled = false;
        _downloadTotal += songs.Count;
        foreach (var t in songs)
        {
            _downloadQueue.Enqueue(t);
            _downloadPending.Add(t.Key);
        }
        ResumeDownloads();
    }

    /// <summary>Starts the downloads that are waiting, or goes on after a pause.</summary>
    public void ResumeDownloads()
    {
        if (_downloading == null) return;
        if (DownloadsPaused || _downloadCts is not { IsCancellationRequested: false })
        {
            DownloadsPaused = false;
            _downloadCts = new CancellationTokenSource();
            _downloadFailedInARow = 0;
            foreach (var t in _downloadRetry)
                if (_downloadPending.Add(t.Key)) _downloadQueue.Enqueue(t);
            _downloadFailed -= _downloadRetry.Count;
            _downloadRetry.Clear();
        }
        _downloadPulse.Start();
        ShowDownloading();
        RefreshDownloadState();
        for (var more = Math.Min(DownloadsAtOnce - _downloadWorkers, _downloadQueue.Count); more > 0; more--)
        {
            _downloadWorkers++;
            _ = DownloadNextAsync(_downloadCts.Token);
        }
    }

    /// <summary>Holds the downloads where they are; <see cref="ResumeDownloads"/> goes on with them.</summary>
    public void PauseDownloads()
    {
        if (_downloading is not { } job || DownloadsPaused) return;
        Hold();
        Flash(new Notice(job.Id, NoticeKind.Info, _downloadSingle ? L.T("Download paused") : L.F($"Download paused, {_downloadDone:N0} of {_downloadTotal:N0} songs done"),
            Click: ResumeDownloads, Tip: L.T("Click to go on")), 2.6);
    }

    private void Hold()
    {
        DownloadsPaused = true;
        _downloadCts?.Cancel(); // the songs on their way go back in the queue
        _downloadPulse.Stop();
        RefreshDownloadState();
        // (Whoever calls this says so in the pill, which takes over from the progress.)
    }

    /// <summary>Calls off the downloads of these songs. The ones that are done stay.</summary>
    public void CancelDownloads(IReadOnlyList<Track> tracks)
    {
        var keys = tracks.Select(t => t.Key).ToHashSet();
        var stay = _downloadQueue.Where(t => !keys.Contains(t.Key)).ToList();
        var failed = _downloadRetry.RemoveAll(t => keys.Contains(t.Key));
        _downloadTotal -= _downloadQueue.Count - stay.Count + failed;
        _downloadFailed -= failed;
        _downloadQueue.Clear();
        foreach (var t in stay) _downloadQueue.Enqueue(t);
        foreach (var key in keys) _downloadPending.Remove(key);

        List<string> coming;
        lock (_downloadActive) coming = _downloadActive.Keys.Where(keys.Contains).ToList();
        foreach (var key in coming) _downloadCalledOff.Add(key);
        _downloadCancelled = _downloadPending.Count == 0;
        if (!_downloadCancelled) _downloadName = null; // what's left isn't the whole playlist
        Tell(L.T("Download cancelled"));
        if (coming.Count > 0 && !DownloadsPaused)
        {
            // Lets go of everything that's on its way; what wasn't called off goes straight on.
            _downloadCts?.Cancel();
            if (_downloadQueue.Count > 0) ResumeDownloads();
        }
        else if (_downloadWorkers == 0 && _downloadQueue.Count == 0) DownloadsOver();
        OnDownloadsChanged();
    }

    /// <summary>Takes songs off the queue until it's empty. Runs on the UI thread; the work itself doesn't.</summary>
    private async Task DownloadNextAsync(CancellationToken ct)
    {
        await Task.Yield();
        while (!ct.IsCancellationRequested && _downloadQueue.TryDequeue(out var track))
        {
            lock (_downloadActive) _downloadActive[track.Key] = 0;
            var back = false;
            try
            {
                void Progress(double part) { lock (_downloadActive) if (_downloadActive.ContainsKey(track.Key)) _downloadActive[track.Key] = part; }
                try { await Task.Run(() => _youtube.KeepAsync(track, Progress, ct), ct); }
                catch (Exception e) when (e is not (OperationCanceledException or YoutubeExplode.Exceptions.VideoUnplayableException or IOException))
                {
                    Log.Warn("offline", $"\"{track.Title}\" ({track.YouTubeId}) failed, trying again: {Log.Describe(e)}");
                    await Task.Delay(4000, ct);
                    await Task.Run(() => _youtube.KeepAsync(track, Progress, ct), ct);
                }
                _downloadDone++;
                _downloadFailedInARow = 0;
                if (track.Duration > TimeSpan.Zero) _ = KeepLyricsAsync(track);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                // Cancelled: forgotten. Paused: first in line when it goes on.
                if (_downloadCalledOff.Remove(track.Key)) _downloadTotal--;
                else back = true;
            }
            catch (Exception e)
            {
                Log.Error("offline", $"couldn't download \"{track.Title}\" ({track.YouTubeId})", e);
                _downloadFailed++;
                _downloadError = e;
                _downloadRetry.Add(track);
                // Offline, refused or out of space: the rest would only fail the same way. It waits for you.
                if (++_downloadFailedInARow >= GiveUpAfter && !DownloadsPaused)
                {
                    Hold();
                    var why = Why(e);
                    Flash(new Notice(++_noticeId, NoticeKind.Error, Because(L.F($"Download paused at {_downloadDone:N0} of {_downloadTotal:N0} songs"), why),
                        Click: OpenLog, Tip: L.T("Click to open the log")), 6.5);
                }
            }
            finally
            {
                lock (_downloadActive) _downloadActive.Remove(track.Key);
                if (back)
                {
                    var rest = _downloadQueue.ToList();
                    _downloadQueue.Clear();
                    _downloadQueue.Enqueue(track);
                    foreach (var t in rest) _downloadQueue.Enqueue(t);
                }
                else _downloadPending.Remove(track.Key);
            }
            OnDownloadsChanged();
        }
        _downloadWorkers--;
        // Paused with songs left, it waits. Gone on before this one had let go: its song is waiting again.
        if (_downloadQueue.Count > 0)
        {
            if (!DownloadsPaused) ResumeDownloads();
        }
        else if (_downloadWorkers == 0 && !(DownloadsPaused && _downloadRetry.Count > 0)) DownloadsOver();
    }

    /// <summary>A song that can be played without the internet has its lyrics then too.</summary>
    private async Task KeepLyricsAsync(Track track)
    {
        try { await _lyrics.GetAsync(track, track.Duration, CancellationToken.None); }
        catch (Exception e) { Log.Info("lyrics", $"\"{track.Title}\": {Log.Describe(e)}"); }
    }

    private void DownloadsOver()
    {
        _downloadPulse.Stop();
        DownloadsPaused = false;
        _downloadQueue.Clear();
        _downloadPending.Clear();
        _downloadRetry.Clear();
        _downloadCalledOff.Clear();
        var job = _downloading;
        _downloading = null;
        OnDownloadsChanged();
        if (job == null || _downloadCancelled)
        {
            ShowNotice(); // everything was called off
            return;
        }
        var what = _downloadName is { } n ? $"“{n}”" : _downloadDone == 1 ? L.T("1 song") : L.F($"{_downloadDone:N0} songs");
        if (_downloadFailed > 0)
        {
            var text = _downloadSingle || _downloadTotal == 1 ? L.F($"Couldn't download {(_downloadName != null ? what : L.T("the song"))}")
                : L.F($"{_downloadFailed:N0} of {_downloadTotal:N0} songs couldn't be downloaded");
            var why = _downloadError != null && _downloadFailed == 1 ? Why(_downloadError) : null;
            Flash(new Notice(job.Id, NoticeKind.Error, Because(text, why), Click: OpenLog, Tip: L.T("Click to open the log")), 6.5);
        }
        else
            Flash(new Notice(job.Id, NoticeKind.Done, L.F($"Downloaded {what}")), 2.2);
    }

    /// <summary>Keeps the pill up to date.</summary>
    private void ShowDownloading()
    {
        if (_downloading is not { } job || DownloadsPaused) return;
        double part;
        lock (_downloadActive) part = _downloadActive.Values.Sum();
        var finished = _downloadDone + _downloadFailed;
        var at = Math.Min(finished + 1, _downloadTotal);
        var text = _downloadSingle ? L.F($"Downloading “{_downloadName}”")
            : _downloadName != null ? L.F($"Downloading “{_downloadName}”: {at:N0} of {_downloadTotal:N0}")
            : L.F($"Downloading {at:N0} of {_downloadTotal:N0} songs");
        // Never quite full before it's done: the rest is saying so.
        var progress = Math.Clamp((finished + part) / Math.Max(1, _downloadTotal), 0, 0.99);
        _downloading = job with { Text = text, Progress = progress, Click = PauseDownloads, Tip = L.T("Click to pause") };
        ShowNotice();
    }

    public void RemoveDownloads(IReadOnlyList<Track> tracks)
    {
        var had = tracks.Where(IsDownloaded).ToList();
        if (had.Count == 0) return;
        _youtube.Offline.Remove(had);
        foreach (var t in had) LyricsService.Drop(t);
        OnDownloadsChanged();
        if (ViewIsDownloads) _ = LoadDownloadsAsync();
        if (IsSettingsOpen) _ = MeasureStorageAsync();
        Tell(had.Count == 1 ? L.F($"Removed the download of “{had[0].Title}”") : L.F($"Removed {had.Count:N0} downloads"));
    }

    // ---------------------------------------------------------------- what shows it

    /// <summary>The open page's download button: an arrow, circled while it runs (the circle stands still when it's paused).</summary>
    [ObservableProperty] private DownloadState _viewDownloadState;

    /// <summary>The open page has songs that can be downloaded (your own files are on this PC already).</summary>
    public bool CanDownloadView => HasTracks && !ViewIsLocal;

    partial void OnViewIsLocalChanged(bool value)
    {
        OnPropertyChanged(nameof(CanDownloadView));
        OnPropertyChanged(nameof(OpenPin));
    }

    partial void OnViewIsDownloadsChanged(bool value) => OnPropertyChanged(nameof(OpenPin));

    private void MarkDownloaded(IList? added)
    {
        if (added == null) foreach (var t in Tracks) t.IsDownloaded = IsDownloaded(t);
        else foreach (Track t in added) t.IsDownloaded = IsDownloaded(t);
        OnPropertyChanged(nameof(CanDownloadView));
        RefreshDownloadState();
    }

    private void RefreshDownloadState()
    {
        var songs = Tracks.Where(CanDownload).ToList();
        ViewDownloadState = songs.Any(IsDownloading) ? DownloadsPaused ? DownloadState.Paused : DownloadState.Busy
            : songs.Count > 0 && songs.All(IsDownloaded) ? DownloadState.All
            : DownloadState.None;
    }

    private void OnDownloadsChanged()
    {
        foreach (var t in Tracks) t.IsDownloaded = IsDownloaded(t);
        RefreshDownloadState();
        OnPropertyChanged(nameof(DownloadsSummary));
        OnPropertyChanged(nameof(HasDownloads));
        if (CurrentView == ViewMode.Library) RefreshLibrary();
    }

    /// <summary>Downloads everything on the open page, including what a long playlist is still loading.</summary>
    public async Task DownloadViewAsync()
    {
        var name = ViewTitle;
        var songs = ViewTracks();
        if (_viewMore is { IsCompleted: false } && CurrentCollection is { } source)
        {
            Working(L.F($"Loading “{name}”"));
            try { songs = await FetchCollectionTracksAsync(source); }
            catch (Exception e) { Log.Warn("offline", $"couldn't load all of “{name}”, downloading what's there: {Log.Describe(e)}"); }
            WorkCancelled();
        }
        Download(songs, string.IsNullOrWhiteSpace(name) ? null : name);
    }

    // ---------------------------------------------------------------- the Downloads page, and Settings

    public string DownloadsFolder => OfflineMusic.Dir;
    public bool HasDownloads => _youtube.Offline.Count > 0;
    private string DownloadsCount => _youtube.Offline.Count == 1 ? L.T("1 song") : L.F($"{_youtube.Offline.Count:N0} songs");

    public string DownloadsSummary => HasDownloads
        ? L.F($"{DownloadsCount}, {FormatSize(_youtube.Offline.TotalBytes)} · play without the internet, and stay until you remove them")
        : L.T("None yet. Download a song from its menu, or a whole playlist with the arrow at the top of its page.");

    /// <summary>The open page is your downloads: it has Open folder.</summary>
    [ObservableProperty] private bool _viewIsDownloads;

    [RelayCommand]
    private Task OpenDownloads()
    {
        IsSettingsOpen = false;
        Visit("downloads", OpenDownloads);
        SelectedPlaylist = null;
        return LoadDownloadsAsync();
    }

    private Task LoadDownloadsAsync() => LoadViewAsync(_ =>
    {
        ViewIsDownloads = true;
        ViewDescription = HasDownloads ? "" : DownloadsSummary;
        var tracks = _youtube.Offline.Tracks;
        return Task.FromResult((L.T("Downloads"), $"{_youtube.Offline.Count} songs · offline", tracks.Select(t => t.ImageUrl).FirstOrDefault(u => u != null), tracks));
    });

    [RelayCommand]
    private void OpenDownloadsFolder()
    {
        Directory.CreateDirectory(OfflineMusic.Dir);
        OpenPlace(OfflineMusic.Dir);
    }

    public IReadOnlyList<Track> AllDownloads => _youtube.Offline.Tracks;

    /// <summary>A Library tile's songs, as far as they're known without fetching anything.</summary>
    public IReadOnlyList<Track> KnownTracks(LibraryItem item) => item.Kind switch
    {
        LibraryItemKind.Liked => _liked.Tracks.ToList(),
        LibraryItemKind.UserPlaylist => _library.Find(item.Id!)?.Tracks.ToList() ?? [],
        LibraryItemKind.Saved when item.Saved != null => _library.ImportedTracks(item.Saved.Id) ?? [],
        LibraryItemKind.Downloads => AllDownloads,
        _ => [],
    };
}
