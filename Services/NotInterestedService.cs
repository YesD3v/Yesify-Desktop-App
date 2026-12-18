// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text.RegularExpressions;
using Yesify.Models;

namespace Yesify.Services;

public enum NotKind { Song, Artist, Album, Style, Tile }

/// <summary>Something you can be not interested in: a song, its artists, its album, its type of music, or a tile on Home.</summary>
/// <param name="Key">What it's recognized by (see the keys in <see cref="NotInterestedService"/>).</param>
/// <param name="Detail">For the list in Settings: whose song or album it is.</param>
public sealed record NotEntry(NotKind Kind, string Key, string Name, string Detail = "")
{
    /// <summary>A song's own id as well, so it's known by that too.</summary>
    public string? Id { get; init; }
    public DateTime AtUtc { get; init; }

    [System.Text.Json.Serialization.JsonIgnore] public string ShownName => Kind == NotKind.Style || Name == "Something on Home" ? L.T(Name) : Name;
    [System.Text.Json.Serialization.JsonIgnore] public string ShownDetail => Kind == NotKind.Tile ? L.T(Detail) : Detail;
}

/// <summary>
/// What you said you're not interested in: songs, artists, albums, types of music, and tiles on Home. Everything
/// Yesify picks for you leaves it out (Home, Explore, mixes, radio, what plays after the queue); what you open
/// or search for yourself isn't touched. Kept in not-interested.json, on this PC only.
/// </summary>
public sealed class NotInterestedService(Func<string, string?> styleOf)
{
    private const string FileName = "not-interested.json";

    public sealed class Data
    {
        /// <summary>Everything turned down, the latest first. What's below is worked out from it.</summary>
        public List<NotEntry> Entries { get; set; } = [];

        // As Yesify kept them before there were entries; read once and turned into those.
        public HashSet<string> Songs { get; set; } = [];
        public List<string> SongArtists { get; set; } = [];
        public HashSet<string> Artists { get; set; } = [];
        public HashSet<string> Items { get; set; } = [];
    }

    private readonly Data _data = Load();
    private Rules? _rules;

    private static Data Load()
    {
        var d = Storage.Load<Data>(FileName);
        if (d.Entries.Count == 0 && d.Songs.Count + d.Artists.Count + d.Items.Count > 0)
        {
            // Songs were kept as "artist|title", in small letters, next to their ids.
            var text = CultureInfo.CurrentCulture.TextInfo;
            foreach (var key in d.Songs.Where(k => k.Contains('|')))
            {
                var at = key.IndexOf('|');
                d.Entries.Add(new NotEntry(NotKind.Song, key, text.ToTitleCase(key[(at + 1)..]), text.ToTitleCase(key[..at])));
            }
            foreach (var a in d.Artists) d.Entries.Add(new NotEntry(NotKind.Artist, ArtistKey(a), a));
            foreach (var i in d.Items)
                if (!i.StartsWith("Artist:", StringComparison.Ordinal) && !i.StartsWith("MusicArtist:", StringComparison.Ordinal))
                    d.Entries.Add(new NotEntry(NotKind.Tile, i, "Something on Home"));
        }
        // (The songs' ids stay: an entry from back then can't tell which one was its own.)
        d.Songs.RemoveWhere(k => k.Contains('|'));
        d.SongArtists.Clear();
        d.Artists.Clear();
        d.Items.Clear();
        return d;
    }

    public IReadOnlyList<NotEntry> Entries => _data.Entries;
    public int Count => _data.Entries.Count;

    // ---------------------------------------------------------------- keys

