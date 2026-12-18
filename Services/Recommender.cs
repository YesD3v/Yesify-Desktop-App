// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using Yesify.Models;

namespace Yesify.Services;

// Stored in home.json and explore.json by number: new ones go at the end. A NamedAlbum comes from a chart: only its
// name and artist are known, and it's found on YouTube Music when it's opened.
public enum HomeItemKind { Mix, Album, Artist, Track, MusicAlbum, MusicArtist, MusicPlaylist, MusicCategory, NamedAlbum }

/// <summary>A tile on Home. Mixes carry their songs; a song tile carries its row so playing continues through it.</summary>
public sealed class HomeItem
{
    public HomeItemKind Kind { get; init; }

    // The texts as they're saved and compared, in English (see L.Keep), and as they're shown.
    [JsonPropertyName("Title")] public string KeptTitle { get; init; } = "";
    [JsonPropertyName("Subtitle")] public string KeptSubtitle { get; init; } = "";
    [JsonPropertyName("Description")] public string KeptDescription { get; init; } = "";
    [JsonIgnore] public string Title { get => Kind == HomeItemKind.MusicCategory ? L.T(KeptTitle) : KeptTitle; init => KeptTitle = value; }
    [JsonIgnore] public string Subtitle { get => Kind == HomeItemKind.Track ? KeptSubtitle : L.Facts(L.Show(KeptSubtitle)); init => KeptSubtitle = value; }
    [JsonIgnore] public string Description { get => L.Show(KeptDescription); init => KeptDescription = value; }

    public string? ImageUrl { get; set; }
    public string? Id { get; init; }
    public List<Track>? Tracks { get; set; }
    public int Index { get; set; }

    /// <summary>A mix: the letters on its cover ("MIX|1", "ON\nREPEAT"; see <see cref="MixCovers"/>).</summary>
    public string CoverText { get; init; } = "";

    /// <summary>A mix: the picture its cover is made from, so the cover can be drawn again in another style.</summary>
    public string? CoverSource { get; set; }

    /// <summary>YouTube Music page parameters (genres need them).</summary>
    public string? Params { get; init; }

    /// <summary>A genre tile's color.</summary>
    public string? Color { get; init; }

    private string? _by;

    /// <summary>An album's artist (in its subtitle, "Album · Kanye West · 2007", unless it's said); "" if unknown.</summary>
    [JsonIgnore]
    public string By
    {
        get => _by ?? Artist ?? (Kind is HomeItemKind.Album or HomeItemKind.MusicAlbum or HomeItemKind.NamedAlbum
            ? KeptSubtitle.Split(" · ").FirstOrDefault(p => p is not ("Album" or "Single" or "EP") && !(p.Length == 4 && p.All(char.IsDigit))) ?? "" : "");
        set => _by = value;
    }

    /// <summary>An album's artist, when the subtitle doesn't say it plainly.</summary>
    public string? Artist { get; init; }

    /// <summary>Its type of music, if that came with it (see <see cref="Styles"/>).</summary>
    public string? Style { get; init; }
}

public sealed class HomeSection
{
    [JsonPropertyName("Title")] public string KeptTitle { get; set; } = "";
    [JsonPropertyName("Subtitle")] public string KeptSubtitle { get; init; } = "";
    [JsonIgnore] public string Title { get => L.Heading(KeptTitle); set => KeptTitle = value; }
    [JsonIgnore] public string Subtitle { get => L.T(KeptSubtitle); init => KeptSubtitle = value; }
    public List<HomeItem> Items { get; init; } = [];

    /// <summary>The YouTube Music page with everything in this row: the row goes on with it, and its heading opens it.</summary>
    public string? MoreId { get; set; }
    public string? MoreParams { get; set; }

    /// <summary>Every tile, on as many lines as it takes, instead of one row that goes on sideways.</summary>
    public bool Wrap { get; init; }

    /// <summary>Two lines of tiles that go on sideways together (the genres' cards).</summary>
    public bool Double { get; init; }

    private ObservableCollection<HomeItem>? _shown;
    private ObservableCollection<HomeItemPair>? _pairs;

    /// <summary>The tiles on screen: more are added when the end of the row comes near.</summary>
    [JsonIgnore] public ObservableCollection<HomeItem> Shown => _shown ??= new(Items);

    /// <summary>The same, two by two, one above the other.</summary>
    [JsonIgnore] public ObservableCollection<HomeItemPair> Pairs => _pairs ??= new(Items.Chunk(2).Select(p => new HomeItemPair(p[0], p.ElementAtOrDefault(1))));

    /// <summary>There's a page with everything in it: the heading opens it.</summary>
    [JsonIgnore] public bool HasMore => MoreId != null;

