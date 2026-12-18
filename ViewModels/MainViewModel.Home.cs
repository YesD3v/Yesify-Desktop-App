// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>Home: mixes, recommendations and new releases built from what you play (see <see cref="Recommender"/>).</summary>
public sealed partial class MainViewModel
{
    private const string HomeFile = "home.json";

    private readonly ListeningHistory _listening = new();
    private readonly SpotifyArtistService _artists = new();
    private Recommender? _recommender;
    private CancellationTokenSource? _homeCts;
    private Track? _listenTrack;

    /// <summary>Home as it was built, with the rows that are switched off.</summary>
    private HomeData _home = new();

    /// <summary>The rows on screen.</summary>
    public ObservableCollection<HomeSection> HomeSections { get; } = [];

    [ObservableProperty] private bool _isHomeBuilding;
    [ObservableProperty] private string _homeStatus = "";

    public bool IsHomeView => CurrentView == ViewMode.Home;

    /// <summary>Placeholder rows that shimmer while the very first Home is built.</summary>
    public bool ShowHomeSkeleton => IsHomeBuilding && _home.Sections.Count == 0;

    partial void OnIsHomeBuildingChanged(bool value) => OnPropertyChanged(nameof(ShowHomeSkeleton));

    public string Greeting => DateTime.Now.Hour switch
    {
        < 5 => L.T("Good evening"),
        < 12 => L.T("Good morning"),
        < 18 => L.T("Good afternoon"),
        _ => L.T("Good evening"),
    };

    [RelayCommand]
    private void ShowHome()
    {
        Visit("home", () => { ShowHome(); return Task.CompletedTask; });
        _viewCts?.Cancel();
        IsLoading = false;
        CurrentCollection = null;
        CurrentUserPlaylist = null;
        ViewImageUrl = null;
        CurrentView = ViewMode.Home;
        OnPropertyChanged(nameof(Greeting));
        OnStatsChanged();
        // A new day means new mixes.
        if (!IsHomeBuilding && (_home.Sections.Count == 0 || IsHomeFromAnotherDay && _settings.Taste.NewPicks == "daily")) _ = BuildHomeAsync(DaySeed());
    }

    private bool IsHomeFromAnotherDay => _home.BuiltUtc.ToLocalTime().Date != DateTime.Now.Date;

    /// <summary>Shows the last Home right away; builds a new one if it's from another day (or whenever Settings says).</summary>
    private void LoadHome()
    {
        var saved = Storage.Load<HomeData>(HomeFile);
        // From an older Yesify, or its mix covers are gone (the cache was cleared): build it again.
        var stale = saved.Version < HomeData.CurrentVersion
                    || saved.Sections.SelectMany(s => s.Items).Any(i => i.Kind == HomeItemKind.Mix && i.ImageUrl is { } u
                                                                        && !u.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !File.Exists(u));
        saved.Sections.RemoveAll(s => s.KeptTitle == "Community playlists for you");
        ShowHomeData(saved);
        _picksBy = PicksBy;
        var picks = _settings.Taste.NewPicks;
        if (stale || saved.Sections.Count == 0 || picks == "daily" && IsHomeFromAnotherDay) _ = BuildHomeAsync(DaySeed());
        else if (picks == "start") _ = BuildHomeAsync(Random.Shared.Next());
        _ = LearnStylesLaterAsync();
    }