    /// <summary>"artist|title", without "(feat. …)" and other extras, so other versions of a song count too.</summary>
    public static string TitleKey(string title, string artist)
    {
        var t = title;
        var cut = t.IndexOfAny(['(', '[']);
        if (cut > 0) t = t[..cut];
        var dash = t.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0) t = t[..dash];
        var main = artist.Split(',')[0].Trim();
        return $"{main}|{t.Trim()}".ToLowerInvariant();
    }

    public static string ArtistKey(string artist) => artist.Trim().ToLowerInvariant();

    /// <summary>"artist|album", editions of an album counting as the same one.</summary>
    public static string AlbumKey(string album, string artist)
    {
        var name = Regex.Replace(album, @"\s*[\(\[][^\)\]]*[\)\]]|\s+-\s+(single|ep)$", "", RegexOptions.IgnoreCase).Trim();
        return $"{(SplitArtists(artist).FirstOrDefault() ?? "").ToLowerInvariant()}|{(name.Length > 0 ? name : album).ToLowerInvariant()}";
    }

    public static string ItemKey(HomeItem item) => $"{item.Kind}:{item.Id ?? item.Title}";

    // One act, for all its commas and ampersands.
    private static readonly Regex OneAct = new(
        @"tyler, the creator|earth, wind & fire|crosby, stills(,| &) nash( & young)?|emerson, lake & palmer|peter, paul (&|and) mary|blood, sweat & tears|simon & garfunkel|(daryl )?hall & (john )?oates" +
        @"|mumford & sons|macklemore & ryan lewis|iron & wine|brooks & dunn|above & beyond|angus & julia stone|sam & dave|ike & tina turner|captain & tennille|belle & sebastian|matt & kim|marina & the diamonds|coheed & cambria",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Everyone credited on a song: "A, B &amp; C" is three artists ("Tyler, The Creator" is one, and so is "Bob Marley &amp; The Wailers").</summary>
    public static List<string> SplitArtists(string artists)
    {
        var names = new List<string>();
        if (artists.IndexOfAny([',', '&', '.']) < 0 && !artists.Contains(" ft ", StringComparison.OrdinalIgnoreCase))
        {
            if (artists.Trim() is { Length: > 0 } only) names.Add(only);
            return names;
        }
        var text = OneAct.Replace(artists, m => m.Value.Replace(',', '\u0001').Replace('&', '\u0002'));
        // In a list the "&" before the last name is only an "and". Between two names it may be one act's ("Bob Marley
        // & The Wailers"), unless the second is somebody in their own right.
        var and = text.Contains(',') ? @"\s+&\s+" : @"\s+&\s+(?!(the\b(?!\s+(weeknd|game|kid laroi|chainsmokers|alchemist|neptunes|notorious|roots|black eyed peas|lonely island|neighbourhood|1975|marías|avalanches)\b)|his\b|her\b|friends\b))";
        foreach (var part in Regex.Split(text, $@",|{and}|\s+feat\.?\s+|\s+ft\.?\s+", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture))
            if (part.Replace('\u0001', ',').Replace('\u0002', '&').Trim() is { Length: > 0 } name && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        return names;
    }

    // ---------------------------------------------------------------- asking

    /// <summary>Everything turned down, as sets to look things up in. It doesn't change, so any thread may use it.</summary>
    public sealed class Rules
    {
        private readonly HashSet<string> _songs, _artists, _albums, _styles, _tiles;
        private readonly Func<string, string?> _styleOf;

        internal Rules(Data d, Func<string, string?> styleOf)
        {
            HashSet<string> Of(NotKind kind) => d.Entries.Where(e => e.Kind == kind).Select(e => e.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            (_songs, _artists, _albums, _styles, _tiles, _styleOf) = (Of(NotKind.Song), Of(NotKind.Artist), Of(NotKind.Album), Of(NotKind.Style), Of(NotKind.Tile), styleOf);
            _songs.UnionWith(d.Entries.Select(e => e.Id).OfType<string>());
            _songs.UnionWith(d.Songs);
            SongArtists = d.Entries.Where(e => e.Kind == NotKind.Song).Select(e => SplitArtists(e.Detail).FirstOrDefault()).OfType<string>().ToList();
        }

        /// <summary>The main artists of the songs turned down: each one counts against them a little.</summary>
        public IReadOnlyList<string> SongArtists { get; }
        public bool HasStyles => _styles.Count > 0;

        public bool Song(Track t) => _songs.Contains(t.Key) || _songs.Contains(TitleKey(t.Title, t.Artist));
        public bool Album(string album, string artist) => album.Length > 0 && _albums.Contains(AlbumKey(album, artist));
        public bool Style(string? style) => style != null && _styles.Contains(style);

        /// <summary>The artist, or the type of music they make (as far as that's known).</summary>
        public bool Artist(string artist) => _artists.Contains(ArtistKey(artist)) || _styles.Count > 0 && Style(_styleOf(artist));

        /// <summary>Whether anything about the song was turned down: itself, anyone on it, its album or its type of music.</summary>
        public bool Rejects(Track t) =>
            Song(t) || Album(t.Album, t.Artist)
            || _artists.Count > 0 && SplitArtists(t.Artist).Any(a => _artists.Contains(ArtistKey(a)))
            || _styles.Count > 0 && Style(_styleOf(t.Artist));

        public bool Rejects(HomeItem i) => _tiles.Contains(ItemKey(i)) || i.Kind switch
        {
            HomeItemKind.Track => i.Tracks != null && i.Index < i.Tracks.Count && Rejects(i.Tracks[i.Index]),
            HomeItemKind.Artist or HomeItemKind.MusicArtist => Artist(i.Title),
            HomeItemKind.Album or HomeItemKind.MusicAlbum or HomeItemKind.NamedAlbum =>
                Album(i.Title, i.By) || SplitArtists(i.By).Any(a => _artists.Contains(ArtistKey(a))) || Style(i.Style ?? _styleOf(i.By)),
            HomeItemKind.MusicCategory => Style(Styles.Match(i.KeptTitle)),
            _ => false,
        };
    }

    public Rules Current => _rules ??= new Rules(_data, styleOf);

    public bool Has(NotEntry e) => _data.Entries.Any(x => x.Kind == e.Kind && x.Key.Equals(e.Key, StringComparison.OrdinalIgnoreCase));

    /// <summary>What can be turned down about a song: itself, everyone on it, its album, and its type of music if that's known.</summary>
    public static List<NotEntry> About(Track t, string? style)
    {
        var all = new List<NotEntry> { new(NotKind.Song, TitleKey(t.Title, t.Artist), t.Title, t.Artist) { Id = t.Key } };
        all.AddRange(SplitArtists(t.Artist).Take(5).Select(a => new NotEntry(NotKind.Artist, ArtistKey(a), a)));
        if (t.Album.Length > 0 && t.Album != "YouTube") all.Add(new NotEntry(NotKind.Album, AlbumKey(t.Album, t.Artist), t.Album, t.PrimaryArtist));
        if (style != null) all.Add(new NotEntry(NotKind.Style, style, style));
        return all;
    }

    /// <summary>The same for a tile: an album, an artist, a genre's card, or the mix or playlist itself.</summary>
    public static List<NotEntry> About(HomeItem i, string? style)
    {
        var all = new List<NotEntry>();
        switch (i.Kind)
        {
            case HomeItemKind.Track when i.Tracks != null && i.Index < i.Tracks.Count: return About(i.Tracks[i.Index], style);
            case HomeItemKind.Artist or HomeItemKind.MusicArtist:
                all.Add(new NotEntry(NotKind.Artist, ArtistKey(i.Title), i.Title));
                break;
            case HomeItemKind.Album or HomeItemKind.MusicAlbum or HomeItemKind.NamedAlbum:
                all.Add(new NotEntry(NotKind.Album, AlbumKey(i.Title, i.By), i.Title, i.By));
                all.AddRange(SplitArtists(i.By).Take(4).Select(a => new NotEntry(NotKind.Artist, ArtistKey(a), a)));
                break;
            case HomeItemKind.MusicCategory: break; // only its type of music
            default:
                all.Add(new NotEntry(NotKind.Tile, ItemKey(i), i.Title, i.Kind == HomeItemKind.Mix ? "Mix" : "Playlist"));
                return all;
        }
        if (style != null) all.Add(new NotEntry(NotKind.Style, style, style));
        return all;
    }

    // ---------------------------------------------------------------- changing it

    public void Add(NotEntry entry)
    {
        _data.Entries.RemoveAll(x => x.Kind == entry.Kind && x.Key.Equals(entry.Key, StringComparison.OrdinalIgnoreCase));
        _data.Entries.Insert(0, entry with { AtUtc = DateTime.UtcNow });
        Save();
    }

    public void Remove(NotEntry entry)
    {
        _data.Entries.RemoveAll(x => x.Kind == entry.Kind && x.Key.Equals(entry.Key, StringComparison.OrdinalIgnoreCase));
        if (_data.Entries.All(e => e.Kind != NotKind.Song || e.Id != null)) _data.Songs.Clear(); // the last one from before there were entries
        Save();
    }

    public void Clear()
    {
        _data.Entries.Clear();
        _data.Songs.Clear();
        Save();
    }

    private void Save()
    {
        _rules = null;
        Storage.SaveInBackground(FileName, new Data { Entries = [.. _data.Entries], Songs = [.. _data.Songs] });
    }
}