    /// <summary>It's further down the page: its tiles are built a little later, one by one.</summary>
    [JsonIgnore] public bool IsBelow { get; set; }

    /// <summary>The rest of the row has been asked for.</summary>
    [JsonIgnore] public bool IsFilled { get; set; }
}

public sealed record HomeItemPair(HomeItem Top, HomeItem? Bottom);

public sealed class HomeData
{
    /// <summary>Goes up when Home gains something a saved one doesn't have (so it's built again).</summary>
    public const int CurrentVersion = 3;

    public int Version { get; init; }
    public DateTime BuiltUtc { get; init; }
    public List<HomeSection> Sections { get; init; } = [];

    /// <summary>What this year brought from artists close to yours, for Explore.</summary>
    public List<HomeItem> Fresh { get; init; } = [];

    /// <summary>The artists closest to yours that you don't play yet, the closest first.</summary>
    public List<string> Similar { get; init; } = [];
}

/// <summary>
/// Builds Home from what you play, like Spotify's home page, using only public Spotify pages.
/// <list type="number">
/// <item><b>Taste.</b> Each artist gets a score from your plays (a full listen counts, a quick skip counts
/// against), likes and library, with older plays fading out (half-life three weeks).</item>
/// <item><b>Neighbourhood.</b> Pixie (Eksombatchai et al., "Pixie: A System for Recommending 3+ Billion Items
/// to 200+ Million Users in Real-Time", WWW 2018): short random walks with restarts from your top artists
/// over Spotify's "Fans also like" graph, which Spotify builds from what millions of people listen to.
/// Artists the walks reach often are close to your taste; an artist reached from several of yours is boosted
/// (Pixie's multi-hit boosting), so the picks reflect your whole taste, not just your #1 artist.</item>
/// <item><b>Songs.</b> Each artist's most popular songs, weighted by how close the artist is, with at most two
/// per artist, never two in a row, and none you already know in the discovery mix.</item>
/// </list>
/// Results change once a day (or on refresh) because the walks are seeded by the date. Every number in here that
/// shapes the picks can be turned in Settings, Recommendations (see <see cref="TasteRules"/>).
/// </summary>
public sealed class Recommender(SpotifyArtistService spotify, Styles styles)
{
    private const int SeedCount = 12;
    private const int WalkSteps = 6000; // about three hops per walk, as it comes

    private sealed class Taste
    {
        public readonly Dictionary<string, double> Artists = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double> Tracks = new();
        public readonly Dictionary<string, Track> TrackInfo = new();
        public readonly HashSet<string> KnownArtists = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> KnownTracks = [];
        public readonly HashSet<string> KnownTitles = new(StringComparer.OrdinalIgnoreCase);
        public required TasteRules Rules;

        /// <summary>Turned down (the song, anyone on it, its album, its type of music), or explicit when those are off.</summary>
        public bool Rejected(Track t) => !Rules.Allows(t);
    }

