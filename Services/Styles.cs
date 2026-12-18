// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace Yesify.Services;

/// <summary>
/// Which type of music an artist makes ("Hip-hop", "Rock"...). Neither YouTube nor Spotify says so on its public
/// pages, so it's the genre Apple Music's public search gives for the artist's name (no account, no key), boiled
/// down to a couple of dozen everyone knows. Each artist is looked up once and remembered on this PC.
/// </summary>
public sealed class Styles
{
    /// <summary>Every type of music Yesify tells apart, the biggest first.</summary>
    public static readonly string[] All =
    [
        "Hip-hop", "Pop", "R&B and soul", "Rock", "Alternative", "Dance", "Latin", "Country", "Afrobeats", "K-pop", "Metal", "Reggae",
        "Folk", "Jazz", "Blues", "Classical", "Gospel", "Indian", "J-pop", "Soundtracks", "Ambient", "Holiday", "Kids", "World",
    ];

    // Words in a genre's name, the more telling ones first ("Christian Rap" is gospel, "Latin Jazz" is Latin).
    private static readonly (string Style, string[] Words)[] Words =
    [
        ("K-pop", ["k-pop", "kpop", "korean"]),
        ("J-pop", ["j-pop", "jpop", "j-rock", "anime", "japan", "kayokyoku", "enka"]),
        ("Gospel", ["christian", "gospel", "worship", "praise"]),
        ("Holiday", ["holiday", "christmas"]),
        ("Kids", ["children", "kids", "family", "lullab", "sing-along"]),
        ("Soundtracks", ["soundtrack", "score", "musicals", "video game", "bande originale"]),
        ("Latin", ["latin", "reggaeton", "mexican", "música", "salsa", "bachata", "cumbia", "bolero", "tejano", "flamenco", "brazil", "sertanejo", "mpb", "samba", "pagode", "corrido", "urbano"]),
        ("Afrobeats", ["afro", "africa", "amapiano", "highlife", "alté"]),
        ("Reggae", ["reggae", "dancehall", "caribbean", "soca", "lovers rock", "ska"]),
        ("Indian", ["india", "bollywood", "punjabi", "tamil", "telugu", "hindi", "bhojpuri", "haryanvi", "devotional", "ghazal", "sufi", "malayalam", "kannada", "marathi", "bengali", "urdu", "desi"]),
        ("Hip-hop", ["hip-hop", "hip hop", "rap", "drill", "grime"]),
        ("Metal", ["metal"]),
        ("Alternative", ["alternative", "indie", "punk", "emo", "grunge", "new wave", "goth", "shoegaze", "college rock", "britpop"]),
        ("Country", ["country", "bluegrass", "americana", "honky"]),
        ("R&B and soul", ["r&b", "soul", "funk", "motown", "disco", "doo wop"]),
        ("Jazz", ["jazz", "bop", "swing", "big band", "ragtime", "dixieland"]),
        ("Blues", ["blues"]),
        ("Classical", ["classical", "opera", "orchestra", "baroque", "chamber", "choral", "symphon", "renaissance", "minimalism"]),
        ("Folk", ["folk", "singer/songwriter", "songwriter", "acoustic", "celtic"]),
        ("Ambient", ["new age", "ambient", "meditation", "healing", "relax", "nature", "environmental", "instrumental", "easy listening"]),
        ("Dance", ["dance", "electro", "électro", "house", "techno", "trance", "dubstep", "drum", "jungle", "bass", "garage", "breakbeat", "downtempo", "rave", "edm"]),
        ("Rock", ["rock", "surf", "psychedelic"]),
        ("Pop", ["pop", "adult contemporary", "vocal", "chanson", "schlager", "variété"]),
        ("World", ["world", "worldwide", "monde", "arabic", "turkish", "middle east", "polynesian", "francophone", "fado", "russian"]),
    ];

    /// <summary>Apple's own numbers for the genres on its charts (their names come in each country's language).</summary>
    private static readonly Dictionary<string, string> Numbers = new()
    {
        ["18"] = "Hip-hop", ["14"] = "Pop", ["15"] = "R&B and soul", ["21"] = "Rock", ["20"] = "Alternative", ["17"] = "Dance", ["7"] = "Dance", ["12"] = "Latin",
        ["6"] = "Country", ["51"] = "K-pop", ["1153"] = "Metal", ["24"] = "Reggae", ["10"] = "Folk", ["11"] = "Jazz", ["2"] = "Blues", ["5"] = "Classical", ["9"] = "Classical",
        ["22"] = "Gospel", ["1262"] = "Indian", ["27"] = "J-pop", ["28"] = "J-pop", ["29"] = "J-pop", ["30"] = "J-pop", ["16"] = "Soundtracks", ["13"] = "Ambient", ["25"] = "Ambient",
        ["8"] = "Holiday", ["4"] = "Kids", ["19"] = "World", ["23"] = "Pop", ["1122"] = "Latin",
    };

