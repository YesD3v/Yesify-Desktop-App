// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Yesify.Models;

public sealed partial class Track : ObservableObject
{
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public string Album { get; init; } = "";
    public TimeSpan Duration { get; init; }
    public string? SpotifyId { get; init; }

    /// <summary>From Spotify; null when unknown (YouTube tracks, songs liked before this was recorded).</summary>
    public bool? IsExplicit { get; init; }

    // Playlist embeds have no per-track artwork, so covers are filled in later.
    [ObservableProperty] private string? _imageUrl;

    // Set when the track came from YouTube directly, or once a Spotify track has been matched.
    public string? YouTubeId { get; set; }

    /// <summary>A song from your own files: where it is on this PC. Everything else is null.</summary>
    public string? LocalPath { get; init; }

    [JsonIgnore] public bool IsLocal => LocalPath != null;

    /// <summary>YouTube Music links, when the song came from there (for "Go to artist / album").</summary>
    public string? ArtistId { get; init; }
    public string? AlbumId { get; init; }

    /// <summary>"496M plays", in YouTube Music's lists of an artist's songs.</summary>
    [JsonIgnore] public string Plays { get; init; } = "";

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isLiked;

    /// <summary>Downloaded to play offline (shown with a mark in song lists).</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isDownloaded;

    /// <summary>Smart shuffle mixed it in (marked in the queue).</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isSmartPick;

    /// <summary>Offline mode is on and this song isn't on this PC (shown faded).</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isAway;

    /// <summary>The artist's photo, once it's been looked up (the playing song's).</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private string? _artistImage;

    /// <summary>Where its row is in the card an album's songs sit in.</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private CardPlace _card;

    /// <summary>On an album page: a song you haven't saved anywhere (shown grayed out).</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isDimmed;

    // Row number in the list currently on screen.
    [ObservableProperty]
    [property: JsonIgnore]
    private int _number;

    /// <summary>Empty when the length isn't known (YouTube Music's top-song lists don't give it).</summary>
    [JsonIgnore] public string DurationText => Duration > TimeSpan.Zero ? Format(Duration) : "";

    [JsonIgnore] public string PrimaryArtist => Artist.Split(',')[0].Trim();

    /// <summary>Identity used for Liked Songs, stable across different playlists.</summary>
    [JsonIgnore]
    public string Key => LocalPath != null ? "file:" + LocalPath.ToLowerInvariant()
        : SpotifyId != null ? "sp:" + SpotifyId
        : YouTubeId != null && Album == "YouTube" ? "yt:" + YouTubeId
        : $"{Artist}|{Title}".ToLowerInvariant();

    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}

public enum CardPlace { None, Top, Middle, Bottom, Only }

// Stored in settings.json by number; keep these values stable.
public enum CollectionKind
{
    Playlist = 1, Album = 2, YouTubePlaylist = 4, MusicAlbum = 8, MusicPlaylist = 16,
    // Imported from other apps (Id: the page's address for Apple Music and SoundCloud, "deezer:123" for Deezer)
    ApplePlaylist = 32, AppleAlbum = 64, SoundCloudPlaylist = 128, DeezerPlaylist = 256, DeezerAlbum = 512,
}

public static class CollectionKinds
{
    public static bool IsAlbum(this CollectionKind k) => k is CollectionKind.Album or CollectionKind.MusicAlbum or CollectionKind.AppleAlbum or CollectionKind.DeezerAlbum;
}

public sealed class PlaylistInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Owner { get; init; } = "";
    public string? ImageUrl { get; init; }
    public CollectionKind Kind { get; init; } = CollectionKind.Playlist;
    /// <summary>When it was added to your library (unknown for ones added before this was kept).</summary>
    public DateTime? Added { get; set; }
}

/// <summary>
/// One lyric line. Synced lines have <see cref="Time"/> and <see cref="End"/>; their <see cref="Words"/> carry
/// per-word timing (exact when the source has it, otherwise spread over the line) for the karaoke sweep.
/// </summary>
public sealed record LyricLine(TimeSpan? Time, string Text) : System.ComponentModel.INotifyPropertyChanged
{
    private string? _translation;

