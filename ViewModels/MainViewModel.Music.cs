// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// YouTube Music: artist, album, playlist and genre pages, radio, "Go to artist / album", and Back through
/// everything you opened.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly YouTubeMusicService _music = new();

    // ================================================================ extras on a song page

    /// <summary>Rows of tiles under the songs (an artist's albums, an album's other versions, search results).</summary>
    public ObservableCollection<HomeSection> ViewSections { get; } = [];

    /// <summary>Label over the songs when they're only part of the page ("Top songs").</summary>
    [ObservableProperty] private string _viewSongsTitle = "";

    /// <summary>The playlist with all of an artist's songs.</summary>
    [ObservableProperty] private string? _viewAllSongsId;

    /// <summary>The open page is an artist's: the songs are in a shelf that goes on sideways, not in the list.</summary>
    [ObservableProperty] private bool _viewIsArtist;

    private SongShelf? _artistShelf;
    private string _artistName = "";

    /// <summary>The open artist's songs, the most played first.</summary>
    public SongShelf ArtistShelf => _artistShelf ??= new(ArtistNote);

    /// <summary>On an artist's own page their name says nothing: who else is on the song, or its album, and how often it was played.</summary>
    private string ArtistNote(Track t)
    {
        var others = NotInterestedService.SplitArtists(t.Artist).Where(a => !a.Equals(_artistName, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
        var first = others.Count > 0 ? L.F($"With {string.Join(", ", others)}") : t.Album;
        return string.Join(" · ", new[] { first, L.Facts(t.Plays) }.Where(x => x.Length > 0));
    }

    /// <summary>The open page is an artist's: it has a Mix.</summary>
    [ObservableProperty] private bool _hasViewRadio;
    private MusicPage? _viewArtist;

    private void ResetViewExtras()
    {
        ViewSections.Clear();
        ViewSongsTitle = "";
        ViewAllSongsId = null;
        HasViewRadio = false;
        _viewArtist = null;
        ViewIsArtist = false;
        ShowArtist(null);
        ArtistShelf.Clear();
        ViewArtistImage = null;
        ResetSongOrder();
    }

    // ================================================================ back

    private readonly List<(string Key, Func<Task> Open)> _back = [];
    private Func<Task>? _here;
    private string _hereKey = "home";
    private bool _goingBack;

    public bool CanGoBack => _back.Count > 0;

    /// <summary>Which page is open. It changes the moment another one is asked for, and not when the same one reloads.</summary>
    public string PageKey => _hereKey;

    // Pages gone back from. Opening something new forgets them, like a browser.
    private readonly List<(string Key, Func<Task> Open)> _forward = [];
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Called first thing by everything that opens a page: remembers where you were, for Back.</summary>
    private void Visit(string key, Func<Task> open)
    {
        if (key == _hereKey && _here != null) { _here = open; return; } // the same page again (a refresh)
        if (!_goingBack)
        {
            _back.Add((_hereKey, _here ?? (() => { ShowHome(); return Task.CompletedTask; })));
            if (_back.Count > 50) _back.RemoveAt(0);
            if (!_goingForward) _forward.Clear();
        }
        _here = open;
        _hereKey = key;
        OnPropertyChanged(nameof(PageKey));
        OnPropertyChanged(nameof(OpenPin));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    [RelayCommand]
    private void GoBack()
    {
        if (_back.Count == 0) return;
        var (_, open) = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        _forward.Add((_hereKey, _here ?? (() => { ShowHome(); return Task.CompletedTask; })));
        _goingBack = true;
        try { _ = open(); }
        finally { _goingBack = false; }
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    private bool _goingForward;

    [RelayCommand]
    private void GoForward()
    {
        if (_forward.Count == 0) return;
        var (_, open) = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        _goingForward = true; // (the page being left goes into Back as usual)
        try { _ = open(); }
        finally { _goingForward = false; }
        OnPropertyChanged(nameof(CanGoForward));
    }

    // ================================================================ pages

    /// <summary>Opens a YouTube Music page as a song list with rows of tiles under it.</summary>
    private Task OpenMusicPageAsync(string key, Func<CancellationToken, Task<MusicPage>> load)
    {
        Visit(key, () => OpenMusicPageAsync(key, load));
        SelectedPlaylist = null;
        return LoadViewAsync(async ct =>
        {
            var page = await load(ct);
            ct.ThrowIfCancellationRequested();
            CurrentCollection = page.Collection;
            ViewDescription = page.Description;
            ViewSongsTitle = page.Songs.Count > 0 ? L.T(page.SongsTitle) : "";
            ViewAllSongsId = page.AllSongsId;
            HasViewRadio = page.RadioPlaylistId != null || page.RadioVideoId != null;
            _viewArtist = HasViewRadio ? page : null;
            var songs = page.AllSongs.Count > 0 ? page.AllSongs : page.Songs;
            ViewIsArtist = page.IsArtist && songs.Count > 0;
            if (ViewIsArtist)
            {
                _artistName = page.Title;
                foreach (var t in songs) Mark(t);
                ArtistShelf.Show(songs);
            }
            ShowArtist(page.IsArtist ? page : null);
            if (page.BannerUrl != null) ViewDescription = ""; // it's in About
            // The first rows come with the page; the rest (below the fold) are added once it has faded in,
            // one per idle moment, so building them never makes the entrance or scrolling stutter.
            var rows = page.Sections;
            foreach (var s in rows.Take(2)) ViewSections.Add(s);
            if (rows.Count > 2) _ = AddRowsLaterAsync(rows.Skip(2).ToList(), ct);
            var subtitle = page.Subtitle;
            if (page.Collection != null && page.Songs.Count > 0 && !subtitle.Contains("song"))
                subtitle = string.Join(" · ", new[] { subtitle, $"{page.Songs.Count} songs" }.Where(x => x.Length > 0));
            return (page.Title, subtitle, page.ImageUrl, songs);
        });
    }

    private async Task AddRowsLaterAsync(List<HomeSection> rows, CancellationToken ct)
    {
        try
        {
            await Task.Delay(450, ct);
            foreach (var s in rows)
            {
                if (ct.IsCancellationRequested) return;
                s.IsBelow = true;
                ViewSections.Add(s);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException) { }
    }

    public Task OpenMusicArtistAsync(string channelId) =>
        OpenMusicPageAsync("artist:" + channelId, ct => _music.ArtistAsync(channelId, ct));

    public Task OpenMusicAlbumAsync(string browseId) =>
        OpenMusicPageAsync("album:" + browseId, ct => _music.AlbumAsync(browseId, ct));

    /// <param name="cover">The cover its tile shows, if Yesify drew it (the playlist's own page may not say it's a chart).</param>
    public Task OpenMusicPlaylistAsync(string browseId, string? title = null, string? cover = null) =>
        OpenMusicPageAsync("playlist:" + browseId, async ct =>
        {
            var page = await _music.PlaylistAsync(browseId, ct);
            if (title != null) page.Title = title;
            if (cover != null && MixCovers.IsOwn(cover))
            {
                page.ImageUrl = cover;
                if (page.Collection is { } c) page.Collection = new PlaylistInfo { Id = c.Id, Name = c.Name, Owner = c.Owner, Kind = c.Kind, ImageUrl = cover };
            }
            return page;
        });

    /// <summary>A page of rows: a genre, an artist's discography, everything in a row.</summary>
    public Task OpenMusicBrowseAsync(string browseId, string? @params, string title)
    {
        if (browseId.StartsWith("VL")) return OpenMusicPlaylistAsync(browseId, title.Length > 0 && CurrentView == ViewMode.Collection && ViewIsArtist ? $"{ViewTitle}: {title.ToLowerInvariant()}" : null);
        if (browseId.StartsWith("MPREb")) return OpenMusicAlbumAsync(browseId);
        if (@params == null && browseId.StartsWith("UC")) return OpenMusicArtistAsync(browseId);
        return OpenMusicPageAsync($"browse:{browseId}:{@params}", async ct =>
        {
            var page = await _music.BrowseAsync(browseId, @params, ct);
            if (page.Title.Length == 0) page.Title = title;
            else if (title.Length > 0 && title != page.Title) page.Subtitle = title; // "Kanye West" · "Albums"
            // A single row on its own page shows every tile.
            if (page.Sections.Count == 1 && !page.Sections[0].Wrap)
            {
                var only = page.Sections[0];
                page.Sections[0] = new HomeSection { KeptTitle = only.Title == page.Title ? "" : only.KeptTitle, Items = only.Items, Wrap = true };
            }
            if (page.Subtitle.Length == 0) page.Title = L.T(page.Title); // a mood or a genre
            return page;
        });
    }

    [RelayCommand]
    private Task OpenSectionMore(HomeSection? section) =>
        section?.MoreId is { } id ? OpenMusicBrowseAsync(id, section.MoreParams, section.Title) : Task.CompletedTask;

    /// <summary>An artist's songs as a list, to search and sort.</summary>
    [RelayCommand]
    private Task OpenAllSongs() =>
        ViewAllSongsId is { } id ? OpenMusicPlaylistAsync(id, L.F($"{ViewTitle}: all songs")) : Task.CompletedTask;

    // ================================================================ rows and shelves that go on

    /// <summary>The end of a row is near: adds the rest of it.</summary>
    public async Task FillSectionAsync(HomeSection row)
    {
        if (row.MoreId is not { } id || row.IsFilled || row.Wrap || row.Items.Count == 0) return;
        row.IsFilled = true; // asked for, once
        try
        {
            if (row.Items[0] is { Kind: HomeItemKind.Track, Tracks: { } songs })
            {
                var more = id.StartsWith("VL", StringComparison.Ordinal)
                    ? (await _music.PlaylistAsync(id, CancellationToken.None, max: 100)).Songs
                    : (await _music.BrowseAsync(id, row.MoreParams, CancellationToken.None)).Sections.SelectMany(s => s.Items)
                        .Where(i => i.Kind == HomeItemKind.Track && i.Tracks != null).Select(i => i.Tracks![i.Index]).ToList();
                var have = songs.Select(t => t.YouTubeId ?? t.Key).ToHashSet();
                foreach (var t in more.Where(t => have.Add(t.YouTubeId ?? t.Key)))
                {
                    songs.Add(t); // the tiles share it: playing one goes on through the new ones
                    Add(new HomeItem { Kind = HomeItemKind.Track, Title = t.Title, Subtitle = t.Artist, ImageUrl = t.ImageUrl, Tracks = songs, Index = songs.Count - 1 });
                }
            }
            else
            {
                if (id.StartsWith("VL", StringComparison.Ordinal) || id.StartsWith("MPREb", StringComparison.Ordinal) || row.MoreParams == null && id.StartsWith("UC", StringComparison.Ordinal)) return;
                var page = await _music.BrowseAsync(id, row.MoreParams, CancellationToken.None);
                var have = row.Items.Select(i => i.Id ?? i.Title).ToHashSet();
                var kind = row.Items[0].Kind;
                foreach (var item in page.Sections.SelectMany(s => s.Items).Where(i => i.Kind == kind && have.Add(i.Id ?? i.Title)))
                {
                    if (item.By.Length == 0) item.By = row.Items[0].By;
                    Add(item);
                }
            }
        }
        catch (Exception e) { Log.Info("music", $"the rest of “{row.Title}” didn't come: {Log.Describe(e)}"); }

        void Add(HomeItem item)
        {
            row.Items.Add(item);
            row.Shown.Add(item);
        }
    }

    /// <summary>The end of an artist's shelf is near: the songs past the first hundred.</summary>
    public async Task FillArtistSongsAsync()
    {
        if (ArtistShelf.IsWhole || ViewAllSongsId is not { } id) return;
        ArtistShelf.IsWhole = true; // asked for, once
        var page = _hereKey;
        try
        {
            var all = (await _music.PlaylistAsync(id, CancellationToken.None, max: 500)).Songs;
            if (page != _hereKey || !ViewIsArtist) return;
            foreach (var t in all) Mark(t);
            ArtistShelf.Add(all);
        }
        catch (Exception e) { Log.Info("music", $"the rest of {ViewTitle}'s songs didn't come: {Log.Describe(e)}"); }
    }

    // ================================================================ artist / album of a song

    [RelayCommand]
    private async Task GoToArtist(Track? track)
    {
        if (track == null) return;
        if (track.ArtistId != null)
        {
            await OpenMusicArtistAsync(track.ArtistId);
            return;
        }
        Working(L.F($"Finding {track.PrimaryArtist}"));
        try
        {
            if (await _music.FindArtistAsync(track.PrimaryArtist, CancellationToken.None) is { Id: { } id })
            {
                WorkCancelled();
                await OpenMusicArtistAsync(id);
            }
            else Fail(L.F($"Couldn't find {track.PrimaryArtist}"));
        }
        catch (Exception ex) { Fail(L.T("Couldn't open the artist"), ex, "music"); }
    }

    public static bool HasAlbum(Track t) => t.AlbumId != null || (t.Album.Length > 0 && t.Album != "YouTube");

    [RelayCommand]
    private async Task GoToAlbum(Track? track)
    {
        if (track == null || !HasAlbum(track)) return;
        if (track.AlbumId != null)
        {
            await OpenMusicAlbumAsync(track.AlbumId);
            return;
        }
        Working(L.F($"Finding “{track.Album}”"));
        try
        {
            if (await _music.FindAlbumAsync(track.Album, track.PrimaryArtist, CancellationToken.None) is { Id: { } id })
            {
                WorkCancelled();
                await OpenMusicAlbumAsync(id);
            }
            else Fail(L.F($"Couldn't find “{track.Album}”"));
        }
        catch (Exception ex) { Fail(L.T("Couldn't open the album"), ex, "music"); }
    }

    // ================================================================ radio

    /// <summary>Plays an endless radio of songs like this one (YouTube Music's own "Up next").</summary>
    [RelayCommand]
    private async Task StartRadio(Track? track)
    {
        if (track == null) return;
        Working(L.F($"Starting radio from “{track.Title}”"));
        try
        {
            var videoId = await _youtube.VideoIdAsync(track, CancellationToken.None);
            var songs = await _music.RadioAsync(videoId, null, CancellationToken.None);
            var rules = TasteRules();
            songs.RemoveAll(t => !rules.Allows(t));
            // Keep the very same song object first, so it keeps its like and lyrics.
            songs.RemoveAll(t => t.YouTubeId == videoId);
            songs.Insert(0, track);
            PlayRadio(songs, L.F($"Radio from “{track.Title}”"));
        }
        catch (Exception ex) { Fail(L.T("Couldn't start the radio"), ex, "music"); }
    }

    [RelayCommand]
    private async Task StartViewRadio()
    {
        if (_viewArtist is { } artist) await PlayArtistMixAsync(artist.Title, () => Task.FromResult(artist));
    }

    /// <summary>An artist's Mix straight from a tile.</summary>
    public Task StartArtistRadioAsync(string channelId, string name) =>
        PlayArtistMixAsync(name, () => _music.ArtistAsync(channelId, CancellationToken.None, fans: false));

    private async Task PlayArtistMixAsync(string name, Func<Task<MusicPage>> load)
    {
        Working(L.F($"Making {name} Mix"));
        try
        {
            var songs = await ArtistMixAsync(await load(), CancellationToken.None);
            if (songs.Count == 0) Fail(L.F($"Not enough songs for {name} Mix"));
            else PlayRadio(songs, L.F($"Playing {name} Mix"));
        }
        catch (Exception ex) { Fail(L.T("Couldn't make the Mix"), ex, "music"); }
    }

    /// <summary>
    /// Yesify's own artist mix (not YouTube Music's): two songs by the artist, their biggest and the ones you
    /// like more often up front, then one by a similar artist, and so on. Different every time, and without
    /// what you said you're not interested in.
    /// </summary>
    private async Task<List<Track>> ArtistMixAsync(MusicPage artist, CancellationToken ct)
    {
        async Task<List<Track>> Quietly(Func<Task<List<Track>>> load)
        {
            try { return await load(); }
            catch (OperationCanceledException) { throw; }
            catch { return []; }
        }

        var similar = artist.Sections.SelectMany(s => s.Items)
            .Where(i => i.Kind == HomeItemKind.MusicArtist && i.Id != null && !_notInterested.Current.Artist(i.Title))
            .DistinctBy(i => i.Id).Take(8).ToList();
        var ownTask = artist.AllSongsId is { } all
            ? Quietly(async () => (await _music.PlaylistAsync(all, ct, max: 100)).Songs)
            : Task.FromResult(new List<Track>());
        var othersTask = Task.WhenAll(similar.Select(a => Quietly(async () => (await _music.ArtistAsync(a.Id!, ct, fans: false)).Songs)));
        await Task.WhenAll(ownTask, othersTask);

        var rules = TasteRules();
        // Popular first, shaken up a little, liked songs given a push.
        double Score(Track t, int rank, double falloff) =>
            (_liked.Contains(t) ? 1.6 : 1) / (1 + falloff * rank) * (0.6 + 0.8 * Random.Shared.NextDouble());
        var own = artist.Songs.Concat(ownTask.Result).Select((t, rank) => (t, s: Score(t, rank, 0.05)))
            .OrderByDescending(x => x.s).Select(x => x.t).ToList();
        var others = othersTask.Result.SelectMany((songs, nearness) => songs.Take(5).Select((t, rank) => (t, s: Score(t, rank + nearness, 0.12))))
            .OrderByDescending(x => x.s).Select(x => x.t).ToList();

        var mix = new List<Track>();
        var taken = new HashSet<string>();
        bool Add(Queue<Track> from)
        {
            while (from.TryDequeue(out var t))
            {
                if (!rules.Allows(t) || !taken.Add(NotInterestedService.TitleKey(t.Title, t.Artist))) continue;
                mix.Add(t);
                return true;
            }
            return false;
        }
        Queue<Track> ours = new(own), theirs = new(others);
        while (mix.Count < 90)
        {
            var added = Add(ours);
            added |= Add(ours);
            added |= Add(theirs);
            if (!added) break;
        }
        return mix;
    }

    private void PlayRadio(List<Track> songs, string status)
    {
        if (songs.Count == 0)
        {
            Fail(L.T("YouTube Music had nothing to suggest"));
            return;
        }
        foreach (var t in songs) t.IsLiked = _liked.Contains(t);
        Shuffle = false;
        StartContext(songs, 0, picked: true);
        Tell(status);
    }

    // ================================================================ songs behind a tile

    /// <summary>All of an artist's songs (their "Songs" playlist), or their top songs if that's unavailable.</summary>
    private async Task<List<Track>> ArtistSongsAsync(string channelId, CancellationToken ct)
    {
        var page = await _music.ArtistAsync(channelId, ct);
        if (page.AllSongsId != null)
        {
            try
            {
                var all = await _music.PlaylistAsync(page.AllSongsId, ct, max: 500);
                if (all.Songs.Count > 0) return all.Songs;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* top songs below */ }
        }
        return page.Songs;
    }

    private async Task<List<Track>?> MusicItemTracksAsync(HomeItem item)
    {
        if (item.Kind == HomeItemKind.NamedAlbum)
            item = await FindNamedAsync(item, CancellationToken.None) ?? throw new InvalidOperationException("YouTube Music doesn't have it");
        if (item.Id is not { } id) return null;
        return item.Kind switch
        {
            HomeItemKind.MusicAlbum => (await _music.AlbumAsync(id, CancellationToken.None)).Songs,
            HomeItemKind.MusicPlaylist => (await _music.PlaylistAsync(id, CancellationToken.None)).Songs,
            HomeItemKind.MusicArtist => await ArtistSongsAsync(id, CancellationToken.None),
            _ => null,
        };
    }

    /// <summary>"Play All Songs" etc. on an artist page: everything they've released, not just the top five.</summary>
    public async Task<List<Track>?> ViewAllSongsAsync()
    {
        if (ViewAllSongsId is not { } id) return ShownTracks.ToList();
        Working(L.F($"Loading all of {ViewTitle}'s songs"));
        try
        {
            var songs = (await _music.PlaylistAsync(id, CancellationToken.None, max: 500)).Songs;
            WorkCancelled();
            foreach (var t in songs) t.IsLiked = _liked.Contains(t);
            return songs;
        }
        catch (Exception ex)
        {
            Fail(L.T("Couldn't load the songs"), ex, "music");
            return null;
        }
    }

    /// <summary>On an artist page, Play starts with the top songs at once and carries on through all their songs.</summary>
    private void ContinueWithAllSongs()
    {
        if (ViewAllSongsId is not { } id) return;
        _contextFillCts?.Cancel();
        var cts = _contextFillCts = new CancellationTokenSource();
        var startedFrom = _context;
        _ = Task.Run(async () =>
        {
            try
            {
                var all = (await _music.PlaylistAsync(id, cts.Token, max: 500)).Songs;
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!cts.IsCancellationRequested && ReferenceEquals(_context, startedFrom)) AppendToContext(all);
                });
            }
            catch { /* the top songs still play */ }
        });
    }

    // ================================================================ library

    /// <summary>Saves a YouTube Music album or playlist tile to the library without opening it.</summary>
    public async Task SaveHomeItemAsync(HomeItem item)
    {
        if (item.Kind == HomeItemKind.NamedAlbum)
        {
            if (IsSaved(item))
            {
                Tell(L.F($"“{item.Title}” is already in your library"));
                return;
            }
            Working(L.F($"Adding “{item.Title}”"));
            try { item = await FindNamedAsync(item, CancellationToken.None) ?? throw new InvalidOperationException("YouTube Music doesn't have it"); }
            catch (Exception e)
            {
                Fail(L.F($"Couldn't add “{item.Title}”"), e, "library");
                return;
            }
        }
        if (item.Id is not { } id || item.Kind is not (HomeItemKind.MusicAlbum or HomeItemKind.MusicPlaylist)) return;
        if (_settings.SavedCollections.Any(s => s.Id == id))
        {
            Tell(L.F($"“{item.Title}” is already in your library"));
            return;
        }
        var parts = item.KeptSubtitle.Split(" · ");
        _settings.SavedCollections.Insert(0, new PlaylistInfo
        {
            Id = id,
            Name = item.Title,
            Owner = parts.Length > 1 ? parts[1] : parts[0],
            ImageUrl = item.ImageUrl,
            Kind = item.Kind == HomeItemKind.MusicAlbum ? CollectionKind.MusicAlbum : CollectionKind.MusicPlaylist,
            Added = DateTime.Now,
        });
        SaveSettings();
        RefreshSidebar();
        Tell(L.F($"Added “{item.Title}” to your library"));
    }

    public bool IsSaved(HomeItem item) => item.Kind == HomeItemKind.NamedAlbum
        ? NotInterestedService.AlbumKey(item.Title, item.By) is var key && _settings.SavedCollections.Any(s => s.Kind.IsAlbum() && NotInterestedService.AlbumKey(s.Name, s.Owner) == key)
        : item.Id != null && _settings.SavedCollections.Any(s => s.Id == item.Id);
}