    public async Task<HomeData> BuildAsync(IReadOnlyList<ListenEvent> history, IReadOnlyList<Track> liked, IReadOnlyList<Track> library,
                                           int seed, TasteRules rules, CancellationToken ct)
    {
        using var artists = await spotify.UseAsync();
        var taste = MeasureTaste(history, liked, library, rules);
        // More or less of a type of music: what your artists make has to be known first.
        if (rules.ByStyle) await styles.LearnAsync(taste.Artists.Where(a => a.Value > 0).OrderByDescending(a => a.Value).Take(60).Select(a => a.Key), 60, ct);
        Weigh(taste);
        var rng = new Random(seed);
        var sections = new List<HomeSection>();
        var size = Math.Clamp(rules.Settings.MixLength, 10, 100);

        // 1. Your top artists, as Spotify artists (ids come from one of your songs by each).
        var seeds = await ResolveSeedsAsync(taste, ct);
        await Task.WhenAll(seeds.Select(s => spotify.GetArtistAsync(s.Id, ct)));
        seeds = seeds.Where(s => spotify.Cached(s.Id) != null).ToList();

        // 2. Walk the "Fans also like" graph, fetching the most promising unknown artists between rounds.
        var scores = new Dictionary<string, double>();
        var fetched = 0;
        for (var round = 0; round < 3 && seeds.Count > 0; round++)
        {
            scores = Walk(seeds, rng, rules);
            var frontier = scores.Where(s => spotify.Cached(s.Key) == null).OrderByDescending(s => s.Value)
                .Take((rules.FetchBudget - fetched) / (3 - round)).Select(s => s.Key).ToList();
            if (frontier.Count == 0) break;
            fetched += frontier.Count;
            await Task.WhenAll(frontier.Select(id => spotify.GetArtistAsync(id, ct)));
        }
        if (seeds.Count > 0) scores = Walk(seeds, rng, rules);

        var seedIds = seeds.Select(s => s.Id).ToHashSet();
        var near = scores
            .Where(s => !seedIds.Contains(s.Key) && spotify.Cached(s.Key) is { } p && !taste.KnownArtists.Contains(p.Name))
            .Select(s => (Page: spotify.Cached(s.Key)!, Score: s.Value))
            .OrderByDescending(a => a.Score).ToList();
        if (rules.ByStyle) await styles.LearnAsync(near.Take(70).Select(a => a.Page.Name), 70, ct);
        var newArtists = near
            // (The walks' scores are squares, so the weight counts as one too: otherwise "more" wouldn't show.)
            .Select(a => (a.Page, Score: a.Score * Math.Pow(rules.Weight(a.Page.Name), 2) * rules.Fame(a.Page.MonthlyListeners)))
            .Where(a => a.Score > 0)
            .OrderByDescending(a => a.Score)
            .ToList();

        // ---- Your Mixes: a discovery mix, then Daily Mixes around your top artists
        var madeForYou = new List<HomeItem>();
        var discover = DiscoverSongs(newArtists, taste, rng, size);
        if (discover.Count > 0)
        {
            madeForYou.Add(new HomeItem
            {
                Kind = HomeItemKind.Mix,
                Title = "Discover Mix",
                Subtitle = L.Keep($"New to you: {Names(discover)}"),
                Description = L.Keep($"Songs you haven't played by artists that fans of your favourites listen to. New picks every day."),
                ImageUrl = discover.Select(t => t.ImageUrl).FirstOrDefault(u => u != null),
                Tracks = discover,
                Id = "discover",
                CoverText = "DISCOVER",
            });
        }
        madeForYou.AddRange(DailyMixes(seeds, scores, taste, rng, size));
        if (madeForYou.Count > 0)
            sections.Add(new HomeSection { Title = "Your Mixes", Subtitle = "Built from what you play, new every day", Items = madeForYou });

        // ---- Recommended songs: the top of the discovery list, playable straight from Home
        if (discover.Count > 0)
        {
            var picks = discover.Take(16).ToList();
            sections.Add(new HomeSection
            {
                Title = "Songs you might like",
                Subtitle = "Based on the artists you listen to",
                Items = picks.Select((t, i) => TrackItem(t, picks, i)).ToList(),
            });
        }

        // ---- More mixes: what you can't stop playing, what you haven't played in a while, and one per top artist
        var more = MoreMixes(history, liked, library, seeds, taste, rng, size);
        if (more.Count > 0)
            sections.Add(new HomeSection { Title = "More mixes for you", Subtitle = "Made by Yesify around your favourites", Items = more });

        // ---- New releases from your artists (this year and last)
        var year = DateTime.Now.Year;
        var releases = seeds
            .SelectMany((s, rank) => spotify.Cached(s.Id)!.Releases.Where(r => r.Year >= year - 1).Select(r => (r, s, rank)))
            .DistinctBy(x => x.r.Id)
            // Albums before singles: labels re-release old songs as "new" singles in bulk.
            .OrderByDescending(x => x.r.Year).ThenBy(x => x.r.Type == "SINGLE" ? 1 : 0).ThenBy(x => x.rank)
            .GroupBy(x => x.s.Id).SelectMany(g => g.Take(2))
            .OrderByDescending(x => x.r.Year).ThenBy(x => x.rank)
            .Take(16)
            .Select(x => ReleaseItem(x.r, spotify.Cached(x.s.Id)!.Name))
            .ToList();
        if (releases.Count > 0)
            sections.Add(new HomeSection { Title = "New releases for you", Subtitle = "From artists you listen to", Items = releases });

        // ---- Your top artists
        if (seeds.Count > 0)
            sections.Add(new HomeSection
            {
                Title = "Your top artists",
                Items = seeds.Select(s => ArtistItem(spotify.Cached(s.Id)!, "Artist")).ToList(),
            });

        // ---- Artists you might like
        var suggested = newArtists.Take(20).Select(x => ArtistItem(x.Page, BecauseOf(x.Page.Id, seeds))).ToList();
        if (suggested.Count > 0)
            sections.Add(new HomeSection { Title = "Artists you might like", Subtitle = "Fans of your favourites listen to them", Items = suggested });

        // ---- Recently played
        var recent = history.Where(e => e.Seconds >= 20).DistinctBy(e => e.Key).Take(20)
            .Select(e => new Track { Title = e.Title, Artist = e.Artist, SpotifyId = e.SpotifyId, ImageUrl = e.ImageUrl })
            .ToList();
        if (recent.Count > 0)
            sections.Add(new HomeSection { Title = "Recently played", Items = recent.Select((t, i) => TrackItem(t, recent, i)).ToList() });

        // ---- For Explore: this year's releases by artists close to yours, an album if there is one
        var fresh = newArtists.Take(50)
            .Select(a => (a.Page, Release: a.Page.Releases.Where(r => r.Year == year).OrderBy(r => r.Type switch { "ALBUM" => 0, "EP" => 1, _ => 2 }).FirstOrDefault()))
            .Where(a => a.Release != null)
            .Select(a => ReleaseItem(a.Release!, a.Page.Name))
            .Where(i => !rules.Not.Rejects(i)).Take(24).ToList();

        // Tiles you turned down stay off Home (what you played recently is history, so it stays).
        foreach (var section in sections.Where(s => s.KeptTitle != "Recently played"))
            section.Items.RemoveAll(rules.Not.Rejects);
        sections.RemoveAll(s => s.Items.Count == 0);
        return new HomeData
        {
            BuiltUtc = DateTime.UtcNow, Version = HomeData.CurrentVersion, Sections = sections, Fresh = fresh,
            Similar = newArtists.Take(80).Select(a => a.Page.Name).ToList(),
        };
    }

