// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// "Copy Link": the web page of a song, album, playlist or artist, to send to someone. Your own playlists and
/// files have none.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Spotify's page when the song came from there (that's exactly the song), YouTube Music's otherwise.</summary>
    public static string? LinkOf(Track t) =>
        t.IsLocal ? null
        : t.SpotifyId is { Length: > 0 } spotify ? $"https://open.spotify.com/track/{spotify}"
        : t.YouTubeId is { Length: > 0 } youtube ? $"https://music.youtube.com/watch?v={youtube}"
        : null;

    /// <summary>Where an album or playlist lives (or was imported from).</summary>
    public static string? LinkOf(PlaylistInfo p) => p.Kind switch
    {
        CollectionKind.Playlist => $"https://open.spotify.com/playlist/{p.Id}",
        CollectionKind.Album => $"https://open.spotify.com/album/{p.Id}",
        CollectionKind.YouTubePlaylist => $"https://www.youtube.com/playlist?list={p.Id}",
        CollectionKind.MusicAlbum => $"https://music.youtube.com/browse/{p.Id}",
        CollectionKind.MusicPlaylist => p.Id.StartsWith("VL", StringComparison.Ordinal) ? $"https://music.youtube.com/playlist?list={p.Id[2..]}" : $"https://music.youtube.com/browse/{p.Id}",
        CollectionKind.DeezerPlaylist or CollectionKind.DeezerAlbum when p.Id.StartsWith("deezer:", StringComparison.Ordinal) =>
            $"https://www.deezer.com/{(p.Kind == CollectionKind.DeezerAlbum ? "album" : "playlist")}/{p.Id["deezer:".Length..]}",
        // (Apple Music's and SoundCloud's are kept by their address.)
        CollectionKind.ApplePlaylist or CollectionKind.AppleAlbum or CollectionKind.SoundCloudPlaylist when Uri.IsWellFormedUriString(p.Id, UriKind.Absolute) => p.Id,
        _ => null,
    };

    /// <summary>A tile on Home or Explore.</summary>
    public static string? LinkOf(HomeItem item) => item.Kind switch
    {
        HomeItemKind.Track when item.Tracks is { } songs && item.Index < songs.Count => LinkOf(songs[item.Index]),
        HomeItemKind.MusicAlbum when item.Id is { Length: > 0 } id => $"https://music.youtube.com/browse/{id}",
        HomeItemKind.MusicPlaylist when item.Id is { Length: > 0 } id => id.StartsWith("VL", StringComparison.Ordinal) ? $"https://music.youtube.com/playlist?list={id[2..]}" : $"https://music.youtube.com/browse/{id}",
        HomeItemKind.MusicArtist when item.Id is { Length: > 0 } id && id.StartsWith("UC", StringComparison.Ordinal) => $"https://music.youtube.com/channel/{id}",
        _ => null,
    };

    /// <summary>The open page's: an artist's, an album's or a playlist's.</summary>
    public string? ViewLink =>
        ViewIsArtist ? _viewArtistId is { Length: > 0 } id ? $"https://music.youtube.com/channel/{id}" : null
        : CurrentUserPlaylist == null && CurrentCollection is { } p ? LinkOf(p)
        : null;

    /// <summary>Puts the link on the clipboard.</summary>
    public void CopyLink(string? link)
    {
        if (link == null) return;
        try
        {
            System.Windows.Clipboard.SetDataObject(link, true);
            Note(L.T("Link copied"));
        }
        catch (Exception e) // another app has the clipboard open
        {
            Fail(L.T("Couldn't copy the link"), e);
        }
    }
}
