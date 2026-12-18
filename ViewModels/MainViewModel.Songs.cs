// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// The open page's songs as they're listed: found by name, and in the order picked. <see cref="Tracks"/> stays as
/// the page gave it; <see cref="ShownSongs"/> is what's on screen. Playing, queueing and downloading follow the
/// order, and take every song whether or not the search shows it.
/// </summary>
public sealed partial class MainViewModel
{
    public BulkObservableCollection<Track> ShownSongs { get; } = new();

    /// <summary>What's typed in the page's search field.</summary>
    [ObservableProperty] private string _viewQuery = "";

    /// <summary>"order" (the page's own), "added", "title", "artist", "album" or "length".</summary>
    [ObservableProperty] private string _viewSort = "order";

    /// <summary>Backwards: Z to A, longest first.</summary>
    [ObservableProperty] private bool _viewSortDown;

    private string _sortedPage = ""; // the page the search and order belong to

    /// <summary>The page has songs worth searching or sorting (not just an artist's top five).</summary>
    public bool CanSortView => !ViewIsArtist && Tracks.Count > 1 && ViewSongsTitle.Length == 0;
    public bool IsViewSorted => ViewSort != "order" || ViewSortDown;
    public string ViewFindHint => ViewIsAlbum ? L.T("Find in album") : L.T("Find a song");

    /// <summary>The search found nothing.</summary>
    public string ViewNoMatch => ViewQuery.Trim().Length > 0 && ShownSongs.Count == 0 && Tracks.Count > 0 ? L.F($"No song here matches “{ViewQuery.Trim()}”.") : "";

    partial void OnViewQueryChanged(string value) => RefreshShownSongs();
    partial void OnViewIsArtistChanged(bool value) => OnPropertyChanged(nameof(CanSortView));
    partial void OnViewSongsTitleChanged(string value) => OnPropertyChanged(nameof(CanSortView));

    partial void OnViewIsAlbumChanged(bool value)
    {
        OnPropertyChanged(nameof(ViewFindHint));
        PlaceCards();
    }

    /// <summary>The orders the sort menu offers for this page.</summary>
    public IReadOnlyList<(string Id, string Name)> SortChoices
    {
        get
        {
            var choices = new List<(string, string)> { ("order", ViewIsAlbum ? L.T("Album order")
                : ViewIsLikedHeader || ViewIsDownloads ? L.T("Newest first")
                : CurrentUserPlaylist != null || CurrentCollection != null ? L.T("Playlist order") : L.T("As listed")) };
            if (CurrentUserPlaylist != null) choices.Add(("added", L.T("Newest first")));
            choices.Add(("title", L.T("Title")));
            choices.Add(("artist", L.T("Artist")));
            if (!ViewIsAlbum) choices.Add(("album", L.T("Album")));
            choices.Add(("length", L.T("Length")));
            return choices;
        }
    }

    /// <summary>Picks an order; picking it again turns it round.</summary>
    [RelayCommand]
    private void SortView(string? by)
    {
        if (by == null) return;
        var again = by == ViewSort;
        ViewSortDown = again && !ViewSortDown;
        ViewSort = by;
        Renumber();
        OnPropertyChanged(nameof(IsViewSorted));
        RefreshShownSongs();
    }

    /// <summary>All of the page's songs, in the order picked.</summary>
    private List<Track> SortedTracks()
    {
        var list = Tracks.ToList();
        var text = StringComparer.CurrentCultureIgnoreCase;
        IEnumerable<Track> sorted = ViewSort switch
        {
            "added" => Enumerable.Reverse(list), // songs go in at the end
            "title" => list.OrderBy(t => t.Title, text),
            "artist" => list.OrderBy(t => t.PrimaryArtist, text).ThenBy(t => t.Album, text),
            "album" => list.OrderBy(t => t.Album, text),
            "length" => list.OrderBy(t => t.Duration),
            _ => list,
        };
        return ViewSortDown ? sorted.Reverse().ToList() : sorted.ToList();
    }