    // ================================================================ taste

    /// <summary>How much you listen to each artist, for Explore and Settings: the same score Home is built from.</summary>
    public static Dictionary<string, double> ArtistScores(IReadOnlyList<ListenEvent> history, IReadOnlyList<Track> liked, IReadOnlyList<Track> library, TasteRules rules) =>
        MeasureTaste(history, liked, library, rules).Artists.Where(a => a.Value > 0).ToDictionary(StringComparer.OrdinalIgnoreCase);

    private static Taste MeasureTaste(IReadOnlyList<ListenEvent> history, IReadOnlyList<Track> liked, IReadOnlyList<Track> library, TasteRules rules)
    {
        var taste = new Taste { Rules = rules };
        var by = rules.Settings;
        var now = DateTime.UtcNow;

        void Credit(string artists, double weight)
        {
            var names = SplitArtists(artists);
            for (var i = 0; i < names.Count; i++)
            {
                // The main artist gets full credit, featured ones half; a skip only counts against the main one.
                var w = i == 0 ? weight : weight > 0 ? weight * 0.5 : 0;
                taste.Artists[names[i]] = taste.Artists.GetValueOrDefault(names[i]) + w;
            }
        }

        void Know(Track t)
        {
            taste.KnownTracks.Add(t.Key);
            taste.KnownTitles.Add(TitleKey(t.Title, t.Artist));
            foreach (var a in SplitArtists(t.Artist)) taste.KnownArtists.Add(a);
            if (t.SpotifyId != null) taste.TrackInfo.TryAdd(t.Key, t);
        }

        // (What isn't gone by is still known: a song you've heard isn't new to you.)
        foreach (var e in history)
        {
            var decay = Math.Pow(0.5, (now - e.AtUtc).TotalDays / rules.HalfLifeDays);
            var signal = e.Fraction >= 0.8 ? 1.0 : e.Fraction >= 0.4 ? 0.5 : e.Seconds < 30 ? -0.4 : 0.1;
            if (signal > 0 ? by.UsePlays : by.UseSkips)
            {
                Credit(e.Artist, signal * decay);
                taste.Tracks[e.Key] = taste.Tracks.GetValueOrDefault(e.Key) + signal * decay;
            }
            Know(new Track { Title = e.Title, Artist = e.Artist, SpotifyId = e.SpotifyId, ImageUrl = e.ImageUrl });
        }
        foreach (var t in liked)
        {
            if (by.UseLiked)
            {
                Credit(t.Artist, 1.5);
                taste.Tracks[t.Key] = taste.Tracks.GetValueOrDefault(t.Key) + 1.5;
            }
            Know(t);
        }
        foreach (var t in library)
        {
            if (by.UsePlaylists) Credit(t.Artist, 0.1);
            Know(t);
        }
        // Each song you turned down counts a little against its artist (and never comes back in a mix).
        foreach (var a in rules.Not.SongArtists) Credit(a, -0.6);
        return taste;
    }

    /// <summary>More, less or none of an artist, by the type of music they make and what was turned down.</summary>
    private static void Weigh(Taste taste)
    {
        foreach (var (artist, score) in taste.Artists.ToList())
            if (score > 0) taste.Artists[artist] = score * taste.Rules.Weight(artist);
    }

