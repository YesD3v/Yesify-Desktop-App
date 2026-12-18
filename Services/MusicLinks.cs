// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Yesify.Models;

namespace Yesify.Services;

public enum MusicService { Spotify, YouTube, YouTubeMusic, AppleMusic, SoundCloud, Deezer }

/// <summary>A link someone pasted: which app it's from, what it points to, and its id there.</summary>
/// <param name="Kind">"playlist", "album", "song", or "short" (a share link that has to be followed first).</param>
public sealed record MusicLink(MusicService Service, string Kind, string Id, string Url)
{
    public string ServiceName => MusicLinks.Name(Service);

    /// <summary>"Apple Music playlist", "Deezer album", "SoundCloud song"...</summary>
    public string Description => Kind switch
    {
        "playlist" => L.F($"{ServiceName} playlist"), "album" => L.F($"{ServiceName} album"), "song" => L.F($"{ServiceName} song"), "short" => L.F($"{ServiceName} link"),
        _ => $"{ServiceName} {Kind}",
    };
}

/// <summary>
/// Recognizes links from the music apps people come from, and reads public playlists, albums and songs from
/// Apple Music, SoundCloud and Deezer (Spotify and YouTube have their own readers). Everything comes from
/// what each service shows any visitor, without an account: Deezer's public API, and the data in Apple Music's
/// and SoundCloud's own web pages. Where a page only shows part of a playlist, that's what comes in, and the
/// playlist says so. Songs play through YouTube, matched by title and artist like Spotify's.
/// </summary>
public sealed partial class MusicLinks
{
    private readonly HttpClient _http = Net.Compressed(20);

