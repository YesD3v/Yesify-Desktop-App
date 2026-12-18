// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>An album under the spotlight at the top of Explore.</summary>
/// <param name="When">"Out today", "Out 3 weeks ago"...</param>
public sealed record SpotItem(HomeItem Album, string Kind, string When, string Style) : IHasCover
{
    public string? Cover => Album.ImageUrl;
    public string Title => Album.Title;
    public string By => Album.By;

    /// <summary>The longer the name, the smaller it's set, so it keeps to two lines.</summary>
    public double TitleSize => Title.Length switch { <= 8 => 74, <= 13 => 60, <= 20 => 46, <= 32 => 37, <= 50 => 30, _ => 25 };
    public double TitleLine => Math.Round(TitleSize * 1.12);
    public double TitleRoom => TitleLine * 2 + 2;
}

/// <summary>What Explore was last made from, kept on disk so it's there at once the next time.</summary>
public sealed class ExploreData
{
    public const int CurrentVersion = 1;

    public int Version { get; init; }
    /// <summary>Long ago if a part of it couldn't be loaded: the next visit tries again.</summary>
    public DateTime BuiltUtc { get; init; }
    public string Country { get; init; } = "";
    public List<ChartAlbum> Albums { get; init; } = [];
    public List<HomeItem> Artists { get; init; } = [];
    public List<HomeItem> Moods { get; init; } = [];
}

/// <summary>
/// Explore: an album you may like in the spotlight (the new ones that fit your taste, one behind the other), what's
/// hot as a shelf of songs with a list per type of music, and rows that go on sideways: new albums, the chart,
/// artists like yours, and every mood and genre. The charts are the same for everyone; what's put first, and
/// what's left out, goes by what you play and what you turned down (Settings, Recommendations).
/// </summary>
public sealed partial class MainViewModel
{
    private const string ExploreFile = "explore.json";
    private static readonly TimeSpan ExploreAge = TimeSpan.FromHours(3), HotAge = TimeSpan.FromHours(2);

    private readonly Charts _charts = new();
    private ExploreData? _explore;
    private CancellationTokenSource? _exploreCts;

    public bool IsExploreView => CurrentView == ViewMode.Explore;

    [ObservableProperty] private bool _isExploreLoading;
    /// <summary>Why there's nothing to show.</summary>
    [ObservableProperty] private string _exploreStatus = "";

    /// <summary>Placeholders while the very first Explore is on its way.</summary>
    public bool ShowExploreSkeleton => IsExploreLoading && Spotlight.Count == 0;
    public bool HasSpotlight => Spotlight.Count > 0;