    /// <summary>Your top artists that Spotify knows, with their ids, best first.</summary>
    private async Task<List<ArtistRef>> ResolveSeedsAsync(Taste taste, CancellationToken ct)
    {
        var top = taste.Artists.Where(a => a.Value > 0).OrderByDescending(a => a.Value).Select(a => a.Key).Take(SeedCount * 2).ToList();
        var seeds = new List<ArtistRef>();
        foreach (var name in top)
        {
            if (seeds.Count >= SeedCount) break;
            if (seeds.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            // A Spotify song of yours credited to this artist, main artist first.
            var song = taste.TrackInfo.Values
                .Where(t => SplitArtists(t.Artist).Contains(name, StringComparer.OrdinalIgnoreCase))
                .OrderBy(t => PrimaryArtist(t.Artist).Equals(name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .FirstOrDefault();
            if (song?.SpotifyId == null) continue;
            var artists = await spotify.GetTrackArtistsAsync(song.SpotifyId, ct);
            if (artists.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } match && seeds.All(s => s.Id != match.Id))
                seeds.Add(match);
        }
        return seeds;
    }

    // ================================================================ Pixie walk

    /// <summary>
    /// Random walks with restarts from each seed (more steps for the artists you play more), returning
    /// each reached artist's boosted visit count: (Σ over seeds of √visits)².
    /// </summary>
    private Dictionary<string, double> Walk(List<ArtistRef> seeds, Random rng, TasteRules rules)
    {
        var perSeed = new List<Dictionary<string, int>>();
        // Earlier seeds are your bigger artists; give them more of the walk, but not all of it.
        var weights = seeds.Select((_, i) => 1.0 / Math.Sqrt(i + 1)).ToList();
        var total = weights.Sum();

        for (var s = 0; s < seeds.Count; s++)
        {
            var visits = new Dictionary<string, int>();
            var steps = (int)(WalkSteps * weights[s] / total);
            var current = seeds[s].Id;
            for (var i = 0; i < steps; i++)
            {
                var page = spotify.Cached(current);
                if (page == null || page.Related.Count == 0 || rng.NextDouble() < rules.StopChance)
                {
                    current = seeds[s].Id; // restart
                    page = spotify.Cached(current);
                    if (page == null || page.Related.Count == 0) break;
                }
                // "Fans also like" is ordered by similarity: earlier entries are likelier next steps.
                var next = PickWeighted(page.Related, (_, rank) => 1.0 / (1 + rules.Nearness * rank), rng);
                visits[next.Id] = visits.GetValueOrDefault(next.Id) + 1;
                current = next.Id;
            }
            perSeed.Add(visits);
        }

        var boosted = new Dictionary<string, double>();
        foreach (var visits in perSeed)
            foreach (var (id, n) in visits)
                boosted[id] = boosted.GetValueOrDefault(id) + Math.Sqrt(n);
        foreach (var id in boosted.Keys.ToList()) boosted[id] *= boosted[id];
        return boosted;
    }

    // ================================================================ songs

    /// <summary>Popular songs by artists close to your taste that you haven't played, liked or saved.</summary>
    private static List<Track> DiscoverSongs(List<(ArtistPage Page, double Score)> artists, Taste taste, Random rng, int count)
    {
        if (artists.Count == 0) return [];
        var rules = taste.Rules;
        var max = artists.Max(a => a.Score);
        var candidates = new List<(Track Track, double Score)>();
        foreach (var (page, score) in artists.Take(Math.Max(40, count * 2 / rules.PerNewArtist)))
        {
            // The ones this artist offers, in the order they're liked (hits first, unless deep cuts are asked for).
            var offered = page.TopTracks
                .Where(t => !taste.KnownTracks.Contains("sp:" + t.Id) && !taste.KnownTitles.Contains(TitleKey(t.Title, t.Artist)))
                .Select((t, rank) => (Track: t.ToTrack(), Likely: rules.Popularity(rank)))
                .Where(t => !taste.Rejected(t.Track))
                .OrderByDescending(t => t.Likely).Take(rules.PerNewArtist);
            foreach (var (track, likely) in offered) candidates.Add((track, score / max * likely * Jitter(rng)));
        }
        return Spread(candidates.OrderByDescending(c => c.Score).Select(c => c.Track).DistinctBy(t => TitleKey(t.Title, t.Artist)).Take(count).ToList());
    }

    /// <summary>
    /// Daily Mixes: one per group of your top artists (artists that list each other as similar share a
    /// mix). As it comes, about 60% songs you know and love by them, the rest their popular songs and their
    /// neighbours'.
    /// </summary>
    private List<HomeItem> DailyMixes(List<ArtistRef> seeds, Dictionary<string, double> scores, Taste taste, Random rng, int size)
    {
        var rules = taste.Rules;
        var groups = new List<List<ArtistPage>>();
        foreach (var s in seeds)
        {
            var page = spotify.Cached(s.Id)!;
            var group = groups.FirstOrDefault(g => g.Any(p => p.Related.Any(r => r.Id == page.Id) || page.Related.Any(r => r.Id == p.Id)));
            if (group != null) group.Add(page);
            else if (groups.Count < 5) groups.Add([page]);
        }

        var mixes = new List<HomeItem>();
        foreach (var group in groups)
        {
            var names = group.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Songs you know by these artists, the ones you play and like most first.
            var known = taste.TrackInfo.Values
                .Where(t => SplitArtists(t.Artist).Any(names.Contains) && !taste.Rejected(t))
                .Select(t => (Track: t, Score: taste.Tracks.GetValueOrDefault(t.Key) + 0.2) )
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score * Jitter(rng))
                .Select(x => x.Track)
                .Take(size)
                .ToList();

            // Their popular songs, then their closest neighbours' (by walk score).
            var fresh = group.SelectMany(p => p.TopTracks.Select((t, r) => (t, s: rules.Popularity(r) * 2)))
                .Concat(group.SelectMany(p => p.Related.Take(size / 5))
                    .DistinctBy(r => r.Id)
                    .Where(r => spotify.Cached(r.Id) != null)
                    .SelectMany(r => spotify.Cached(r.Id)!.TopTracks.Select((t, rank) => (t, s: rules.Popularity(rank) * (1 + Math.Log(1 + scores.GetValueOrDefault(r.Id))) / 10 * rules.Weight(r.Name)))
                        .OrderByDescending(x => x.s).Take(3)))
                .Where(x => x.s > 0 && !taste.KnownTracks.Contains("sp:" + x.t.Id) && !taste.KnownTitles.Contains(TitleKey(x.t.Title, x.t.Artist)))
                .OrderByDescending(x => x.s * Jitter(rng))
                .Select(x => x.t.ToTrack())
                .Where(t => !taste.Rejected(t))
                .Take(size)
                .ToList();

            var songs = NotTooMany(Blend(known, fresh, rules.FreshShare), rules.PerArtist(size)).Take(size).ToList();
            if (songs.Count < 8) continue;

            var featured = group.Select(p => p.Name)
                .Concat(group.SelectMany(p => p.Related.Take(2)).Select(r => r.Name).Where(n => rules.Weight(n) > 0))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            mixes.Add(new HomeItem
            {
                Kind = HomeItemKind.Mix,
                Title = $"Daily Mix {mixes.Count + 1}",
                Subtitle = L.Keep($"{string.Join(", ", featured)} and more"),
                Description = rules.FreshShare switch
                {
                    < 0.1 => L.Keep($"{group.Select(p => p.Name)}: songs you love."),
                    > 0.9 => L.Keep($"{group.Select(p => p.Name)} and artists like them: songs you haven't heard yet."),
                    _ => L.Keep($"{group.Select(p => p.Name)}, with songs you love and some you haven't heard yet."),
                },
                ImageUrl = group[0].ImageUrl,
                Tracks = Spread(songs),
                Id = $"daily-{mixes.Count + 1}",
                CoverText = $"MIX|{mixes.Count + 1}",
            });
        }
        return mixes;
    }

    /// <summary>On Repeat (last month's most played), Rewind (favourites you haven't played in a month), and a mix per top artist.</summary>
    private List<HomeItem> MoreMixes(IReadOnlyList<ListenEvent> history, IReadOnlyList<Track> liked, IReadOnlyList<Track> library,
                                     List<ArtistRef> seeds, Taste taste, Random rng, int size)
    {
        const int least = 8;
        var rules = taste.Rules;
        var mixes = new List<HomeItem>();
        // Your own copies of songs know their length and album; the history only has the basics.
        var yours = liked.Concat(library).GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.First());
        Track From(ListenEvent e) => yours.GetValueOrDefault(e.Key)
            ?? new Track { Title = e.Title, Artist = e.Artist, SpotifyId = e.SpotifyId, ImageUrl = e.ImageUrl };
        var month = DateTime.UtcNow.AddDays(-30);

        void Add(string id, string title, string cover, string subtitle, string description, List<Track> songs, string? image = null)
        {
            if (songs.Count < least) return;
            mixes.Add(new HomeItem
            {
                Kind = HomeItemKind.Mix,
                Id = id,
                Title = title,
                Subtitle = subtitle,
                Description = description,
                ImageUrl = image ?? songs.Select(t => t.ImageUrl).FirstOrDefault(u => u != null),
                Tracks = songs,
                CoverText = cover,
            });
        }

        var recent = history.Where(e => e.AtUtc >= month).ToList();
        var repeat = recent.Where(_ => rules.Settings.UsePlays).Where(e => e.Fraction >= 0.5 || e.Seconds >= 90)
            .GroupBy(e => e.Key).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count())
            .Select(g => From(g.First())).Where(t => !taste.Rejected(t))
            .DistinctBy(t => TitleKey(t.Title, t.Artist)).Take(size).ToList();
        Add("on-repeat", "On Repeat", "ON\nREPEAT", L.Keep($"{Names(repeat)}"), L.Keep($"The songs you've played the most this past month, your number one first."), repeat);

