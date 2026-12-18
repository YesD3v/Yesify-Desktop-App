// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>A song that could be the one that was imported.</summary>
public sealed partial class MatchChoice(SongMatch match, Track wanted) : ObservableObject
{
    public SongMatch Match => match;
    public string Title => match.Title;
    public string? ImageUrl => match.ImageUrl;
    public string Line
    {
        get
        {
            var length = match.Duration is { } d ? Track.Format(d) : "";
            var apart = match.Duration is { } at && wanted.Duration > TimeSpan.Zero ? Math.Round((at - wanted.Duration).TotalSeconds) : 0;
            if (Math.Abs(apart) >= 2) length += " " + (apart > 0 ? L.F($"({apart:0} s longer)") : L.F($"({-apart:0} s shorter)"));
            return string.Join(" · ", new[] { match.Artists, length, match.IsExplicit == true ? L.T("explicit") : "", match.FromMusic ? "" : L.T("video") }.Where(x => x.Length > 0));
        }
    }

    /// <summary>The one that plays for this song.</summary>
    [ObservableProperty] private bool _isPicked;
}

/// <summary>An imported song Yesify isn't sure it found.</summary>
public sealed partial class DoubtfulSong : ObservableObject
{
    public required Track Track { get; init; }
    public required string Doubt { get; init; }
    public ObservableCollection<MatchChoice> Choices { get; } = [];
    public string Line => string.Join(" · ", new[] { Track.Artist, Track.DurationText }.Where(x => x.Length > 0));
    /// <summary>"It's right", or (when nothing was found) to leave it at that.</summary>
    public string KeepText => Choices.Any(c => c.IsPicked) ? L.T("It's right") : L.T("Leave it");
    /// <summary>It has been looked at: it folds up.</summary>
    [ObservableProperty] private bool _isSettled;
}

/// <summary>
/// After an import: songs from other apps have to be found on YouTube, and some finds are doubtful (a live version,
/// another length, only a video). Those are listed so the right one can be picked; the pick is kept for good.
/// </summary>
public sealed partial class MainViewModel
{
    private const int MostChecked = 400; // by itself, after an import

    public ObservableCollection<DoubtfulSong> Doubtful { get; } = [];

    [ObservableProperty] private bool _isReviewOpen;
    [ObservableProperty] private string _reviewNote = "";
    [ObservableProperty] private bool _isReviewLooking;
    private CancellationTokenSource? _reviewCts;

    private static bool NeedsMatch(Track t) => !t.IsLocal && (t.SpotifyId != null || t.YouTubeId == null) && !string.IsNullOrWhiteSpace(t.Title);

    /// <summary>Songs on this page were found by searching, so they could be the wrong ones.</summary>
    public static bool CanReview(IEnumerable<Track> tracks) => tracks.Any(NeedsMatch);

    [RelayCommand]
    private void CloseReview()
    {
        IsReviewOpen = false;
        if (IsReviewLooking) _reviewCts?.Cancel(); // only looked up for this panel
        StopListening();
    }

