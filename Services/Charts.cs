// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Yesify.Services;

/// <summary>An album on Apple Music's chart: only what it's called and who made it, its cover and its date.</summary>
/// <param name="Kind">"Album", "EP" or "Single".</param>
/// <param name="Place">1 is the most played.</param>
public sealed record ChartAlbum(string Title, string Artist, string Kind, string? Style, DateTime? Released, string? Art, int Place)
{
    /// <summary>The cover at about this many pixels.</summary>
    public string? Cover(int size) => Art == null ? null : Regex.Replace(Art, @"/\d+x\d+(bb|cc)?", $"/{size}x{size}bb");
}

/// <summary>One of the lists under "What's hot".</summary>
/// <param name="Style">The type of music it's for; null for all of them.</param>
public sealed record HotList(string Id, string Name, string PlaylistId, string? Style = null)
{
    public string ShownName => L.T(Name);
}

/// <summary>
/// What's popular right now, for Explore, from pages anyone can open: Apple Music's chart of the most played
/// albums in a country, and the songs on Spotify's best-known playlists (read by <see cref="SpotifyEmbedService"/>).
/// YouTube Music's own Explore has more of it, but to somebody who isn't signed in it shows whatever was uploaded last.
/// </summary>
public sealed class Charts
{
    public static readonly HotList[] Lists =
    [
        new("hits", "Hits", "37i9dQZF1DXcBWIGoYBM5M"),
        new("new", "New this week", "37i9dQZF1DX4JAvHpjipBk"),
        new("hiphop", "Hip-hop", "37i9dQZF1DX0XUsuxWHRQd", "Hip-hop"),
        new("pop", "Pop", "37i9dQZF1DWUa8ZRTfalHk", "Pop"),
        new("rnb", "R&B", "37i9dQZF1DX4SBhb3fqCJd", "R&B and soul"),
        new("rock", "Rock", "37i9dQZF1DXcF6B6QPhFDv", "Rock"),
        new("alternative", "Alternative", "37i9dQZF1DX82GYcclJ3Ug", "Alternative"),
        new("dance", "Dance", "37i9dQZF1DX4dyzvuaRJ0n", "Dance"),
        new("latin", "Latin", "37i9dQZF1DX10zKzsJ2jva", "Latin"),
        new("country", "Country", "37i9dQZF1DX1lVhptIYRda", "Country"),
        new("afrobeats", "Afrobeats", "37i9dQZF1DWYkaDif7Ztbp", "Afrobeats"),
        new("kpop", "K-pop", "37i9dQZF1DX9tPFwDMOaN1", "K-pop"),
        new("metal", "Metal", "37i9dQZF1DWTcqUzwhNmKv", "Metal"),
        new("dancehall", "Dancehall", "37i9dQZF1DXan38dNVDdl4", "Reggae"),
        new("punjabi", "Punjabi", "37i9dQZF1DX5cZuAHLNjGz", "Indian"),
        new("global", "Global 50", "37i9dQZEVXbMDoHDwVN2tF"),
    ];

    /// <summary>The countries Settings offers, besides this PC's own.</summary>
    public static readonly string[] Countries =
        ["us", "gb", "ca", "au", "fr", "de", "es", "it", "nl", "be", "ch", "se", "no", "dk", "pl", "pt", "br", "mx", "ar", "co", "jp", "kr", "in", "ng", "za", "tr"];

    /// <summary>The country chosen in Settings, or this PC's.</summary>
    public static string Country(string chosen)
    {
        if (chosen.Length == 2) return chosen.ToLowerInvariant();
        var here = RegionInfo.CurrentRegion.TwoLetterISORegionName;
        return here.Length == 2 && here.All(char.IsLetter) ? here.ToLowerInvariant() : "us";
    }

    /// <summary>A country's name in the language in use. (.NET knows it as well, but keeps to the language it was first asked in.)</summary>
    public static string CountryName(string code)
    {
        code = code.ToUpperInvariant();
        try
        {
            var name = new char[96];
            var length = uloc_getDisplayCountry("und_" + code, L.Code, name, name.Length, out var error);
            if (error <= 0 && length > 0 && length < name.Length) return new string(name, 0, length);
        }
        catch { /* an older Windows */ }
        try { return new RegionInfo(code).EnglishName; }
        catch { return code; }
    }

    [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern int uloc_getDisplayCountry([MarshalAs(UnmanagedType.LPStr)] string locale, [MarshalAs(UnmanagedType.LPStr)] string language, [Out] char[] name, int room, out int error);

    private readonly HttpClient _http = Net.Compressed(20);

    public Charts() => _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Yesify/1.0");

    // Played all night by people asleep, not listened to.
    private static readonly Regex Noise = new(@"\b(lullab\w*|(white|brown|pink|green) noise|rain sounds?|sleep(ing)?|meditation|relax(ing|ation)|study music|calm baby|sounds? of nature)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The hundred most played albums in a country, the most played first.</summary>
    public async Task<List<ChartAlbum>> AlbumsAsync(string country, CancellationToken ct)
    {
        var json = JsonNode.Parse(await _http.GetStringAsync($"https://rss.applemarketingtools.com/api/v2/{country}/music/most-played/100/albums.json", ct));
        var albums = new List<ChartAlbum>();
        foreach (var a in json?["feed"]?["results"]?.AsArray() ?? [])
        {
            var title = ((string?)a?["name"] ?? "").Trim();
            var artist = ((string?)a?["artistName"] ?? "").Trim();
            if (title.Length == 0 || artist.Length == 0 || Noise.IsMatch(title) || Noise.IsMatch(artist)) continue;
            var kind = "Album";
            if (Regex.Match(title, @"\s+-\s+(Single|EP)$", RegexOptions.IgnoreCase) is { Success: true } end)
            {
                kind = end.Groups[1].Value.Equals("EP", StringComparison.OrdinalIgnoreCase) ? "EP" : "Single";
                title = title[..end.Index];
            }
            var genres = (a?["genres"]?.AsArray() ?? []).Where(g => (string?)g?["genreId"] != "34").ToList(); // 34 is "Music"
            var style = genres.Select(g => Styles.ByNumber((string?)g?["genreId"])).FirstOrDefault(s => s != null)
                        ?? genres.Select(g => Styles.Match((string?)g?["name"])).FirstOrDefault(s => s != null);
            DateTime? released = DateTime.TryParse((string?)a?["releaseDate"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
            albums.Add(new ChartAlbum(title, artist, kind, style, released, (string?)a?["artworkUrl100"], albums.Count + 1));
        }
        return albums;
    }
}