    public MusicLinks()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.8");
    }

    public static string Name(MusicService s) => s switch
    {
        MusicService.Spotify => "Spotify",
        MusicService.YouTube => "YouTube",
        MusicService.YouTubeMusic => "YouTube Music",
        MusicService.AppleMusic => "Apple Music",
        MusicService.SoundCloud => "SoundCloud",
        _ => "Deezer",
    };

    // ---------------------------------------------------------------- recognizing links

    /// <summary>What a pasted link points to, or null if it isn't a link Yesify can read.</summary>
    public static MusicLink? Parse(string text)
    {
        text = text.Trim();
        if (SpotifyEmbedService.ParseLink(text) is { } sp)
        {
            var kind = sp.Kind == "track" ? "song" : sp.Kind;
            return kind is "playlist" or "album" or "song" ? new MusicLink(MusicService.Spotify, kind, sp.Id, text) : null;
        }
        if (!text.StartsWith("http", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return null;
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host.StartsWith("m.")) host = host[2..];
        var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);

        if (host is "youtube.com" or "youtu.be" or "music.youtube.com")
        {
            var service = host == "music.youtube.com" ? MusicService.YouTubeMusic : MusicService.YouTube;
            // A song shared from a mix (list=RD...) is that song; any other list is a playlist.
            if (query["list"] is { Length: > 0 } list && !(list.StartsWith("RD") && query["v"] != null)) return new MusicLink(service, "playlist", list, text);
            if (segs is ["browse", var browse] && browse.StartsWith("MPREb")) return new MusicLink(service, "album", browse, text);
            if (query["v"] is { Length: 11 } v) return new MusicLink(service, "song", v, text);
            if (host == "youtu.be" && segs is [{ Length: 11 } shortId]) return new MusicLink(service, "song", shortId, text);
            if (segs is ["shorts" or "live", { Length: 11 } other]) return new MusicLink(service, "song", other, text);
            return null;
        }

        if (host is "music.apple.com" or "geo.music.apple.com" or "itunes.apple.com")
        {
            // /us/playlist/name/pl.xxx, /us/album/name/123 (?i=456 for one song), /us/song/name/456
            var rest = segs.Length > 0 && segs[0].Length == 2 ? segs[1..] : segs;
            var canonical = $"https://music.apple.com{uri.AbsolutePath}";
            if (rest is ["playlist", .., var pl] && pl.StartsWith("pl.")) return new MusicLink(MusicService.AppleMusic, "playlist", canonical, canonical);
            if (rest is ["album", .., var album] && album.All(char.IsDigit))
                return query["i"] is { Length: > 0 } song
                    ? new MusicLink(MusicService.AppleMusic, "song", song, canonical)
                    : new MusicLink(MusicService.AppleMusic, "album", canonical, canonical);
            if (rest is ["song", .., var s] && s.All(char.IsDigit)) return new MusicLink(MusicService.AppleMusic, "song", s, canonical);
            return null;
        }

        if (host is "soundcloud.com" or "on.soundcloud.com")
        {
            if (host == "on.soundcloud.com") return new MusicLink(MusicService.SoundCloud, "short", text, text);
            var canonical = $"https://soundcloud.com{uri.AbsolutePath.TrimEnd('/')}";
            if (segs is [_, "sets", _]) return new MusicLink(MusicService.SoundCloud, "playlist", canonical, canonical);
            if (segs is [var user, var track] && user is not ("discover" or "search" or "you" or "charts" or "stream") &&
                track is not ("sets" or "tracks" or "albums" or "likes" or "reposts" or "popular-tracks" or "followers" or "following"))
                return new MusicLink(MusicService.SoundCloud, "song", canonical, canonical);
            return null;
        }

        if (host is "link.deezer.com" or "deezer.page.link" or "dzr.page.link")
            return new MusicLink(MusicService.Deezer, "short", text, text);
        if (host == "deezer.com")
        {
            // /en/playlist/123, /playlist/123, /album/123, /track/123
            var rest = segs.Length > 0 && segs[0].Length is 2 or 5 && !segs[0].All(char.IsDigit) && segs[0] is not ("track" or "album") ? segs[1..] : segs;
            if (rest is [var kind, var id] && id.All(char.IsDigit))
                return kind switch
                {
                    "playlist" => new MusicLink(MusicService.Deezer, "playlist", id, text),
                    "album" => new MusicLink(MusicService.Deezer, "album", id, text),
                    "track" => new MusicLink(MusicService.Deezer, "song", id, text),
                    _ => null,
                };
        }
        return null;
    }

    /// <summary>Follows a share link (on.soundcloud.com, link.deezer.com...) to the page it opens.</summary>
    public async Task<MusicLink?> ExpandAsync(MusicLink link, CancellationToken ct)
    {
        if (link.Kind != "short") return link;
        using var resp = await _http.GetAsync(link.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        var final = resp.RequestMessage?.RequestUri?.ToString();
        var parsed = final != null ? Parse(final) : null;
        if (parsed is { Kind: not "short" }) return parsed;
        // Some share pages send you on with a script rather than a redirect: they still name the page they open.
        if (!resp.IsSuccessStatusCode || final?.Contains("404") == true) return null;
        var html = await resp.Content.ReadAsStringAsync(ct);
        var og = OpenGraphUrl().Match(html);
        return og.Success && Parse(WebUtility.HtmlDecode(og.Groups[1].Value)) is { Kind: not "short" } found && found.Service == link.Service ? found : null;
    }

    [GeneratedRegex(@"<meta[^>]+property=""og:url""[^>]+content=""([^""]+)""")]
    private static partial Regex OpenGraphUrl();

    // ---------------------------------------------------------------- reading them

    /// <summary>A playlist or album: what it is, its songs, and a note when only part of it could be read.</summary>
    public sealed record Collection(PlaylistInfo Info, List<Track> Tracks, string? Note);

    public Task<Collection> GetCollectionAsync(MusicLink link, CancellationToken ct) => link.Service switch
    {
        MusicService.AppleMusic => AppleCollectionAsync(link, ct),
        MusicService.SoundCloud => SoundCloudSetAsync(link, ct),
        MusicService.Deezer => DeezerCollectionAsync(link, ct),
        _ => throw new NotSupportedException(),
    };

    public Task<Track> GetSongAsync(MusicLink link, CancellationToken ct) => link.Service switch
    {
        MusicService.AppleMusic => AppleSongAsync(link, ct),
        MusicService.SoundCloud => SoundCloudSongAsync(link, ct),
        MusicService.Deezer => DeezerSongAsync(link.Id, ct),
        _ => throw new NotSupportedException(),
    };

    /// <summary>The link a saved collection was imported from.</summary>
    public static MusicLink? FromSaved(PlaylistInfo p) => p.Kind switch
    {
        CollectionKind.ApplePlaylist => new MusicLink(MusicService.AppleMusic, "playlist", p.Id, p.Id),
        CollectionKind.AppleAlbum => new MusicLink(MusicService.AppleMusic, "album", p.Id, p.Id),
        CollectionKind.SoundCloudPlaylist => new MusicLink(MusicService.SoundCloud, "playlist", p.Id, p.Id),
        CollectionKind.DeezerPlaylist => new MusicLink(MusicService.Deezer, "playlist", p.Id["deezer:".Length..], p.Id),
        CollectionKind.DeezerAlbum => new MusicLink(MusicService.Deezer, "album", p.Id["deezer:".Length..], p.Id),
        _ => null,
    };

    // ---------------------------------------------------------------- Apple Music (the web page's own data)

    [GeneratedRegex("""<script type="application/json" id="serialized-server-data">(.*?)</script>""", RegexOptions.Singleline)]
    private static partial Regex AppleData();

    [GeneratedRegex("""<script id=schema:song type="application/ld\+json">(.*?)</script>""", RegexOptions.Singleline)]
    private static partial Regex AppleSongSchema();

    private async Task<JsonArray> ApplePageAsync(string url, CancellationToken ct)
    {
        var html = await _http.GetStringAsync(url, ct);
        var m = AppleData().Match(html);
        var root = m.Success ? JsonNode.Parse(m.Groups[1].Value) : null;
        return root?["data"]?[0]?["data"]?["sections"]?.AsArray()
               ?? throw new InvalidOperationException("Couldn't read that Apple Music page. Is it public?");
    }

    private static string? AppleArt(JsonNode? artwork, int size) =>
        ((string?)artwork?["dictionary"]?["url"])?.Replace("{w}", size.ToString()).Replace("{h}", size.ToString()).Replace("{f}", "jpg");

    private static IEnumerable<JsonNode> AppleTrackItems(JsonArray sections) =>
        sections.Where(s => (string?)s?["itemKind"] == "trackLockup").SelectMany(s => s!["items"]?.AsArray() ?? []).OfType<JsonNode>();

    private static Track AppleTrack(JsonNode t, string? album, string? albumArt) => new()
    {
        Title = (string?)t["title"] ?? "Unknown",
        Artist = (string?)t["artistName"] ?? (string?)t["subtitleLinks"]?[0]?["title"] ?? "",
        Album = (string?)t["tertiaryLinks"]?[0]?["title"] ?? album ?? "",
        Duration = TimeSpan.FromMilliseconds((double?)t["duration"] ?? 0),
        ImageUrl = AppleArt(t["artwork"], 300) ?? albumArt,
        IsExplicit = (bool?)t["showExplicitBadge"],
    };

    private async Task<Collection> AppleCollectionAsync(MusicLink link, CancellationToken ct)
    {
        var sections = await ApplePageAsync(link.Url, ct);
        var header = sections.FirstOrDefault(s => (string?)s?["itemKind"] == "containerDetailHeaderLockup")?["items"]?[0];
        var name = (string?)header?["title"] ?? "Apple Music";
        var by = (string?)header?["subtitleLinks"]?[0]?["title"] ?? "Apple Music";
        var isAlbum = link.Kind == "album";
        var cover = AppleArt(header?["artwork"], 600);
        var tracks = AppleTrackItems(sections).Where(t => (bool?)t["isDisabled"] != true)
            .Select(t => AppleTrack(t, isAlbum ? name : null, isAlbum ? AppleArt(header?["artwork"], 300) : null)).ToList();
        var total = (int?)header?["trackCount"] ?? tracks.Count;
        var info = new PlaylistInfo
        {
            Id = link.Id,
            Name = name,
            Owner = by,
            ImageUrl = cover,
            Kind = isAlbum ? CollectionKind.AppleAlbum : CollectionKind.ApplePlaylist,
        };
        var note = !isAlbum && total > tracks.Count ? L.F($"first {tracks.Count} of {total} songs") : null;
        return new Collection(info, tracks, note);
    }

    private async Task<Track> AppleSongAsync(MusicLink link, CancellationToken ct)
    {
        if (link.Url.Contains("/album/"))
        {
            // music.apple.com/us/album/name/123?i=456: the album page, and that song on it.
            var sections = await ApplePageAsync(link.Url, ct);
            var header = sections.FirstOrDefault(s => (string?)s?["itemKind"] == "containerDetailHeaderLockup")?["items"]?[0];
            var song = AppleTrackItems(sections).FirstOrDefault(t => (string?)t["contentDescriptor"]?["identifiers"]?["storeAdamID"] == link.Id)
                       ?? throw new InvalidOperationException("Couldn't find that song on its Apple Music album.");
            return AppleTrack(song, (string?)header?["title"], AppleArt(header?["artwork"], 300));
        }
        var html = await _http.GetStringAsync(link.Url, ct);
        var m = AppleSongSchema().Match(html);
        var d = m.Success ? JsonNode.Parse(m.Groups[1].Value) : null;
        if (d == null) throw new InvalidOperationException("Couldn't read that Apple Music song.");
        var artists = d["audio"]?["byArtist"];
        var artist = artists is JsonArray list ? (string?)list[0]?["name"] : (string?)artists?["name"];
        return new Track
        {
            Title = WebUtility.HtmlDecode((string?)d["name"] ?? "Unknown"),
            Artist = WebUtility.HtmlDecode(artist ?? ""),
            Album = WebUtility.HtmlDecode((string?)d["audio"]?["inAlbum"]?["name"] ?? ""),
            Duration = (string?)d["timeRequired"] is { } iso ? XmlConvert.ToTimeSpan(iso) : TimeSpan.Zero,
            ImageUrl = ((string?)d["image"])?.Replace("1200x630bb", "300x300bb"),
        };
    }

    // ---------------------------------------------------------------- SoundCloud (the web page's own data)

    [GeneratedRegex("""window\.__sc_hydration = (\[.*?\]);</script>""", RegexOptions.Singleline)]
    private static partial Regex SoundCloudData();

    private async Task<JsonNode> SoundCloudPageAsync(string url, string what, CancellationToken ct)
    {
        var html = await _http.GetStringAsync(url, ct);
        var m = SoundCloudData().Match(html);
        var items = m.Success ? JsonNode.Parse(m.Groups[1].Value)?.AsArray() : null;
        return items?.FirstOrDefault(x => (string?)x?["hydratable"] == what)?["data"]
               ?? throw new InvalidOperationException("Couldn't read that SoundCloud page. Is it public?");
    }

    private static string? SoundCloudArt(string? url) => url?.Replace("-large.", "-t500x500.");

    private static Track SoundCloudTrack(JsonNode t)
    {
        var meta = t["publisher_metadata"];
        return new Track
        {
            Title = (string?)t["title"] ?? "Unknown",
            // The artist the uploader named, if any; otherwise whoever uploaded it.
            Artist = (string?)meta?["artist"] is { Length: > 0 } a ? a : (string?)t["user"]?["username"] ?? "",
            Album = (string?)meta?["album_title"] ?? "",
            Duration = TimeSpan.FromMilliseconds((double?)t["full_duration"] ?? (double?)t["duration"] ?? 0),
            ImageUrl = SoundCloudArt((string?)t["artwork_url"] ?? (string?)t["user"]?["avatar_url"]),
        };
    }

    private async Task<Collection> SoundCloudSetAsync(MusicLink link, CancellationToken ct)
    {
        var set = await SoundCloudPageAsync(link.Url, "playlist", ct);
        var all = set["tracks"]?.AsArray() ?? [];
        // The page has the details of the first few songs only; the rest are bare numbers.
        var tracks = all.OfType<JsonNode>().Where(t => t["title"] != null).Select(SoundCloudTrack).ToList();
        var total = (int?)set["track_count"] ?? all.Count;
        var info = new PlaylistInfo
        {
            Id = link.Id,
            Name = (string?)set["title"] ?? "SoundCloud",
            Owner = (string?)set["user"]?["username"] ?? "SoundCloud",
            ImageUrl = SoundCloudArt((string?)set["artwork_url"]) ?? tracks.FirstOrDefault()?.ImageUrl,
            Kind = CollectionKind.SoundCloudPlaylist,
        };
        var note = total > tracks.Count ? L.F($"first {tracks.Count} of {total} songs") : null;
        return new Collection(info, tracks, note);
    }

    private async Task<Track> SoundCloudSongAsync(MusicLink link, CancellationToken ct) =>
        SoundCloudTrack(await SoundCloudPageAsync(link.Url, "sound", ct));

    // ---------------------------------------------------------------- Deezer (its public API)

    private async Task<JsonNode> DeezerAsync(string path, CancellationToken ct)
    {
        var json = JsonNode.Parse(await _http.GetStringAsync("https://api.deezer.com/" + path, ct))
                   ?? throw new InvalidOperationException("Deezer didn't answer.");
        if (json["error"] is { } error)
            throw new InvalidOperationException((string?)error["message"] is { } msg && msg.Contains("no data", StringComparison.OrdinalIgnoreCase)
                ? "Deezer couldn't find that. Is it public?" : $"Deezer said: {(string?)error["message"]}");
        return json;
    }

    private static Track DeezerTrack(JsonNode t, string? album = null, string? cover = null) => new()
    {
        Title = (string?)t["title"] ?? "Unknown",
        Artist = (string?)t["artist"]?["name"] ?? "",
        Album = (string?)t["album"]?["title"] ?? album ?? "",
        Duration = TimeSpan.FromSeconds((double?)t["duration"] ?? 0),
        ImageUrl = (string?)t["album"]?["cover_medium"] ?? cover,
        IsExplicit = (bool?)t["explicit_lyrics"],
    };

    private async Task<Collection> DeezerCollectionAsync(MusicLink link, CancellationToken ct)
    {
        var isAlbum = link.Kind == "album";
        var head = await DeezerAsync($"{(isAlbum ? "album" : "playlist")}/{link.Id}", ct);
        var name = (string?)head["title"] ?? "Deezer";
        var cover = (string?)head[isAlbum ? "cover_xl" : "picture_xl"] ?? (string?)head[isAlbum ? "cover_medium" : "picture_medium"];
        var albumCover = isAlbum ? (string?)head["cover_medium"] : null;
        var tracks = new List<Track>();
        // All the songs, a page at a time.
        for (var index = 0; tracks.Count < 5000; index += 100)
        {
            var page = await DeezerAsync($"{(isAlbum ? "album" : "playlist")}/{link.Id}/tracks?index={index}&limit=100", ct);
            var data = page["data"]?.AsArray() ?? [];
            tracks.AddRange(data.OfType<JsonNode>().Where(t => (bool?)t["readable"] != false || t["title"] != null)
                .Select(t => DeezerTrack(t, isAlbum ? name : null, albumCover)));
            if (data.Count == 0 || page["next"] == null) break;
        }
        var info = new PlaylistInfo
        {
            Id = "deezer:" + link.Id,
            Name = name,
            Owner = (string?)(isAlbum ? head["artist"]?["name"] : head["creator"]?["name"]) ?? "Deezer",
            ImageUrl = cover,
            Kind = isAlbum ? CollectionKind.DeezerAlbum : CollectionKind.DeezerPlaylist,
        };
        return new Collection(info, tracks, null);
    }

    private async Task<Track> DeezerSongAsync(string id, CancellationToken ct) => DeezerTrack(await DeezerAsync($"track/{id}", ct));
}