    /// <summary>Looks the songs up one after the other. With doubts, a notice offers to go through them.</summary>
    /// <param name="quietly">After an import: only says something if there's a reason to.</param>
    public async Task CheckMatchesAsync(string name, IReadOnlyList<Track> tracks, bool quietly)
    {
        var songs = tracks.Where(NeedsMatch).DistinctBy(t => t.Key).ToList();
        if (quietly) songs = songs.Take(MostChecked).ToList();
        if (songs.Count == 0)
        {
            if (!quietly) Tell(L.T("Nothing to check: these songs come straight from YouTube Music"));
            return;
        }
        _reviewCts?.Cancel();
        var cts = _reviewCts = new CancellationTokenSource();
        var found = new List<DoubtfulSong>();
        List<Track> missing = [], there = [];
        var done = 0;
        var failures = 0;
        if (!quietly) Working(L.F($"Checking “{name}”"), 0, cts.Cancel, L.T("Click to stop"));
        try
        {
            using var gate = new SemaphoreSlim(quietly ? 2 : 4);
            await Task.WhenAll(songs.Select(async track =>
            {
                await gate.WaitAsync(cts.Token);
                try
                {
                    var (pick, doubt, all) = await Task.Run(() => _youtube.ReviewAsync(track, cts.Token), cts.Token);
                    if (doubt != null) found.Add(Doubt(track, pick, doubt, all));
                    if (pick == null && doubt != null) missing.Add(track); // nothing found: only what comes closest
                    else if (pick != null) there.Add(track);
                    if (quietly) await Task.Delay(150, cts.Token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    Log.Info("import", $"\"{track.Title}\": {Log.Describe(e)}");
                    if (++failures > 8 && failures > done / 2) cts.Cancel(); // no connection
                }
                finally
                {
                    done++;
                    gate.Release();
                    if (!quietly && !cts.IsCancellationRequested) Working(L.F($"Checking “{name}”: {done:N0} of {songs.Count:N0} songs"), done / (double)songs.Count, cts.Cancel, L.T("Click to stop"));
                }
            }));
        }
        catch (OperationCanceledException)
        {
            if (!quietly && _reviewCts == cts) WorkCancelled();
            return;
        }
        if (_reviewCts != cts) return;
        if (!quietly) WorkCancelled();
        NoteMissing(missing.OrderBy(songs.IndexOf).ToList(), there, name);
        if (found.Count == 0)
        {
            if (!quietly) Tell(L.F($"All {songs.Count:N0} songs look right"));
            return;
        }
        Doubtful.Clear();
        foreach (var d in found.OrderBy(d => songs.IndexOf(d.Track))) Doubtful.Add(d);
        ReviewNote = found.Count == 1 ? L.F($"1 of the {songs.Count:N0} songs in “{name}” may not be the right one.") : L.F($"{found.Count:N0} of the {songs.Count:N0} songs in “{name}” may not be the right ones.");
        if (missing.Count > 0) ReviewNote += " " + (missing.Count == 1 ? L.T("1 wasn't found at all: it's also kept in Settings, Import.") : L.F($"{missing.Count:N0} weren't found at all: they're also kept in Settings, Import."));
        if (quietly) Offer(found.Count == 1 ? L.T("1 imported song may be the wrong one. Check it?") : L.F($"{found.Count:N0} imported songs may be the wrong ones. Check them?"), OpenReview, L.T("Click to listen and pick"));
        else OpenReview();
    }

    private void OpenReview()
    {
        if (Doubtful.Count == 0) return;
        IsSettingsOpen = IsSearchOpen = false;
        IsReviewOpen = true;
    }

    private static DoubtfulSong Doubt(Track track, SongMatch? pick, string why, List<SongMatch> all)
    {
        var song = new DoubtfulSong { Track = track, Doubt = why };
        foreach (var m in all.Take(5)) song.Choices.Add(new MatchChoice(m, track) { IsPicked = m.VideoId == pick?.VideoId });
        return song;
    }

    /// <summary>"Wrong Song?": the others it could be, for one song.</summary>
    public async Task FindAnotherAsync(Track track)
    {
        _reviewCts?.Cancel();
        var cts = _reviewCts = new CancellationTokenSource();
        Doubtful.Clear();
        ReviewNote = L.T("Listen to the others, and pick the one that should play.");
        IsReviewLooking = true;
        IsSettingsOpen = IsSearchOpen = false;
        IsReviewOpen = true;
        try
        {
            var (pick, why, all) = await Task.Run(() => _youtube.ReviewAsync(track, cts.Token, all: true), cts.Token);
            if (_reviewCts == cts) Doubtful.Add(Doubt(track, pick, why ?? "", all));
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            IsReviewOpen = false;
            Fail(L.T("Couldn't look for other versions"), e, "import");
        }
        finally { if (_reviewCts == cts) IsReviewLooking = false; }
    }

    // ---------------------------------------------------------------- picking

    /// <summary>This is the one: from now on it plays for the song, in every playlist.</summary>
    [RelayCommand]
    private void PickMatch(MatchChoice? choice)
    {
        if (choice == null || Doubtful.FirstOrDefault(d => d.Choices.Contains(choice)) is not { } song) return;
        var changed = !choice.IsPicked;
        foreach (var c in song.Choices) c.IsPicked = c == choice;
        if (changed)
        {
            var id = choice.Match.VideoId;
            _songPrefs.Change(song.Track, p => p.Video = id);
            _youtube.Forget(song.Track);
            song.Track.YouTubeId = null;
            foreach (var t in Tracks.Concat(_context).Concat(_upNext)) if (t.Key == song.Track.Key) t.YouTubeId = null;
            if (IsDownloaded(song.Track))
            {
                // The wrong one was downloaded: the right one takes its place.
                _youtube.Offline.Remove([song.Track]);
                Download([song.Track]);
            }
            if (CurrentTrack?.Key == song.Track.Key) _ = PlayTrackAsync(CurrentTrack);
        }
        SettleMatch(song);
    }

    /// <summary>It was right after all.</summary>
    [RelayCommand]
    private void KeepMatch(DoubtfulSong? song)
    {
        if (song == null) return;
        if (song.Choices.FirstOrDefault(c => c.IsPicked) is { } right) _songPrefs.Change(song.Track, p => p.Video = right.Match.VideoId); // and it isn't asked about again
        SettleMatch(song);
    }

    private void SettleMatch(DoubtfulSong song)
    {
        song.IsSettled = true;
        if (song.Choices.Any(c => c.IsPicked) && DropMissing(song.Track)) MissingChanged(); // it has a song now
        if (!Doubtful.All(d => d.IsSettled)) return;
        IsReviewOpen = false;
        StopListening();
        Tell(Doubtful.Count == 1 ? L.T("That’s settled") : L.T("All checked"));
    }

    private Track? _listeningTo;

    /// <summary>Plays one of the choices, without touching the queue: it goes on from there afterwards.</summary>
    [RelayCommand]
    private void ListenToMatch(MatchChoice? choice)
    {
        if (choice == null) return;
        var m = choice.Match;
        _listeningTo = new Track { Title = m.Title, Artist = m.Artists, Album = "YouTube", YouTubeId = m.VideoId, Duration = m.Duration ?? TimeSpan.Zero, ImageUrl = m.ImageUrl };
        _ = PlayTrackAsync(_listeningTo);
    }

    private void StopListening()
    {
        if (_listeningTo != null && ReferenceEquals(CurrentTrack, _listeningTo) && _player.IsPlaying) TogglePlay();
        _listeningTo = null;
    }
}