    /// <summary>The line in your language (Settings, Lyrics), once it's there.</summary>
    public string? Translation
    {
        get => _translation;
        set
        {
            if (_translation == value) return;
            _translation = value;
            PropertyChanged?.Invoke(this, new(nameof(Translation)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public TimeSpan? End { get; set; }
    public IReadOnlyList<LyricWord> Words { get; set; } = [];

    /// <summary>
    /// A second voice (the part sung in parentheses, like a backing "(yeah)"): shown smaller under the
    /// line, and lit by its own timing.
    /// </summary>
    public IReadOnlyList<LyricWord> BackgroundWords { get; init; } = [];

    /// <summary>The second voice comes before the main words ("(Yeah) I'm on one"): it shows above the line.</summary>
    public bool BackgroundFirst { get; init; }

    public bool HasBackgroundAbove => BackgroundWords.Count > 0 && BackgroundFirst;
    public bool HasBackgroundBelow => BackgroundWords.Count > 0 && !BackgroundFirst;

    /// <summary>Instrumental break: shown as three dots that fill up.</summary>
    public bool IsBreak { get; init; }

    /// <summary>True when <see cref="Words"/> carry real per-word timing from the source (not estimated).</summary>
    public bool IsWordTimed { get; init; }
}

public sealed record LyricWord(string Text, TimeSpan Start, TimeSpan End, bool IsBackground = false);

public enum QueueSource { Queued, Context, History }

/// <summary>
/// A row in the Queue panel; <see cref="Index"/> points into the list it came from (for a played song it's 0: the
/// song itself tells the rows apart).
/// </summary>
public sealed record QueueItem(Track Track, QueueSource Source, int Index);

/// <summary>Placeholder item: the header at the top of the song list.</summary>
public sealed class HeaderMarker;

/// <summary>Library page (virtualized): the title and toolbar, a row of tiles (or one list row), the matching songs.</summary>
public sealed class LibraryHeaderMarker;
public sealed class LibrarySongsMarker;
public sealed class LibraryEndMarker;
public sealed record LibraryRowGroup(IReadOnlyList<LibraryItem> Items, bool IsList);

/// <summary>Placeholder item: rows of tiles above the songs (and the songs' label).</summary>
public sealed class TopSectionsMarker;

/// <summary>Placeholder item: rows of tiles under the songs (an artist's albums, search's albums and playlists).</summary>
public sealed class SectionsMarker;

public enum LibraryItemKind { Liked, UserPlaylist, Saved, NewPlaylist, Import, Album, Local, Downloads }

/// <summary>A tile in the Library grid.</summary>
public sealed record LibraryItem(LibraryItemKind Kind, string Title, string Subtitle, string? Image, string? Id = null, PlaylistInfo? Saved = null, Track? AlbumTrack = null)
{
    /// <summary>For an album tile: your saved songs from it (shown if it can't be found online).</summary>
    public IReadOnlyList<Track>? AlbumSongs { get; init; }

    /// <summary>Pinned to the top of the Library.</summary>
    public bool IsPinned { get; init; }

    /// <summary>Stable identity for pins.</summary>
    public string PinKey => Kind switch
    {
        LibraryItemKind.Liked => "liked",
        LibraryItemKind.Local => "local",
        LibraryItemKind.Downloads => "downloads",
        LibraryItemKind.UserPlaylist => "user:" + Id,
        LibraryItemKind.Saved => "saved:" + Id,
        _ => Id ?? Title,
    };
}

public enum RepeatMode { Off, All, One }

/// <summary>
/// Songs already in a playlist, to tell whether another one is the same song. The same song can come
/// from Spotify, YouTube Music or YouTube, or from an album's standard and deluxe editions, each with
/// its own id: those count as one when the title (without "(feat. ...)" or " - Remix"-style tags) is
/// the same, an artist is shared and the lengths are within 2 seconds. Different versions of a song
/// (a remix, a live take, a radio edit) have other lengths, so they stay apart.
/// </summary>
public sealed class SongSet
{
    private readonly HashSet<string> _ids = [];
    private readonly Dictionary<string, List<Track>> _byTitle = [];

    public SongSet(IEnumerable<Track> tracks)
    {
        foreach (var t in tracks) Add(t);
    }

    public bool Contains(Track t)
    {
        if (Ids(t).Any(_ids.Contains)) return true;
        var title = BaseTitle(t.Title);
        return title.Length > 0 && _byTitle.TryGetValue(title, out var list) && list.Any(o => SameSong(o, t));
    }

    public void Add(Track t)
    {
        foreach (var id in Ids(t)) _ids.Add(id);
        var title = BaseTitle(t.Title);
        if (title.Length == 0) return;
        if (!_byTitle.TryGetValue(title, out var list)) _byTitle[title] = list = [];
        list.Add(t);
    }

    private static IEnumerable<string> Ids(Track t)
    {
        yield return t.Key;
        if (t.SpotifyId != null) yield return "sp:" + t.SpotifyId;
        if (t.YouTubeId != null) yield return "yt:" + t.YouTubeId;
    }

    private static bool SameSong(Track a, Track b)
    {
        if (!ArtistsOf(a.Artist).Overlaps(ArtistsOf(b.Artist))) return false;
        if (a.Duration <= TimeSpan.Zero || b.Duration <= TimeSpan.Zero) return true;
        return Math.Abs((a.Duration - b.Duration).TotalSeconds) <= 2;
    }

    /// <summary>"Lift Off (feat. Beyoncé)" and "Lift Off" both give "liftoff".</summary>
    public static string BaseTitle(string title)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(title, @"[\(\[][^\)\]]*[\)\]]", " ");
        var dash = s.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0) s = s[..dash];
        return Letters(s);
    }

    private static HashSet<string> ArtistsOf(string artists) =>
        System.Text.RegularExpressions.Regex.Split(artists, @",|&|\bfeat\.?|\bft\.?|\bwith\b| x ", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(Letters).Where(a => a.Length > 0).ToHashSet();

    private static string Letters(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s.Normalize(System.Text.NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
}
