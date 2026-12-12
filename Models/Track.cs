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

    /// <summary>YouTube Music links, when the song came from there (for "Go to artist / album").</summary>
    public string? ArtistId { get; init; }
    public string? AlbumId { get; init; }

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isLiked;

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
    public string Key => SpotifyId != null ? "sp:" + SpotifyId
        : YouTubeId != null && Album == "YouTube" ? "yt:" + YouTubeId
        : $"{Artist}|{Title}".ToLowerInvariant();

    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}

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
}

/// <summary>
/// One lyric line. Synced lines have <see cref="Time"/> and <see cref="End"/>; their <see cref="Words"/> carry
/// per-word timing (exact when the source has it, otherwise spread over the line) for the karaoke sweep.
/// </summary>
public sealed record LyricLine(TimeSpan? Time, string Text)
{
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

/// <summary>A row in the Queue panel; <see cref="Index"/> points into the list it came from.</summary>
public sealed record QueueItem(Track Track, QueueSource Source, int Index);

/// <summary>Placeholder item: the header at the top of the song list.</summary>
public sealed class HeaderMarker;

/// <summary>Library page (virtualized): the title and toolbar, a row of tiles (or one list row), the matching songs.</summary>
public sealed class LibraryHeaderMarker;
public sealed class LibrarySongsMarker;
public sealed record LibraryRowGroup(IReadOnlyList<LibraryItem> Items, bool IsList);

/// <summary>Placeholder item: the "More songs" divider on Search, above the results found beyond your library.</summary>
public sealed class SearchMoreMarker;

/// <summary>Placeholder item: rows of tiles above the songs (and the songs' label).</summary>
public sealed class TopSectionsMarker;

/// <summary>Placeholder item: rows of tiles under the songs (an artist's albums, search's albums and playlists).</summary>
public sealed class SectionsMarker;

public enum LibraryItemKind { Liked, UserPlaylist, Saved, NewPlaylist, Import, Album }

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
        LibraryItemKind.UserPlaylist => "user:" + Id,
        LibraryItemKind.Saved => "saved:" + Id,
        _ => Id ?? Title,
    };
}

public enum RepeatMode { Off, All, One }