    partial void OnIsExploreLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowExploreSkeleton));

    [RelayCommand]
    private void ShowExplore()
    {
        Visit("explore", () => { ShowExplore(); return Task.CompletedTask; });
        _viewCts?.Cancel();
        IsLoading = false;
        CurrentCollection = null;
        CurrentUserPlaylist = null;
        ViewImageUrl = null;
        CurrentView = ViewMode.Explore;
        _ = LoadExploreAsync();
    }

    /// <summary>Shows what there is from last time, and gets it again if that's too long ago (or it's another country's now).</summary>
    private async Task LoadExploreAsync()
    {
        try
        {
            if (_explore == null)
            {
                IsExploreLoading = true; // (the placeholders, for as long as reading it takes)
                var saved = await Task.Run(() => Storage.Load<ExploreData>(ExploreFile));
                if (_explore == null && saved.Version == ExploreData.CurrentVersion)
                {
                    _explore = saved;
                    await ArrangeExploreAsync();
                }
            }
            else await ArrangeExploreAsync(); // what you turned down meanwhile
            if (HotShelf.Tracks.Count == 0) _ = LoadHotAsync();
            _ = TuneExploreAsync();

            var country = Charts.Country(_settings.Taste.Charts);
            if (_explore is { } e && e.Country == country && DateTime.UtcNow - e.BuiltUtc < ExploreAge) return;
            await BuildExploreAsync(country);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Fail(L.T("Couldn't open Explore"), ex, "explore"); }
        finally
        {
            if (_exploreCts == null) IsExploreLoading = false;
        }
    }

    /// <summary>The very first time it isn't known yet which types of music you play: once it is, what fits you moves to the front.</summary>
    private async Task TuneExploreAsync()
    {
        if (_profile is { Shares.Count: > 0 }) return;
        await LearnStylesAsync();
        if (_profile is { Shares.Count: > 0 } && _explore != null) await ArrangeExploreAsync();
    }

    private async Task BuildExploreAsync(string country)
    {
        if (_exploreCts != null) return; // on its way already
        var cts = _exploreCts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        IsExploreLoading = true;
        ExploreStatus = "";
        Exception? why = null;

        async Task<List<T>?> Try<T>(Task<List<T>> load)
        {
            try { return await load is { Count: > 0 } list ? list : null; }
            catch (Exception ex)
            {
                why ??= ex;
                Log.Warn("explore", Log.Describe(ex));
                return null;
            }
        }

        try
        {
            var albums = Try(_charts.AlbumsAsync(country, cts.Token));
            var artists = Try(_music.TopArtistsAsync(country, cts.Token));
            var moods = Try(_music.MoodsAsync(cts.Token));
            await Task.WhenAll(albums, artists, moods);

            // A part that couldn't be had stays as it was.
            var old = _explore?.Country == country ? _explore : null;
            var whole = albums.Result != null && artists.Result != null && moods.Result != null;
            _explore = new ExploreData
            {
                Version = ExploreData.CurrentVersion,
                BuiltUtc = whole ? DateTime.UtcNow : DateTime.MinValue,
                Country = country,
                Albums = albums.Result ?? old?.Albums ?? [],
                Artists = artists.Result ?? old?.Artists ?? [],
                Moods = moods.Result ?? _explore?.Moods ?? [],
            };
            if (_explore.Albums.Count + _explore.Artists.Count + _explore.Moods.Count == 0)
            {
                _explore = null;
                ExploreStatus = L.T("Explore couldn't be loaded. Check your internet connection, then open it again.");
                if (IsExploreView) Fail(L.T("Couldn't load Explore"), why, "explore");
                return;
            }
            Storage.SaveInBackground(ExploreFile, _explore);
            await ArrangeExploreAsync();
        }
        finally
        {
            _exploreCts = null;
            IsExploreLoading = false;
        }
    }

    // ---------------------------------------------------------------- putting it together

    public ObservableCollection<HomeSection> ExploreRows { get; } = [];

    private async Task ArrangeExploreAsync()
    {
        if (_explore is not { } data) return;
        var profile = await TasteProfileAsync();
        if (!ReferenceEquals(data, _explore)) return;
        var rules = TasteRules();
        var not = rules.Not;
        var similar = _home.Similar.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var today = DateTime.Now.Date;
        double Age(ChartAlbum a) => a.Released is { } day ? Math.Max(0, (today - day.Date).TotalDays) : 9999;

        // How well an album on the chart fits you: what you play of its type, who made it, how big and how new it is.
        double Fit(ChartAlbum a)
        {
            var by = NotInterestedService.SplitArtists(a.Artist);
            var fit = 0.2 + 2.4 * (a.Style == null ? 0 : profile.Shares.GetValueOrDefault(a.Style))
                + (by.Any(profile.Artists.ContainsKey) ? 1.1 : by.Any(similar.Contains) ? 0.7 : 0)
                + 0.7 * (1 - a.Place / 100.0)
                + (Age(a) <= 14 ? 0.35 : Age(a) <= 45 ? 0.15 : 0);
            return fit * rules.StyleWeight(a.Style);
        }
        HomeItem Tile(ChartAlbum a, int cover, bool date) => new()
        {
            Kind = HomeItemKind.NamedAlbum,
            Title = a.Title,
            Artist = a.Artist,
            Subtitle = date && a.Released is { } day ? L.F($"{a.Artist} · {day:MMM d}") : a.Artist,
            Style = a.Style,
            ImageUrl = a.Cover(cover),
        };

        var albums = data.Albums.Where(a => !not.Rejects(Tile(a, 300, false))).ToList();
        var recent = albums.Where(a => Age(a) <= 75 && a.Kind != "Single").OrderByDescending(Fit).ToList();
        var spot = (recent.Count >= 3 ? recent : albums.Where(a => a.Kind != "Single").OrderByDescending(Fit).ToList()).Take(6).ToList();
        ShowSpotlight(spot.Select(a => new SpotItem(Tile(a, 600, false), L.T(a.Kind), WhenText(a.Released, today), L.T(a.Style ?? ""))).ToList());

        var rows = new List<HomeSection>();
        void Row(string title, string subtitle, IEnumerable<HomeItem> items, int least = 3, bool twoLines = false)
        {
            var list = items.ToList();
            if (list.Count >= least) rows.Add(new HomeSection { Title = title, Subtitle = subtitle, Items = list, Double = twoLines, IsBelow = true });
        }
        Row("New albums", "Out lately, the ones that fit you first", recent.Except(spot).Select(a => Tile(a, 300, true)));
        Row("From artists like yours", "This year's releases by artists you don't play yet", _home.Fresh.Where(i => !not.Rejects(i)));
        Row("Top albums", L.F($"Most played in {CountryText(data.Country)} right now"), albums.Select(a => Tile(a, 300, false)));
        Row("Top artists", L.F($"Most played in {CountryText(data.Country)} right now"), data.Artists.Where(i => !not.Rejects(i)));
        Row("Moods & genres", "", data.Moods.Where(i => !not.Rejects(i)), twoLines: true);

        // Rows that come out the same stay as they are, scrolled to wherever they were.
        static string Say(HomeSection s) => $"{s.Title}|{s.Subtitle}|{string.Join('|', s.Items.Select(i => i.Title + i.ImageUrl))}";
        var ticket = ++_exploreRowsTicket;
        if (ExploreRows.Count > 0) Sync(ExploreRows, rows.Select(r => ExploreRows.FirstOrDefault(o => Say(o) == Say(r)) ?? r).ToList());
        else
        {
            // They're below the edge: once the page has come in, and one per idle moment.
            await Task.Delay(450);
            if (ticket != _exploreRowsTicket) return;
            foreach (var row in rows)
            {
                ExploreRows.Add(row);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                if (ticket != _exploreRowsTicket) return;
            }
        }
        ExploreStatus = "";
        OnPropertyChanged(nameof(HotOptions));
    }

    private int _exploreRowsTicket;

    private static string CountryText(string code) => L.Code != "en" ? Charts.CountryName(code) : code switch
    {
        "us" => "the United States", "gb" => "the United Kingdom", "nl" => "the Netherlands", _ => Charts.CountryName(code),
    };

    private static string WhenText(DateTime? released, DateTime today)
    {
        if (released is not { } day) return "";
        var days = (int)(today - day.Date).TotalDays;
        return days switch
        {
            < 0 => L.F($"Out {day:MMMM d}"), 0 => L.T("Out today"), 1 => L.T("Out yesterday"), < 14 => L.F($"Out {days} days ago"), < 75 => L.F($"Out {days / 7} weeks ago"),
            _ => day.Year == today.Year ? L.F($"Out in {day:MMMM}") : L.F($"From {day.Year}"),
        };
    }

    // ---------------------------------------------------------------- the spotlight

    public ObservableCollection<SpotItem> Spotlight { get; } = [];
    [ObservableProperty] private int _spotIndex;
    [ObservableProperty] private SpotItem? _spot;
    /// <summary>The album in the spotlight is in your library.</summary>
    [ObservableProperty] private bool _isSpotSaved;

    private void ShowSpotlight(List<SpotItem> items)
    {
        if (items.Select(i => i.Title + i.When).SequenceEqual(Spotlight.Select(i => i.Title + i.When))) return;
        var front = Spot?.Title;
        Spotlight.Clear();
        foreach (var i in items) Spotlight.Add(i);
        SpotIndex = Math.Max(0, items.FindIndex(i => i.Title == front));
        OnSpotIndexChanged(SpotIndex); // (the same number may be another album now)
        OnPropertyChanged(nameof(HasSpotlight));
        OnPropertyChanged(nameof(ShowExploreSkeleton));
    }

    partial void OnSpotIndexChanged(int value) => Spot = value >= 0 && value < Spotlight.Count ? Spotlight[value] : null;

    partial void OnSpotChanged(SpotItem? value)
    {
        OnPropertyChanged(nameof(BackdropImageUrl));
        IsSpotSaved = value != null && IsSaved(value.Album);
        if (value != null) _ = FindAheadAsync(value);
    }

    /// <summary>Looks the album up while you read its name, so Play starts at once.</summary>
    private async Task FindAheadAsync(SpotItem spot)
    {
        await Task.Delay(900);
        if (!ReferenceEquals(spot, Spot) || !IsExploreView) return;
        try { await FindNamedAsync(spot.Album, CancellationToken.None); }
        catch { /* it's looked up again when it's wanted */ }
    }

    [RelayCommand] private void NextSpot() => SpotIndex = Spotlight.Count == 0 ? 0 : (SpotIndex + 1) % Spotlight.Count;
    [RelayCommand] private void PreviousSpot() => SpotIndex = Spotlight.Count == 0 ? 0 : (SpotIndex + Spotlight.Count - 1) % Spotlight.Count;

    [RelayCommand]
    private async Task PlaySpotAsync()
    {
        if (Spot is { } spot && await HomeItemTracksAsync(spot.Album) is { Count: > 0 } songs) PlayTracks(songs, shuffled: false);
    }

    [RelayCommand] private Task OpenSpot() => OpenHomeItem(Spot?.Album);

    [RelayCommand]
    private Task OpenSpotArtist() => Spot is { } spot ? GoToArtist(new Track { Title = spot.Title, Artist = NotInterestedService.SplitArtists(spot.By).FirstOrDefault() ?? spot.By }) : Task.CompletedTask;

    [RelayCommand]
    private async Task SaveSpotAsync()
    {
        if (Spot is not { } spot) return;
        await SaveHomeItemAsync(spot.Album);
        if (ReferenceEquals(spot, Spot)) IsSpotSaved = IsSaved(spot.Album);
    }

    // ---------------------------------------------------------------- albums known by name only

    private readonly Dictionary<string, HomeItem> _named = [];

    /// <summary>The album on YouTube Music, for one from a chart; null if it isn't there.</summary>
    private async Task<HomeItem?> FindNamedAsync(HomeItem named, CancellationToken ct)
    {
        var key = NotInterestedService.AlbumKey(named.Title, named.By);
        if (_named.TryGetValue(key, out var known)) return known;
        var found = await _music.FindAlbumAsync(named.Title, named.By, ct);
        // Several artists: the search may only credit the first.
        if (found == null && NotInterestedService.SplitArtists(named.By) is { Count: > 1 } by) found = await _music.FindAlbumAsync(named.Title, by[0], ct);
        if (found != null) _named[key] = found;
        return found;
    }

    private Task OpenNamedAlbumAsync(HomeItem named) => OpenMusicPageAsync("named:" + NotInterestedService.AlbumKey(named.Title, named.By), async ct =>
    {
        var found = await FindNamedAsync(named, ct) ?? throw new InvalidOperationException($"YouTube Music doesn't have “{named.Title}”");
        return await _music.AlbumAsync(found.Id!, ct);
    });

    // ---------------------------------------------------------------- what's hot

    public SongShelf HotShelf { get; } = new(t => t.Artist);

    /// <summary>The list that's picked (see <see cref="Charts.Lists"/>).</summary>
    [ObservableProperty] private string _hotListId = "";
    [ObservableProperty] private bool _isHotLoading;
    [ObservableProperty] private string _hotStatus = "";
    private readonly Dictionary<string, (DateTime AtUtc, List<Track> Songs)> _hot = [];
    private int _hotTicket;

    /// <summary>The lists: hits and new ones, then by type of music, what you play most first. The ones you turned down aren't there.</summary>
    public IReadOnlyList<HotList> HotOptions
    {
        get
        {
            var not = _notInterested.Current;
            var shares = _profile?.Shares ?? [];
            return Charts.Lists.Select((list, i) => (list, i))
                .Where(x => x.list.Style == null || !not.Style(x.list.Style))
                .OrderBy(x => x.list.Id is "hits" ? 0 : x.list.Id is "new" ? 1 : x.list.Style != null ? 2 : 3)
                .ThenByDescending(x => x.list.Style is { } s ? shares.GetValueOrDefault(s) : 0).ThenBy(x => x.i)
                .Select(x => x.list).ToList();
        }
    }

    [RelayCommand]
    private void PickHot(string? id)
    {
        if (id == null || id == HotListId) return;
        _settings.HotList = id;
        SaveSettings();
        _ = LoadHotAsync();
    }

    private async Task LoadHotAsync()
    {
        var ticket = ++_hotTicket;
        if (_profile == null) await TasteProfileAsync();
        if (ticket != _hotTicket) return;
        var lists = HotOptions;
        // Until one is picked: the list for most of what you play, if there is such a thing.
        var top = _profile!.Shares.OrderByDescending(s => s.Value).FirstOrDefault();
        var list = lists.FirstOrDefault(l => l.Id == _settings.HotList)
                   ?? (top.Value >= 0.45 ? lists.FirstOrDefault(l => l.Style == top.Key) : null) ?? lists[0];
        HotListId = list.Id;
        HotStatus = "";
        if (_hot.TryGetValue(list.Id, out var had) && DateTime.UtcNow - had.AtUtc < HotAge)
        {
            ShowHot(had.Songs);
            IsHotLoading = false;
            return;
        }
        IsHotLoading = true;
        try
        {
            var songs = (await _spotify.GetAsync("playlist", list.PlaylistId, CancellationToken.None)).Tracks;
            _hot[list.Id] = (DateTime.UtcNow, songs);
            if (ticket != _hotTicket) return;
            ShowHot(songs);
            IsHotLoading = false;
            // The ones in sight get their covers first.
            await _covers.FillAsync(songs.Take(16), CancellationToken.None);
            await _covers.FillAsync(songs, CancellationToken.None);
        }
        catch (Exception ex)
        {
            if (ticket != _hotTicket) return;
            Log.Warn("explore", $"{list.Name}: {Log.Describe(ex)}");
            HotShelf.Clear();
            HotStatus = L.F($"“{list.ShownName}” couldn't be loaded right now.");
        }
        finally
        {
            if (ticket == _hotTicket) IsHotLoading = false;
        }
    }

    private void ShowHot(List<Track> songs)
    {
        var rules = TasteRules();
        var shown = songs.Where(rules.Allows).ToList();
        foreach (var t in shown) Mark(t);
        if (shown.Select(t => t.Key).SequenceEqual(HotShelf.Tracks.Select(t => t.Key))) return;
        HotShelf.Show(shown);
        HotShelf.IsWhole = true;
    }

    /// <summary>Whether it's liked and downloaded, for a song that's about to be shown.</summary>
    private void Mark(Track t)
    {
        t.IsLiked = _liked.Contains(t);
        t.IsDownloaded = IsDownloaded(t);
    }

    [RelayCommand] private void PlayHot() => PlayTracks(HotShelf.Tracks.ToList(), shuffled: false);
    [RelayCommand] private void ShuffleHot() => PlayTracks(HotShelf.Tracks.ToList(), shuffled: true);

    /// <summary>The list as a page of its own.</summary>
    [RelayCommand]
    private Task OpenHot() => Charts.Lists.FirstOrDefault(l => l.Id == HotListId) is { } list ? OpenSpotifyCollectionAsync("playlist", list.PlaylistId) : Task.CompletedTask;

    /// <summary>A song in a shelf: plays it, and on through the others.</summary>
    [RelayCommand]
    private void PlayShelf(ShelfSong? song)
    {
        if (song == null) return;
        var songs = song.Shelf.Tracks.ToList();
        StartContext(songs, Math.Max(0, songs.IndexOf(song.Track)));
        if (ReferenceEquals(song.Shelf, ArtistShelf)) ContinueWithAllSongs();
    }

    /// <summary>Takes what was just turned down off Explore.</summary>
    private void DropFromExplore()
    {
        if (_hot.TryGetValue(HotListId, out var had)) ShowHot(had.Songs);
        if (_explore != null) _ = ArrangeExploreAsync();
    }
}