        var heard = recent.Select(e => TitleKey(e.Title, e.Artist)).ToHashSet();
        var rewind = NotTooMany(liked.Where(_ => rules.Settings.UseLiked).Concat(history.Where(e => rules.Settings.UsePlays && e.AtUtc < month && e.Fraction >= 0.8).Select(From))
                .DistinctBy(t => TitleKey(t.Title, t.Artist))
                .Where(t => !heard.Contains(TitleKey(t.Title, t.Artist)) && !taste.Rejected(t))
                .OrderBy(_ => rng.Next()), rules.PerArtist(size))
            .Take(size).ToList();
        Add("rewind", "Rewind", "REWIND", L.Keep($"{Names(rewind)}"), L.Keep($"Songs you love that you haven't played in over a month."), Spread(rewind));

        // A mix named after an artist has a little more that's new in it than a Daily Mix.
        var share = rules.FreshShare is > 0 and < 1 ? Math.Min(1, rules.FreshShare + 0.15) : rules.FreshShare;
        bool IsNew(Track t) => !taste.KnownTracks.Contains(t.Key) && !taste.KnownTitles.Contains(TitleKey(t.Title, t.Artist)) && !taste.Rejected(t);
        foreach (var seed in seeds.Take(6))
        {
            var page = spotify.Cached(seed.Id)!;
            var known = taste.TrackInfo.Values
                .Where(t => SplitArtists(t.Artist).Contains(page.Name, StringComparer.OrdinalIgnoreCase) && !taste.Rejected(t))
                .Select(t => (Track: yours.GetValueOrDefault(t.Key) ?? t, Score: taste.Tracks.GetValueOrDefault(t.Key) + 0.2))
                .Where(x => x.Score > 0).OrderByDescending(x => x.Score * Jitter(rng)).Select(x => x.Track).Take(size).ToList();
            var popular = page.TopTracks.Select((t, rank) => (Track: t.ToTrack(), Score: rules.Popularity(rank)))
                .Where(x => IsNew(x.Track)).OrderByDescending(x => x.Score).Select(x => x.Track).ToList();
            var similar = page.Related.Take(Math.Max(8, size / 3)).Where(r => rules.Weight(r.Name) > 0)
                .SelectMany(r => spotify.Cached(r.Id)?.TopTracks.Select((t, rank) => (Track: t.ToTrack(), Score: rules.Popularity(rank) * Jitter(rng) * rules.Weight(r.Name)))
                    .Where(x => IsNew(x.Track)).OrderByDescending(x => x.Score).Take(2) ?? [])
                .OrderByDescending(x => x.Score).Select(x => x.Track).ToList();
            var songs = Blend(known, Interleave(popular, similar, 2, 3).ToList(), share).Take(size).ToList();
            var others = page.Related.Where(r => rules.Weight(r.Name) > 0).Take(2).Select(r => r.Name).ToList();
            Add("artist-" + page.Id, $"{page.Name} Mix", CoverLines(page.Name),
                others.Count > 0 ? L.Keep($"With {string.Join(", ", others)} and more") : L.Keep($"Their songs, and some like them"),
                L.Keep($"{page.Name}: the songs you know, the ones you might not, and artists their fans listen to."), Spread(songs), page.ImageUrl);
        }
        return mixes;
    }

    /// <summary>An artist's name as the letters on a mix cover: long names on two lines, broken near the middle.</summary>
    private static string CoverLines(string name)
    {
        name = name.ToUpperInvariant().Replace("|", "");
        if (name.Length <= 7) return name;
        var breaks = Enumerable.Range(1, name.Length - 2).Where(i => name[i] == ' ').ToList();
        if (breaks.Count == 0) return name;
        var at = breaks.MinBy(i => Math.Abs(i - name.Length / 2));
        return name[..at] + "\n" + name[(at + 1)..];
    }

    // ================================================================ helpers

    private static HomeItem TrackItem(Track t, List<Track> row, int index) => new()
    {
        Kind = HomeItemKind.Track,
        Title = t.Title,
        Subtitle = t.Artist,
        ImageUrl = t.ImageUrl,
        Id = t.SpotifyId,
        Tracks = row,
        Index = index,
    };

    private static HomeItem ArtistItem(ArtistPage p, string subtitle) => new()
    {
        Kind = HomeItemKind.Artist,
        Title = p.Name,
        Subtitle = subtitle,
        ImageUrl = p.ImageUrl,
        Id = p.Id,
    };

    private static HomeItem ReleaseItem(ArtistRelease r, string artist) => new()
    {
        Kind = HomeItemKind.Album,
        Title = r.Name,
        Subtitle = $"{(r.Type == "SINGLE" ? "Single" : r.Type == "EP" ? "EP" : "Album")} · {artist} · {r.Year}",
        Artist = artist,
        ImageUrl = r.ImageUrl,
        Id = r.Id,
    };

    /// <summary>"Because you like X": the seed whose "Fans also like" lists this artist, if any.</summary>
    private string BecauseOf(string artistId, List<ArtistRef> seeds) =>
        seeds.Select(s => spotify.Cached(s.Id)).FirstOrDefault(p => p != null && p.Related.Any(r => r.Id == artistId)) is { } by
            ? L.Keep($"Fans of {by.Name} like them")
            : L.Keep($"Suggested for you");

    private static double Jitter(Random rng) => 0.85 + rng.NextDouble() * 0.3;

    private static T PickWeighted<T>(IReadOnlyList<T> items, Func<T, int, double> weight, Random rng)
    {
        var weights = items.Select((x, i) => weight(x, i)).ToList();
        var r = rng.NextDouble() * weights.Sum();
        for (var i = 0; i < items.Count; i++)
        {
            r -= weights[i];
            if (r <= 0) return items[i];
        }
        return items[^1];
    }

    /// <summary>
    /// Songs you know and new ones in turn, so that <paramref name="share"/> of them are new from start to finish.
    /// When one side runs out the other goes on, unless it wasn't wanted at all.
    /// </summary>
    private static IEnumerable<Track> Blend(List<Track> known, List<Track> fresh, double share)
    {
        int i = 0, j = 0;
        var seen = new HashSet<string>();
        while (true)
        {
            var left = i < known.Count && share < 1;
            var right = j < fresh.Count && share > 0;
            if (!left && !right) yield break;
            var next = right && (!left || j + 1 <= share * (i + j + 1) + 1e-9) ? fresh[j++] : known[i++];
            if (seen.Add(TitleKey(next.Title, next.Artist))) yield return next;
        }
    }

    /// <summary>Passes on at most <paramref name="most"/> songs of each main artist.</summary>
    private static IEnumerable<Track> NotTooMany(IEnumerable<Track> songs, int most)
    {
        var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in songs)
        {
            var artist = PrimaryArtist(t.Artist);
            if ((count[artist] = count.GetValueOrDefault(artist) + 1) <= most) yield return t;
        }
    }

    /// <summary>Takes <paramref name="a"/> items from the first list, then <paramref name="b"/> from the second, and so on.</summary>
    private static IEnumerable<Track> Interleave(List<Track> first, List<Track> second, int a, int b)
    {
        int i = 0, j = 0;
        while (i < first.Count || j < second.Count)
        {
            for (var k = 0; k < a && i < first.Count; k++) yield return first[i++];
            for (var k = 0; k < b && j < second.Count; k++) yield return second[j++];
        }
    }

    /// <summary>Reorders so the same main artist never plays twice in a row when that can be avoided.</summary>
    private static List<Track> Spread(List<Track> songs)
    {
        var left = songs.ToList();
        var result = new List<Track>();
        while (left.Count > 0)
        {
            var last = result.Count > 0 ? PrimaryArtist(result[^1].Artist) : null;
            var next = left.FirstOrDefault(t => !PrimaryArtist(t.Artist).Equals(last, StringComparison.OrdinalIgnoreCase)) ?? left[0];
            left.Remove(next);
            result.Add(next);
        }
        return result;
    }

    private static List<string> SplitArtists(string artists) =>
        artists.Split(',').Select(a => a.Trim()).Where(a => a.Length > 0).ToList();

    private static string PrimaryArtist(string artists) => SplitArtists(artists).FirstOrDefault() ?? "";

    private static string TitleKey(string title, string artist) => NotInterestedService.TitleKey(title, artist);

    /// <summary>The first few artists of some songs, for a text (see <see cref="L.Keep"/>).</summary>
    private static List<string> Names(IEnumerable<Track> songs) => songs.Select(t => PrimaryArtist(t.Artist)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
}