    /// <summary>Another page: its own order, nothing typed. (The same page loading again keeps both.)</summary>
    private void ResetSongOrder()
    {
        if (_sortedPage == _hereKey) return;
        _sortedPage = _hereKey;
        (ViewSort, ViewSortDown, ViewQuery) = ("order", false, "");
        OnPropertyChanged(nameof(IsViewSorted));
    }

    private void OnTracksChanged(NotifyCollectionChangedEventArgs e)
    {
        // Songs of a long playlist arriving one by one, shown as they are: just add them.
        if (e is { Action: NotifyCollectionChangedAction.Add, NewItems: { } added } && !IsViewSorted && !ViewIsArtist && ViewQuery.Trim().Length == 0
            && e.NewStartingIndex == ShownSongs.Count)
            foreach (Track t in added)
            {
                t.Card = CardPlace.None;
                ShownSongs.Add(t);
            }
        else
        {
            if (IsViewSorted) Renumber();
            RefreshShownSongs();
        }
        OnPropertyChanged(nameof(CanSortView));
        if (ViewIsAlbum) PlaceCards();
    }

    private void RefreshShownSongs()
    {
        var query = ViewQuery.Trim();
        var wanted = ViewIsArtist ? [] : SortedTracks(); // (an artist's are in their shelf)
        if (query.Length > 0)
            wanted = wanted.Where(t => t.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                       || t.Artist.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                       || t.Album.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (!wanted.SequenceEqual(ShownSongs)) ShowSongs(wanted);
        PlaceCards();
        OnPropertyChanged(nameof(ViewNoMatch));
    }

    /// <summary>Typing takes rows out and puts them back one by one, so the page (and the search field in it) stays put.</summary>
    private void ShowSongs(List<Track> wanted)
    {
        var keep = wanted.ToHashSet(ReferenceEqualityComparer.Instance);
        var gone = ShownSongs.Count(t => !keep.Contains(t));
        var place = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < wanted.Count; i++) place[wanted[i]] = i;
        var ordered = ShownSongs.Where(keep.Contains).Select(t => place[t]).ToList();
        var inOrder = ordered.Zip(ordered.Skip(1)).All(p => p.First < p.Second);
        if (!inOrder || gone + wanted.Count - ordered.Count > 600 || ShownSongs.Count == 0 || wanted.Count == 0 && gone > 200)
        {
            ShownSongs.ReplaceAll(wanted);
            return;
        }
        for (var i = ShownSongs.Count - 1; i >= 0; i--)
            if (!keep.Contains(ShownSongs[i])) ShownSongs.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
            if (i >= ShownSongs.Count || !ReferenceEquals(ShownSongs[i], wanted[i])) ShownSongs.Insert(i, wanted[i]);
    }

    /// <summary>An album's songs sit in one card: each row knows whether it's the card's top, bottom or middle.</summary>
    private void PlaceCards()
    {
        for (var i = 0; i < ShownSongs.Count; i++)
            ShownSongs[i].Card = !ViewIsAlbum ? CardPlace.None
                : ShownSongs.Count == 1 ? CardPlace.Only
                : i == 0 ? CardPlace.Top
                : i == ShownSongs.Count - 1 ? CardPlace.Bottom
                : CardPlace.Middle;
    }

    // ---------------------------------------------------------------- the artist's photo

    private readonly ArtistPhotos _photos = new();

    /// <summary>The album's artist, next to their name on its page.</summary>
    [ObservableProperty] private string? _viewArtistImage;

    private async void FindArtistPhoto(Track? track)
    {
        if (track == null || track.IsLocal || track.ArtistImage != null) return;
        var photo = await _photos.GetAsync(_music, track.PrimaryArtist);
        if (photo != null) track.ArtistImage = photo;
    }

    private async void FindViewArtistPhoto()
    {
        var page = _hereKey;
        ViewArtistImage = null;
        if (!ViewIsAlbum || Tracks.FirstOrDefault() is not { IsLocal: false } first) return;
        var photo = await _photos.GetAsync(_music, first.PrimaryArtist);
        if (page == _hereKey && ViewIsAlbum) ViewArtistImage = photo;
    }
}