    /// <summary>Once everything has settled after the start.</summary>
    private async Task LearnStylesLaterAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(25));
        await LearnStylesAsync();
    }

    [RelayCommand]
    private Task RefreshHome() => BuildHomeAsync(Random.Shared.Next());

    private static int DaySeed() => DateTime.Now.Date.GetHashCode();

    /// <param name="quietly">In place: you may be in the middle of the page.</param>
    private async Task BuildHomeAsync(int seed, bool quietly = false)
    {
        _homeCts?.Cancel();
        var cts = _homeCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        IsHomeBuilding = true;
        if (_home.Sections.Count == 0) HomeStatus = ""; // the skeleton shows it's on its way
        try
        {
            _recommender ??= new Recommender(_artists, TypesOfMusic);
            var history = _listening.Events.ToList();
            var liked = _liked.Tracks.ToList();
            var library = _library.AllTracks([]).ToList();
            var rules = TasteRules();
            _picksBy = PicksBy;
            var home = await Task.Run(() => _recommender.BuildAsync(history, liked, library, seed, rules, cts.Token), cts.Token);

            // Popular songs past an artist's top five come without covers; fill them in before showing.
            var songs = home.Sections.SelectMany(s => s.Items).SelectMany(i => i.Tracks ?? []).Distinct().ToList();
            await _covers.FillAsync(songs, cts.Token);
            foreach (var item in home.Sections.SelectMany(s => s.Items))
            {
                if (item.Kind == HomeItemKind.Track && item.Tracks != null) item.ImageUrl = item.Tracks[item.Index].ImageUrl;
                else if (item.ImageUrl == null) item.ImageUrl = item.Tracks?.Select(t => t.ImageUrl).FirstOrDefault(u => u != null);
            }

            await MixCovers.FillAsync(home.Sections.SelectMany(s => s.Items).ToList(), cts.Token);

            if (cts.IsCancellationRequested) return;
            ShowHomeData(home, quietly: quietly);
            SaveHome();
            if (_explore != null) _ = ArrangeExploreAsync(); // artists like yours may be others now
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Fail(L.T("Couldn't refresh Home"), ex, "home");
            if (_home.Sections.Count == 0) HomeStatus = L.T("Home couldn't be put together right now. Try again in a moment with the round arrow.");
        }
        finally
        {
            if (_homeCts == cts)
            {
                IsHomeBuilding = false;
                if (HomeSections.Count == 0 && HomeStatus.Length == 0) HomeStatus = EmptyHome;
            }
        }
    }

    /// <summary>Why there's nothing on Home.</summary>
    private string EmptyHome =>
        _home.Sections.Count > 0 ? L.T("Every row of Home is switched off. They're in Settings, under Recommendations.")
        : _settings.Taste is { UsePlays: false, UseLiked: false, UsePlaylists: false } ? L.T("Home has nothing to go by. In Settings, Recommendations, switch something on under “Learns from”.")
        : L.T("Play or like a few songs (or import a playlist) and Home fills up with mixes and songs picked for you.");

    /// <param name="redraw">Build every row again, even if they're the same ones (their covers changed).</param>
    /// <param name="quietly">Row by row, so the page stays where it's scrolled to; otherwise they all fade in.</param>
    private void ShowHomeData(HomeData home, bool redraw = false, bool quietly = false)
    {
        _home = home;
        var rows = home.Sections.Where(s => !_settings.Taste.HiddenRows.Contains(s.KeptTitle)).ToList();
        if (ReleaseRow() is { } releases && !_settings.Taste.HiddenRows.Contains(releases.KeptTitle)) rows.Insert(Math.Min(1, rows.Count), releases);
        for (var i = 0; i < rows.Count; i++) rows[i].IsBelow = i >= 2;
        if (quietly && HomeSections.Count > 0)
        {
            for (var i = 0; i < rows.Count; i++)
                if (i >= HomeSections.Count) HomeSections.Add(rows[i]);
                else if (!ReferenceEquals(HomeSections[i], rows[i])) HomeSections[i] = rows[i];
            while (HomeSections.Count > rows.Count) HomeSections.RemoveAt(HomeSections.Count - 1);
        }
        else if (redraw || !rows.SequenceEqual(HomeSections))
        {
            HomeSections.Clear();
            foreach (var s in rows) HomeSections.Add(s);
        }
        OnPropertyChanged(nameof(ShowHomeSkeleton));
        HomeStatus = rows.Count > 0 || IsHomeBuilding ? "" : EmptyHome;
    }

    /// <summary>(Copies of the lists: it's written in the background, while these may change.)</summary>
    private void SaveHome() => Storage.SaveInBackground(HomeFile, new HomeData
    {
        BuiltUtc = _home.BuiltUtc, Version = HomeData.CurrentVersion, Fresh = [.. _home.Fresh], Similar = [.. _home.Similar],
        Sections = _home.Sections.Select(s => new HomeSection { KeptTitle = s.KeptTitle, KeptSubtitle = s.KeptSubtitle, Items = [.. s.Items], MoreId = s.MoreId, MoreParams = s.MoreParams, Wrap = s.Wrap }).ToList(),
    });

    [RelayCommand]
    private Task OpenHomeItem(HomeItem? item)
    {
        switch (item?.Kind)
        {
            case HomeItemKind.Mix when item.Tracks != null:
                Visit("mix:" + item.Title, () => OpenHomeItem(item));
                SelectedPlaylist = null;
                return LoadViewAsync(_ =>
                {
                    ViewDescription = item.Description;
                    return Task.FromResult((item.Title, $"{item.Subtitle} · {item.Tracks.Count} songs", item.ImageUrl, item.Tracks.ToList()));
                });
            case HomeItemKind.Album when item.Id != null:
                SelectedPlaylist = null;
                return OpenSpotifyCollectionAsync("album", item.Id);
            case HomeItemKind.Artist when item.Id != null:
                return OpenArtistAsync(item.Id, item.Title);
            case HomeItemKind.Track when item.Tracks != null:
                StartContext(item.Tracks.ToList(), item.Index, picked: IsHomeView);
                break;
            case HomeItemKind.NamedAlbum:
                return OpenNamedAlbumAsync(item);
            case HomeItemKind.MusicAlbum when item.Id != null:
                return OpenMusicAlbumAsync(item.Id);
            case HomeItemKind.MusicArtist when item.Id != null:
                return OpenMusicArtistAsync(item.Id);
            case HomeItemKind.MusicPlaylist when item.Id != null:
                return OpenMusicPlaylistAsync(item.Id, cover: item.ImageUrl);
            case HomeItemKind.MusicCategory when item.Id != null:
                return OpenMusicBrowseAsync(item.Id, item.Params, item.Title);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// The songs behind a Home tile, without opening it: the song itself, a mix's songs, an album's songs
    /// or an artist's popular songs (those two are fetched). Null if they couldn't be loaded.
    /// </summary>
    public async Task<List<Track>?> HomeItemTracksAsync(HomeItem item)
    {
        try
        {
            switch (item.Kind)
            {
                case HomeItemKind.Track when item.Tracks != null && item.Index < item.Tracks.Count:
                    return [item.Tracks[item.Index]];
                case HomeItemKind.Mix when item.Tracks != null:
                    return item.Tracks.ToList();
                case HomeItemKind.Album when item.Id != null:
                    Working(L.F($"Loading “{item.Title}”"));
                    var album = (await _spotify.GetAsync("album", item.Id, CancellationToken.None)).Tracks;
                    WorkCancelled();
                    return album;
                case HomeItemKind.MusicAlbum or HomeItemKind.MusicPlaylist or HomeItemKind.MusicArtist or HomeItemKind.NamedAlbum:
                    Working(L.F($"Loading “{item.Title}”"));
                    var music = await MusicItemTracksAsync(item);
                    WorkCancelled();
                    return music;
                case HomeItemKind.Artist when item.Id != null:
                    Working(L.F($"Loading “{item.Title}”"));
                    var page = await _artists.GetArtistAsync(item.Id, CancellationToken.None)
                               ?? throw new InvalidOperationException("Spotify didn't answer");
                    var songs = page.TopTracks.Select(t => t.ToTrack()).ToList();
                    await _covers.FillAsync(songs, CancellationToken.None);
                    WorkCancelled();
                    return songs;
            }
        }
        catch (Exception ex)
        {
            Fail(L.F($"Couldn't load “{item.Title}”"), ex, "home");
        }
        return null;
    }

    /// <summary>
    /// A Spotify artist from Home: opens their full YouTube Music page (top songs, albums, singles, videos,
    /// similar artists), or Spotify's popular songs if YouTube Music doesn't have them.
    /// </summary>
    private Task OpenArtistAsync(string id, string name) => OpenMusicPageAsync("spotify-artist:" + id, async ct =>
    {
        try
        {
            if (await _music.FindArtistAsync(name, ct) is { Id: { } channel } found &&
                new string(found.Title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()) ==
                new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()))
                return await _music.ArtistAsync(channel, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { /* Spotify's page below */ }

        var page = await _artists.GetArtistAsync(id, ct) ?? throw new InvalidOperationException("Couldn't load that artist.");
        var result = new MusicPage
        {
            Title = page.Name,
            Subtitle = page.MonthlyListeners > 0 ? $"{page.MonthlyListeners:N0} monthly listeners" : "Artist",
            ImageUrl = page.ImageUrl,
            SongsTitle = "Popular",
            Description = page.Related.Count > 0 ? L.F($"Fans also like {string.Join(", ", page.Related.Take(6).Select(r => r.Name))}") : "",
        };
        result.Songs.AddRange(page.TopTracks.Select(t => t.ToTrack()));
        return result;
    });

    // ---------------------------------------------------------------- listening history

    /// <summary>Saves how far the song that was playing got (a full listen or a skip) for Home.</summary>
    private void RecordListen()
    {
        if (_listenTrack is not { } track) return;
        _listenTrack = null;
        if (_player.HasTrack)
        {
            _listening.Record(track, _player.Position, _player.Duration);
            OnStatsChanged();
        }
    }

    // ---------------------------------------------------------------- not interested

    /// <summary>What's on each row of Home, to put it back.</summary>
    private sealed record HomeBefore(HomeData Home, List<HomeSection> Sections, List<HomeItem> Fresh, List<(HomeSection Row, List<(HomeItem Item, List<Track>? Songs, int Index)> Items)> Rows);

    private HomeBefore RememberHome() =>
        new(_home, [.. _home.Sections], [.. _home.Fresh], _home.Sections.Select(s => (s, s.Items.Select(i => (i, i.Tracks, i.Index)).ToList())).ToList());

    private void PutHomeBack(HomeBefore before)
    {
        if (!ReferenceEquals(before.Home, _home)) return; // it's been made anew since
        foreach (var (row, items) in before.Rows)
        {
            foreach (var (item, songs, index) in items) (item.Tracks, item.Index) = (songs, index);
            SetRow(row, items.Select(i => i.Item).ToList());
        }
        _home.Sections.Clear();
        _home.Sections.AddRange(before.Sections);
        _home.Fresh.Clear();
        _home.Fresh.AddRange(before.Fresh);
        ShowHomeData(_home);
        SaveHome();
    }

    /// <summary>Takes what was turned down off Home: its tiles, and its songs out of the mixes. The rows stay where they were scrolled to.</summary>
    private void DropFromHome()
    {
        var rules = _notInterested.Current;
        foreach (var row in _home.Sections.Where(s => s.KeptTitle != "Recently played")) // (what you played is history, so it stays)
        {
            var keep = row.Items.Where(i => !rules.Rejects(i)).ToList();
            foreach (var mix in keep.Where(i => i.Kind == HomeItemKind.Mix && i.Tracks?.Any(rules.Rejects) == true))
                mix.Tracks = mix.Tracks!.Where(t => !rules.Rejects(t)).ToList();
            keep.RemoveAll(i => i.Kind == HomeItemKind.Mix && i.Tracks?.Count < 5);
            if (keep.Count == row.Items.Count) continue;
            // Song tiles play on through their row: without the ones that are gone.
            if (keep.Count > 0 && keep.All(i => i.Kind == HomeItemKind.Track && i.Tracks != null && i.Index < i.Tracks.Count))
            {
                var songs = keep.Select(i => i.Tracks![i.Index]).ToList();
                for (var i = 0; i < keep.Count; i++) (keep[i].Tracks, keep[i].Index) = (songs, i);
            }
            SetRow(row, keep);
        }
        _home.Sections.RemoveAll(s => s.Items.Count == 0);
        _home.Fresh.RemoveAll(rules.Rejects);
        ShowHomeData(_home);
        SaveHome();
    }

    /// <summary>Changes what's in a row, touching only the tiles that differ.</summary>
    private static void SetRow(HomeSection row, List<HomeItem> items)
    {
        row.Items.Clear();
        row.Items.AddRange(items);
        var shown = row.Shown;
        for (var i = shown.Count - 1; i >= 0; i--)
            if (!items.Contains(shown[i])) shown.RemoveAt(i);
        for (var i = 0; i < items.Count; i++)
            if (i >= shown.Count || !ReferenceEquals(shown[i], items[i])) shown.Insert(i, items[i]);
    }

    // ---------------------------------------------------------------- landing page stats

    public bool HasListeningStats => _listening.Stats.Songs.Count > 0;

    /// <summary>"1,284 songs"</summary>
    public string StatsSongsText => _listening.Stats.Songs.Count == 1 ? L.T("1 song") : L.F($"{_listening.Stats.Songs.Count:N0} songs");

    /// <summary>"86h of music" (minutes while it's under an hour).</summary>
    public string StatsHoursText
    {
        get
        {
            var h = _listening.Stats.Seconds / 3600;
            if (h < 1) return L.F($"{Math.Max(0, (int)Math.Round(h * 60))} min of music");
            return h < 10 ? L.F($"{h:0.#}h of music") : L.F($"{h:N0}h of music");
        }
    }

    /// <summary>Since when, how many plays, and who you've been playing most lately.</summary>
    public string StatsDetail
    {
        get
        {
            var stats = _listening.Stats;
            if (stats.Songs.Count == 0) return L.T("Play something and your listening adds up here.");
            var parts = new List<string> { L.F($"Since {stats.Since.ToLocalTime():MMMM yyyy}"), stats.Plays == 1 ? L.T("1 play") : L.F($"{stats.Plays:N0} plays") };
            var month = DateTime.UtcNow.AddDays(-30);
            var top = _listening.Events.Where(e => e.AtUtc >= month)
                .GroupBy(e => e.Artist.Split(',')[0].Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: g.First().Artist.Split(',')[0].Trim(), Seconds: g.Sum(e => e.Seconds)))
                .Where(a => a.Name.Length > 0)
                .OrderByDescending(a => a.Seconds).FirstOrDefault();
            if (top.Name != null) parts.Add(L.F($"On repeat: {top.Name}"));
            return string.Join("  ·  ", parts);
        }
    }

    private void OnStatsChanged()
    {
        OnPropertyChanged(nameof(HasListeningStats));
        OnPropertyChanged(nameof(StatsSongsText));
        OnPropertyChanged(nameof(StatsHoursText));
        OnPropertyChanged(nameof(StatsDetail));
    }

    /// <summary>The visualizer's levels: what's playing right now (false when nothing is).</summary>
    public bool ReadSpectrum(float[] bands) => _player.ReadSpectrum(bands);

    [RelayCommand]
    private void ClearListeningHistory()
    {
        _listening.Clear();
        Tell(L.T("Listening history cleared"));
        _ = BuildHomeAsync(DaySeed());
    }
}