    public static string? ByNumber(string? genreId) => genreId != null && Numbers.TryGetValue(genreId, out var style) ? style : null;

    /// <summary>The style a genre's name ("Hip-Hop/Rap", "R&amp;B &amp; soul") belongs to; null if it isn't one (a mood, say).</summary>
    public static string? Match(string? genre)
    {
        if (string.IsNullOrWhiteSpace(genre)) return null;
        var name = genre.ToLowerInvariant();
        return Words.FirstOrDefault(w => w.Words.Any(x => name.Contains(x, StringComparison.Ordinal))).Style;
    }

    // ---------------------------------------------------------------- looking artists up

    private const string FileName = "artist-styles.json";
    private const int Most = 3000;
    private static readonly TimeSpan AskAgain = TimeSpan.FromDays(45); // when nothing was found

    /// <param name="Style">"" when Apple doesn't know the artist.</param>
    public sealed record Entry(string Style, DateTime AtUtc);

    private readonly HttpClient _http = Net.Client(12);
    private readonly Lazy<ConcurrentDictionary<string, Entry>> _known = new(() => new(Storage.Load<Dictionary<string, Entry>>(FileName)));
    private readonly ConcurrentDictionary<string, Task<string?>> _asking = new();
    private readonly SemaphoreSlim _gate = new(2);
    private DateTime _restUntilUtc;

    public Styles() => _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Yesify/1.0");

    private static string KeyOf(string artist) => artist.Split(',')[0].Trim().ToLowerInvariant();

    /// <summary>What's remembered of the artist (the first one, if there are several), without asking anyone; null if nothing.</summary>
    public string? Known(string artist) => _known.Value.TryGetValue(KeyOf(artist), out var e) && e.Style.Length > 0 ? e.Style : null;

    private bool IsSettled(string key) => _known.Value.TryGetValue(key, out var e) && (e.Style.Length > 0 || DateTime.UtcNow - e.AtUtc < AskAgain);

    /// <summary>The artist's style, looked up if it isn't known yet; null if it can't be found.</summary>
    public Task<string?> GetAsync(string artist)
    {
        var name = artist.Split(',')[0].Trim();
        var key = KeyOf(artist);
        if (key.Length == 0 || key is "various artists" or "unknown artist" || IsSettled(key)) return Task.FromResult(Known(artist));
        return _asking.GetOrAdd(key, _ => AskAsync(name, key));
    }

    private async Task<string?> AskAsync(string name, string key)
    {
        await _gate.WaitAsync();
        try
        {
            if (DateTime.UtcNow < _restUntilUtc) return null;
            using var resp = await _http.GetAsync("https://itunes.apple.com/search?media=music&entity=musicArtist&country=us&limit=5&term=" + Uri.EscapeDataString(name));
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                _restUntilUtc = DateTime.UtcNow.AddMinutes(2); // too many at once: later
                return null;
            }
            resp.EnsureSuccessStatusCode();
            var found = JsonNode.Parse(await resp.Content.ReadAsStringAsync())?["results"]?.AsArray() ?? [];
            // The artist with that very name; failing that, whatever the search thinks is closest.
            var hit = found.FirstOrDefault(a => Letters((string?)a?["artistName"]) == Letters(name)) ?? found.FirstOrDefault();
            var style = ByNumber(((long?)hit?["primaryGenreId"])?.ToString()) ?? Match((string?)hit?["primaryGenreName"]) ?? (hit?["primaryGenreName"] != null ? "World" : "");
            if (_known.Value.Count >= Most)
                foreach (var old in _known.Value.OrderBy(e => e.Value.AtUtc).Take(200).Select(e => e.Key).ToList()) _known.Value.TryRemove(old, out var _);
            _known.Value[key] = new Entry(style, DateTime.UtcNow);
            Storage.SaveInBackground(FileName, new Dictionary<string, Entry>(_known.Value));
            return style.Length > 0 ? style : null;
        }
        catch (Exception e)
        {
            Log.Info("taste", $"couldn't look up what {name} makes: {Log.Describe(e)}");
            return null;
        }
        finally
        {
            _gate.Release();
            _asking.TryRemove(key, out var _);
        }

        static string Letters(string? s) => new((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>Looks up the ones that aren't known yet, at most <paramref name="max"/> of them, unhurried.</summary>
    public async Task LearnAsync(IEnumerable<string> artists, int max, CancellationToken ct)
    {
        var wanted = artists.DistinctBy(KeyOf).Where(a => !IsSettled(KeyOf(a))).Take(max).ToList();
        foreach (var pair in wanted.Chunk(2))
        {
            ct.ThrowIfCancellationRequested();
            await Task.WhenAll(pair.Select(GetAsync));
            if (DateTime.UtcNow < _restUntilUtc) return;
            await Task.Delay(160, ct);
        }
    }
}
