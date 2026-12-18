// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

public enum ViewMode { Home, Library, Collection, Explore }

/// <summary>The library and the user's own playlists.</summary>
public sealed partial class MainViewModel
{
    private readonly LibraryService _library = new();

    // ================================================================ views

    [ObservableProperty] private ViewMode _currentView = ViewMode.Home;
    [ObservableProperty] private UserPlaylist? _currentUserPlaylist;
    [ObservableProperty] private string _viewDescription = "";

    public bool IsLibraryView => CurrentView == ViewMode.Library;
    public bool IsTrackView => CurrentView == ViewMode.Collection;

    /// <summary>The "…" menu on the header: anything with songs that can go into a playlist.</summary>
    public bool HasHeaderMenu => CurrentView == ViewMode.Collection && (CurrentCollection != null || CurrentUserPlaylist != null || ViewIsLikedHeader);

    /// <summary>Glass placeholders while a page (artist, album, playlist, genre...) loads.</summary>
    public bool ShowPageSkeleton => IsLoading && CurrentView == ViewMode.Collection;

    /// <summary>The song list, except while the skeleton stands in for it.</summary>
    public bool ShowTrackList => IsTrackView && !ShowPageSkeleton;

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowPageSkeleton));
        OnPropertyChanged(nameof(ShowTrackList));
        OnPropertyChanged(nameof(ViewIsEmptyPlaylist));
    }

    partial void OnCurrentViewChanged(ViewMode value)
    {
        OnPropertyChanged(nameof(OpenPin));
        OnPropertyChanged(nameof(ShowPageSkeleton));
        OnPropertyChanged(nameof(ShowTrackList));
        // The song page stays as it was behind Home and Library (the next page that opens resets
        // it behind its skeleton): clearing it here rebuilt the hidden page and stalled every switch ~100 ms.
        if (value != ViewMode.Collection) ViewIsLocal = ViewIsDownloads = false;
        OnPropertyChanged(nameof(BackdropImageUrl));
        OnPropertyChanged(nameof(IsHomeView));
        OnPropertyChanged(nameof(IsLibraryView));
        OnPropertyChanged(nameof(IsExploreView));
        OnPropertyChanged(nameof(IsTrackView));
        OnPropertyChanged(nameof(HasHeaderMenu));
    }

    partial void OnCurrentUserPlaylistChanged(UserPlaylist? value)
    {
        OnPropertyChanged(nameof(HasHeaderMenu));
        OnPropertyChanged(nameof(OpenPin));
        OnPropertyChanged(nameof(ViewIsEmptyPlaylist));
    }

    /// <summary>One of your playlists is open and has nothing in it: the page says how to fill it.</summary>
    public bool ViewIsEmptyPlaylist => CurrentUserPlaylist != null && !IsLoading && Tracks.Count == 0;

    partial void OnViewIsLikedHeaderChanged(bool value) => OnPropertyChanged(nameof(HasHeaderMenu));

    // ================================================================ sidebar

    public bool SidebarCollapsed
    {
        get => _settings.SidebarCollapsed;
        set
        {
            if (_settings.SidebarCollapsed == value) return;
            _settings.SidebarCollapsed = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void ToggleSidebar() => SidebarCollapsed = !SidebarCollapsed;

    // ================================================================ library

    public BulkObservableCollection<LibraryItem> LibraryItems { get; } = new();

    /// <summary>
    /// Liked Songs first, then your playlists, then saved ones, narrowed by the filter chip (All / Playlists /
    /// Albums) and the Library search field. "Create playlist" is a toolbar button, not a tile (Import is in Settings).
    /// </summary>
    private void RefreshLibrary()
    {
        var q = (LibraryFilterQuery ?? "").Trim();
        var items = LibraryTiles(LibraryFilter, q);
        var all = LibraryFilter == "All" && q.Length == 0 ? items : _settings.PinnedLibrary.Count == 0 ? [] : LibraryTiles("All", "");
        var sidebar = _settings.PinnedLibrary.Select(k => all.FirstOrDefault(i => i.PinKey == k)).OfType<LibraryItem>().ToList();
        if (!sidebar.Select(TileKey).SequenceEqual(SidebarPins.Select(TileKey))) SidebarPins.ReplaceAll(sidebar);
        ShowLibraryTiles(items, q);
    }

    /// <summary>The pin (<see cref="LibraryItem.PinKey"/>) whose page is open, to mark it in the sidebar; "" for none.</summary>
    public string OpenPin => CurrentView != ViewMode.Collection ? ""
        : _hereKey.StartsWith("libalbum:", StringComparison.Ordinal) ? _hereKey["libalbum:".Length..]
        : _hereKey == "liked" ? "liked"
        : CurrentUserPlaylist is { } own ? "user:" + own.Id
        : ViewIsLocal ? "local"
        : ViewIsDownloads ? "downloads"
        : CurrentCollection is { } saved ? "saved:" + saved.Id : "";

    /// <summary>What's pinned in Library, as small covers in the sidebar.</summary>
    public BulkObservableCollection<LibraryItem> SidebarPins { get; } = new();

    private List<LibraryItem> LibraryTiles(string filter, string q)
    {
        var items = new List<LibraryItem>();
        bool Match(string title, string sub) =>
            q.Length == 0 || title.Contains(q, StringComparison.OrdinalIgnoreCase) || sub.Contains(q, StringComparison.OrdinalIgnoreCase);
        var offline = filter is "Offline"; // what's on this PC: downloads and your own files
        var playlists = filter is not ("Albums" or "Offline");
        var albums = filter is not ("Playlists" or "Offline");

        if (playlists && Match(L.T("Liked Songs"), ""))
            items.Add(new LibraryItem(LibraryItemKind.Liked, L.T("Liked Songs"), L.F($"{_liked.Tracks.Count} songs"), null));
        if (playlists)
            foreach (var p in _library.Playlists)
                if (PlaylistSubtitle(p) is var sub && Match(p.Name, sub))
                    items.Add(new LibraryItem(LibraryItemKind.UserPlaylist, p.Name, sub, p.DisplayCover, p.Id));
        if ((playlists || offline) && _local.Tracks.Count > 0 && Match(L.T("Your files"), "local"))
            items.Add(new LibraryItem(LibraryItemKind.Local, L.T("Your files"), L.F($"{LocalSummary} on this PC"), _local.Tracks.Select(t => t.ImageUrl).FirstOrDefault(u => u != null)));
        if ((playlists || offline) && _youtube.Offline.Count > 0 && Match(L.T("Downloads"), "offline"))
            items.Add(new LibraryItem(LibraryItemKind.Downloads, L.T("Downloads"), L.F($"{DownloadsCount} · offline"), _youtube.Offline.Tracks.Select(t => t.ImageUrl).FirstOrDefault(u => u != null)));
        foreach (var s in _settings.SavedCollections)
        {
            var isAlbum = s.Kind.IsAlbum();
            if (isAlbum ? !albums : !playlists) continue;
            var sub = isAlbum ? L.F($"Album · {s.Owner}") : s.Owner;
            if (Match(s.Name, sub)) items.Add(new LibraryItem(LibraryItemKind.Saved, s.Name, sub, s.ImageUrl, s.Id, s));
        }
        // Albums your saved songs come from (liked, your playlists, saved playlists), most-saved first.
        if (albums)
            foreach (var a in LibraryAlbums())
                if (Match(a.Title, a.Subtitle)) items.Add(a);
        return items;
    }

    private void ShowLibraryTiles(List<LibraryItem> items, string q)
    {
        items = OrderLibrary(items);
        var offline = LibraryFilter is "Offline";
        RefreshLibrarySongs(q, offline);
        LibraryEmptyText = items.Count + LibrarySongs.Count > 0 ? "" : q.Length > 0 ? L.F($"Nothing in your library matches “{q}”.")
            : offline ? L.T("Nothing offline yet. Download a song from its menu or a playlist from its page, or add your own files in Settings.") : L.T("Nothing here yet.");
        // Pinned first (in the order they were pinned), then the rest. The page is virtualized (only the
        // rows on screen exist), so hundreds of album tiles can go in at once.
        var pins = _settings.PinnedLibrary;
        var pinned = items.Where(i => pins.Contains(i.PinKey)).OrderBy(i => pins.IndexOf(i.PinKey)).Select(i => i with { IsPinned = true });
        var next = pinned.Concat(items.Where(i => !pins.Contains(i.PinKey))).ToList();
        // Opening Library again with nothing changed keeps the tiles that are there: replacing them all
        // rebuilt every row on screen (a ~100 ms hitch on each visit).
        if (next.Count == LibraryItems.Count && next.Select(TileKey).SequenceEqual(LibraryItems.Select(TileKey))) return;
        LibraryItems.ReplaceAll(next);
    }

    /// <summary>Everything a Library tile shows (and what opening it uses), to tell whether it changed.</summary>
    private static (LibraryItemKind, string, string, string, string?, bool, int, int) TileKey(LibraryItem i) =>
        (i.Kind, i.PinKey, i.Title, i.Subtitle, i.Image, i.IsPinned, i.AlbumSongs?.Count ?? -1, i.AlbumSongs?.Count(t => !t.IsDimmed) ?? -1);

    public bool IsPinned(LibraryItem item) => _settings.PinnedLibrary.Contains(item.PinKey);

    /// <summary>Pins a Library tile to the top (or unpins it).</summary>
    public void TogglePin(LibraryItem item)
    {
        if (!_settings.PinnedLibrary.Remove(item.PinKey)) _settings.PinnedLibrary.Add(item.PinKey);
        SaveSettings();
        RefreshLibrary();
    }

    [ObservableProperty] private string _libraryEmptyText = "";

    // ================================================================ the Library's order

    /// <summary>"own" (as you dragged them), "az" or "added" (newest first). Pinned ones come first either way.</summary>
    public string LibraryOrder => _settings.LibraryOrder;

    /// <summary>"grid" or "list", for Settings.</summary>
    public string LibraryLayout => LibraryListMode ? "list" : "grid";

    public bool HasLibraryCustomOrder => _settings.LibraryCustom.Count > 0;

    [RelayCommand]
    private void SetLibraryOrder(string? order)
    {
        if (order is not ("own" or "az" or "added") || order == _settings.LibraryOrder) return;
        _settings.LibraryOrder = order;
        SaveSettings();
        OnPropertyChanged(nameof(LibraryOrder));
        RefreshLibrary();
    }

    /// <summary>Your own order goes, back to how the Library lists things by itself.</summary>
    [RelayCommand]
    private void ResetLibraryOrder()
    {
        if (_settings.LibraryCustom.Count == 0) return;
        _settings.LibraryCustom.Clear();
        SaveSettings();
        OnPropertyChanged(nameof(HasLibraryCustomOrder));
        RefreshLibrary();
    }

    /// <summary>The tiles in the chosen order. Liked Songs, your files and Downloads lead in A to Z and newest first.</summary>
    private List<LibraryItem> OrderLibrary(List<LibraryItem> items)
    {
        static bool Leads(LibraryItem i) => i.Kind is LibraryItemKind.Liked or LibraryItemKind.Local or LibraryItemKind.Downloads;
        switch (_settings.LibraryOrder)
        {
            case "az":
                return [.. items.Where(Leads), .. items.Where(i => !Leads(i)).OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)];
            case "added":
                return [.. items.Where(Leads), .. items.Where(i => !Leads(i)).OrderByDescending(AddedAt)];
            default:
                var custom = _settings.LibraryCustom;
                if (custom.Count == 0) return items;
                var rank = new Dictionary<string, int>();
                for (var i = 0; i < custom.Count; i++) rank.TryAdd(custom[i], i);
                // The ones you placed take the places they had, in your order; new ones stay where they come.
                var placed = items.Where(i => rank.ContainsKey(i.PinKey)).OrderBy(i => rank[i.PinKey]).ToList();
                var k = 0;
                return items.Select(i => rank.ContainsKey(i.PinKey) ? placed[k++] : i).ToList();
        }
    }

    private DateTime AddedAt(LibraryItem i) => i.Kind switch
    {
        LibraryItemKind.UserPlaylist when i.Id != null && _library.Find(i.Id) is { } p => p.Created,
        LibraryItemKind.Saved => i.Saved?.Added ?? DateTime.MinValue,
        _ => DateTime.MinValue, // albums your songs are from: after the rest
    };

    /// <summary>
    /// A tile was dragged onto another: it goes before or after it, in your own order from then on. Dropped among
    /// the pinned ones it's pinned there; dragged out of them it isn't pinned any more.
    /// </summary>
    public void MoveLibraryTile(LibraryItem dragged, LibraryItem target, bool after)
    {
        if (dragged.PinKey == target.PinKey) return;
        var pins = _settings.PinnedLibrary;
        var wasPinned = pins.Remove(dragged.PinKey);
        if (target.IsPinned && pins.IndexOf(target.PinKey) is var at and >= 0)
            pins.Insert(after ? at + 1 : at, dragged.PinKey);
        else
        {
            // Everything as it's shown now (whatever the order), with this one moved.
            var order = OrderLibrary(LibraryTiles("All", "")).Select(i => i.PinKey).Where(key => key != dragged.PinKey).ToList();
            var to = order.IndexOf(target.PinKey);
            if (to < 0)
            {
                if (wasPinned) pins.Add(dragged.PinKey);
                return;
            }
            order.Insert(after ? to + 1 : to, dragged.PinKey);
            _settings.LibraryCustom = order;
            OnPropertyChanged(nameof(HasLibraryCustomOrder));
            if (_settings.LibraryOrder != "own")
            {
                _settings.LibraryOrder = "own";
                OnPropertyChanged(nameof(LibraryOrder));
                Note(L.T("Your Library is in your own order now"));
            }
        }
        SaveSettings();
        RefreshLibrary();
    }

    [RelayCommand]
    private void ShowLibrary()
    {
        Visit("library", () => { ShowLibrary(); return Task.CompletedTask; });
        _viewCts?.Cancel();
        IsLoading = false;
        CurrentCollection = null;
        CurrentUserPlaylist = null;
        ViewImageUrl = null;
        CurrentView = ViewMode.Library;
        RefreshLibrary();
    }

    [RelayCommand]
    private Task OpenLibraryItem(LibraryItem? item)
    {
        switch (item?.Kind)
        {
            case LibraryItemKind.Liked: return OpenLikedAsync();
            case LibraryItemKind.UserPlaylist when _library.Find(item.Id!) is { } p: return OpenUserPlaylistAsync(p);
            case LibraryItemKind.Saved when item.Saved != null: return OpenPlaylistAsync(item.Saved);
            case LibraryItemKind.NewPlaylist: BeginNewPlaylist(); break;
            case LibraryItemKind.Import: OpenSettings("import"); break;
            case LibraryItemKind.Local: return OpenLocal();
            case LibraryItemKind.Downloads: return OpenDownloads();
            case LibraryItemKind.Album: return OpenLibraryAlbumAsync(item);
        }
        return Task.CompletedTask;
    }

    /// <summary>Remembers the songs of an imported playlist that's in the library, for search.</summary>
    private void RememberImportedTracks()
    {
        if (CurrentCollection is { } c && IsCurrentSaved && Tracks.Count > 0) _library.CacheImported(c.Id, Tracks);
    }

    // ================================================================ your playlists

    public IReadOnlyList<UserPlaylist> UserPlaylists => _library.Playlists;

    private static string PlaylistSubtitle(UserPlaylist p) => L.Facts(PlaylistFacts(p));

    // (In English: the page takes it apart, see RefreshViewMeta.)
    private static string PlaylistFacts(UserPlaylist p) => $"{(p.Author.Length > 0 ? p.Author : "Playlist")} · {(p.Tracks.Count == 1 ? "1 song" : $"{p.Tracks.Count} songs")}";

    private Task OpenUserPlaylistAsync(UserPlaylist p)
    {
        Visit("user:" + p.Id, () => OpenUserPlaylistAsync(p));
        return LoadUserPlaylistAsync(p);
    }

    private Task LoadUserPlaylistAsync(UserPlaylist p) => LoadViewAsync(_ =>
    {
        CurrentUserPlaylist = p;
        ViewDescription = p.Description;
        return Task.FromResult(($"{p.Name}", PlaylistFacts(p), p.DisplayCover, p.Tracks.ToList()));
    });

    /// <summary>Adds songs to one of your playlists (skipping ones already in it).</summary>
    public void AddToPlaylist(UserPlaylist p, IReadOnlyList<Track> tracks)
    {
        var added = _library.Add(p, tracks);
        Tell(added switch
        {
            0 => tracks.Count == 1 ? L.F($"Already in “{p.Name}”") : L.F($"All of these are already in “{p.Name}”"),
            1 => L.F($"Added to “{p.Name}”"),
            _ => L.F($"Added {added} songs to “{p.Name}”"),
        });
        if (added > 0)
        {
            RefreshLibrary();
            if (CurrentUserPlaylist == p) _ = OpenUserPlaylistAsync(p);
        }
    }

    /// <summary>Removes a song (as shown in the open playlist) from that playlist.</summary>
    public void RemoveFromCurrentPlaylist(Track track)
    {
        if (CurrentUserPlaylist is not { } p) return;
        var index = Tracks.IndexOf(track);
        if (index < 0) return;
        _library.RemoveAt(p, index);
        Tracks.RemoveAt(index);
        Renumber();
        ViewSubtitle = PlaylistSubtitle(p);
        RefreshLibrary();
    }

    public void DeletePlaylist(UserPlaylist p)
    {
        _library.Delete(p);
        Tell(L.F($"Deleted “{p.Name}”"));
        if (CurrentUserPlaylist == p) ShowLibrary();
        else RefreshLibrary();
    }

    /// <summary>Everything shown in the open view (album, playlist, Liked Songs).</summary>
    public IReadOnlyList<Track> ShownTracks => ViewTracks();

    /// <summary>The open view's songs, in the order picked.</summary>
    private List<Track> ViewTracks() => SortedTracks();

    /// <summary>Queues everything in the open view (album, playlist, mix, Liked Songs, search results).</summary>
    public void QueueView(bool shuffled, bool next = false) =>
        QueueAll(ViewTracks(), shuffled, CurrentView == ViewMode.Collection && ViewTitle.Length > 0 ? ViewTitle : null, next);

    /// <summary>"Copy to New Playlist": the open album/playlist with its title, description and artwork.</summary>
    public void CopyViewToNewPlaylist()
    {
        var description = CurrentUserPlaylist?.Description ?? (CurrentCollection != null ? L.F($"From {CurrentCollection.Owner}") : "");
        BeginNewPlaylist(Tracks.ToList(), ViewTitle, description, CurrentUserPlaylist?.DisplayCover ?? ViewImageUrl,
                         CurrentUserPlaylist?.Author ?? CurrentCollection?.Owner);
    }

    /// <summary>
    /// "Edit…" on an imported playlist/album: it becomes your own playlist (same songs, title, artwork and
    /// author, all editable, songs addable/removable), replacing the imported entry in the library. It no
    /// longer follows the original from then on.
    /// </summary>
    public async Task EditImportedAsync(PlaylistInfo source)
    {
        if (CurrentCollection?.Id != source.Id || IsLoading)
        {
            Working(L.F($"Loading “{source.Name}”"));
            await OpenPlaylistAsync(source);
        }
        if (CurrentCollection?.Id != source.Id) { WorkCancelled(); return; } // didn't load (offline?) or the user moved on
        BeginNewPlaylist(Tracks.ToList(), source.Name, "", source.ImageUrl, source.Owner);
        _convertFrom = source;
        EditIsNew = false; // it already exists for the user, so "Save"
        WorkCancelled();
    }

    /// <summary>Imported playlists in the library, offered as "Add to Playlist" targets.</summary>
    public IReadOnlyList<PlaylistInfo> ImportedPlaylists =>
        _settings.SavedCollections.Where(s => !s.Kind.IsAlbum()).ToList();

    /// <summary>
    /// Adds songs to an imported playlist. Imported playlists mirror their source and can't be changed, so
    /// it first becomes your own playlist (same songs, title, artwork and author), like "Edit…" does.
    /// </summary>
    public async Task AddToImportedAsync(PlaylistInfo source, IReadOnlyList<Track> tracks)
    {
        var viewing = CurrentCollection?.Id == source.Id;
        List<Track>? songs = viewing && !IsLoading ? Tracks.ToList() : _library.ImportedTracks(source.Id);
        if (songs == null)
        {
            Working(L.F($"Loading “{source.Name}”"));
            try { songs = await FetchCollectionTracksAsync(source); }
            catch (Exception ex)
            {
                Fail(L.F($"Couldn't load “{source.Name}”"), ex, "library");
                return;
            }
        }
        if (!_settings.SavedCollections.Any(s => s.Id == source.Id)) return; // removed meanwhile

        UserPlaylist p;
        try
        {
            var cover = source.ImageUrl != null && source.ImageUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? source.ImageUrl : null;
            p = _library.Create(source.Name, "", source.Owner, null, cover, songs);
        }
        catch (Exception ex)
        {
            Fail(L.T("Couldn't save the playlist"), ex, "library");
            return;
        }
        RemoveSaved(source);
        AddToPlaylist(p, tracks);
        Tell(L.F($"Added to “{p.Name}”, now your own playlist"));
        if (viewing) _ = OpenUserPlaylistAsync(p);
    }

    /// <summary>All songs of an imported playlist, fetched without touching the open view.</summary>
    private async Task<List<Track>> FetchCollectionTracksAsync(PlaylistInfo p)
    {
        if (p.Kind == CollectionKind.MusicAlbum) return (await _music.AlbumAsync(p.Id, CancellationToken.None)).Songs;
        if (p.Kind == CollectionKind.MusicPlaylist) return (await _music.PlaylistAsync(p.Id, CancellationToken.None)).Songs;
        if (p.Kind == CollectionKind.YouTubePlaylist && YoutubeExplode.Playlists.PlaylistId.TryParse(p.Id) is { } ytId)
            return (await _youtube.GetPlaylistAsync(ytId, CancellationToken.None)).Tracks;
        if (MusicLinks.FromSaved(p) is { } link) return (await _links.GetCollectionAsync(link, CancellationToken.None)).Tracks;

        var result = await _spotify.GetAsync(p.Kind == CollectionKind.Album ? "album" : "playlist", p.Id, CancellationToken.None);
        var tracks = result.Tracks.ToList();
        if (p.Kind == CollectionKind.Album) return tracks;
        try
        {
            // Past the embed page's first 100 songs, as LoadRestOfPlaylistAsync does.
            var have = tracks.Select(t => t.SpotifyId).OfType<string>().ToHashSet();
            var missing = (await _spotify.GetPlaylistUrisAsync(p.Id, CancellationToken.None))
                .Where(u => !u.StartsWith("spotify:episode:"))
                .Where(u => !(u.StartsWith("spotify:track:") && have.Contains(u["spotify:track:".Length..])))
                .ToList();
            for (var i = 0; i < missing.Count; i += 50)
                tracks.AddRange(await _spotify.GetTracksAsync(missing.Skip(i).Take(50).ToList(), p.Id, CancellationToken.None));
        }
        catch { /* keep the first page */ }
        return tracks;
    }

    // ================================================================ playlist editor

    [ObservableProperty] private bool _isEditingPlaylist;
    [ObservableProperty] private string _editTitle = "";
    [ObservableProperty] private string _editDescription = "";
    [ObservableProperty] private string _editAuthor = "";
    [ObservableProperty] private string? _editCoverPreview;
    [ObservableProperty] private bool _editIsNew;

    private UserPlaylist? _editTarget;
    private List<Track>? _pendingTracks;
    private string? _pickedCover;
    private string? _pendingCoverUrl;
    private PlaylistInfo? _convertFrom; // imported playlist being turned into your own

    /// <summary>Opens the editor for a new playlist, optionally pre-filled (songs to add, title, artwork).</summary>
    public void BeginNewPlaylist(List<Track>? tracks = null, string? title = null, string? description = null, string? coverUrl = null, string? author = null)
    {
        _editTarget = null;
        _convertFrom = null;
        EditAuthor = author ?? "";
        _pendingTracks = tracks;
        _pickedCover = null;
        _pendingCoverUrl = coverUrl != null && coverUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? coverUrl : null;
        EditTitle = title ?? "";
        EditDescription = description ?? "";
        EditCoverPreview = coverUrl ?? tracks?.FirstOrDefault(t => t.ImageUrl != null)?.ImageUrl;
        EditIsNew = true;
        IsEditingPlaylist = true;
    }

    [RelayCommand]
    private void NewPlaylist() => BeginNewPlaylist();

    public void BeginEditPlaylist(UserPlaylist p)
    {
        _editTarget = p;
        _convertFrom = null;
        EditAuthor = p.Author;
        _pendingTracks = null;
        _pickedCover = null;
        _pendingCoverUrl = null;
        EditTitle = p.Name;
        EditDescription = p.Description;
        EditCoverPreview = p.DisplayCover;
        EditIsNew = false;
        IsEditingPlaylist = true;
    }

    /// <summary>An image the user picked from disk for the cover.</summary>
    public void SetPickedCover(string path)
    {
        _pickedCover = path;
        EditCoverPreview = path;
    }

    [RelayCommand]
    private void CancelEditPlaylist() => IsEditingPlaylist = false;

    [RelayCommand]
    private void SavePlaylist()
    {
        var name = EditTitle.Trim();
        if (name.Length == 0) name = L.T("New Playlist");
        var description = EditDescription.Trim();
        var author = EditAuthor.Trim();
        try
        {
            if (_editTarget == null)
            {
                var p = _library.Create(name, description, author, _pickedCover, _pendingCoverUrl, _pendingTracks ?? []);
                if (_convertFrom is { } source)
                {
                    // The imported entry is replaced by the user's own, editable copy.
                    RemoveSaved(source);
                    Tell(L.F($"“{name}” is now your own playlist"));
                    IsEditingPlaylist = false;
                    RefreshLibrary();
                    _ = OpenUserPlaylistAsync(p);
                    return;
                }
                var n = p.Tracks.Count;
                Tell(n == 0 ? L.F($"Created “{name}”") : n == 1 ? L.F($"Created “{name}” with 1 song") : L.F($"Created “{name}” with {n} songs"));
            }
            else
            {
                _library.Update(_editTarget, name, description, author, _pickedCover);
                Tell(L.T("Playlist updated"));
                if (CurrentUserPlaylist == _editTarget) _ = OpenUserPlaylistAsync(_editTarget);
            }
        }
        catch (Exception ex)
        {
            Fail(L.T("Couldn't save the playlist"), ex, "library");
            return;
        }
        IsEditingPlaylist = false;
        RefreshLibrary();
    }
}
