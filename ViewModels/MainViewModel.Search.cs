// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

public enum SearchHitKind { Song, Artist, Album, Playlist, Link }

/// <summary>One row of search results.</summary>
public sealed partial class SearchHit : ObservableObject
{
    public required SearchHitKind Kind { get; init; }
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public string? ImageUrl { get; init; }
    public string Duration { get; init; } = "";
    public Track? Track { get; init; }
    public HomeItem? Item { get; init; }
    public LibraryItem? Library { get; init; }
    public bool IsArtist => Kind == SearchHitKind.Artist;

    /// <summary>The row Enter opens (moved with the arrow keys).</summary>
    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// Search: a bar that drops down over whatever is open. Your library answers as you type; YouTube Music's
/// songs, artists, albums and playlists join in once typing pauses.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private bool _isSearchOpen;
    [ObservableProperty] private string _searchQuery = "";
    /// <summary>"All", "Songs", "Artists", "Albums" or "Playlists".</summary>
    [ObservableProperty] private string _searchFilter = "All";
    [ObservableProperty] private bool _isSearching;
    /// <summary>In place of results: what search does, or that nothing was found.</summary>
    [ObservableProperty] private string _searchNote = "";

    public BulkObservableCollection<SearchHit> SearchHits { get; } = new();
    public bool HasSearchHits => SearchHits.Count > 0;
    /// <summary>There's something to list: results, or (with nothing typed) earlier searches and songs.</summary>
    public bool ShowSearchList => HasSearchHits || ShowRecentSearches;
    public bool ShowPlayedLately => HasSearchHits && SearchQuery.Trim().Length == 0;

    private List<SearchHit> _songHits = [], _artistHits = [], _albumHits = [], _listHits = [];
    private SearchHit? _linkHit;
    private DispatcherTimer? _searchTimer;
    private CancellationTokenSource? _searchCts;
    private string? _searchBackdrop;

    [RelayCommand]
    private void ShowSearch() => IsSearchOpen = true;

    [RelayCommand]
    private void CloseSearch() => IsSearchOpen = false;

    [RelayCommand]
    private void ClearSearch() => SearchQuery = "";

    [RelayCommand]
    private void SetSearchFilter(string? filter) => SearchFilter = filter ?? "All";

    partial void OnIsSearchOpenChanged(bool value)
    {
        if (value)
        {
            IsSettingsOpen = false;
            if (SearchHits.Count == 0) RunSearch();
        }
        else _searchCts?.Cancel();
        UpdateSearchBackdrop();
    }

    partial void OnSearchFilterChanged(string value) => ShowHits();

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(ShowRecentSearches));
        OnPropertyChanged(nameof(ShowSearchList));
        OnPropertyChanged(nameof(ShowPlayedLately));
        _searchTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(130), DispatcherPriority.Background,
            (_, _) => { _searchTimer!.Stop(); RunSearch(); }, Dispatcher.CurrentDispatcher);
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private static string[] QueryWords(string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToArray();

    private static bool MatchesAll(string text, string[] words)
    {
        var hay = text.ToLowerInvariant();
        return words.All(hay.Contains);
    }

    /// <summary>The same song from different places (Spotify, YouTube Music) compares equal.</summary>
    private static string SongIdentity(Track t) => Squash(t.Title) + "|" + Squash(t.PrimaryArtist);

    private static string Squash(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Every song that's yours: liked, in playlists, saved, or a file of your own.</summary>
    private IEnumerable<Track> OwnSongs() => _library.AllTracks(_liked.Tracks.Concat(_local.Tracks));

    private SearchHit SongHit(Track t)
    {
        t.IsLiked = _liked.Contains(t);
        return new SearchHit { Kind = SearchHitKind.Song, Title = t.Title, Subtitle = t.Artist, ImageUrl = t.ImageUrl, Duration = t.DurationText, Track = t };
    }

    private static SearchHit ItemHit(SearchHitKind kind, HomeItem i) =>
        new() { Kind = kind, Title = i.Title, Subtitle = i.Subtitle.Length > 0 ? i.Subtitle : L.T(kind.ToString()), ImageUrl = i.ImageUrl, Item = i };

    private void RunSearch()
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var query = SearchQuery.Trim();
        var words = QueryWords(query);
        IsSearching = false;
        _linkHit = null;
        if (words.Length == 0)
        {
            // Nothing typed: what you played last.
            (_songHits, _artistHits, _albumHits, _listHits) = (_history.DistinctBy(SongIdentity).Take(12).Select(SongHit).ToList(), [], [], []);
            ShowHits();
            return;
        }
        if (MusicLinks.Parse(query) is { } link)
        {
            _linkHit = new SearchHit { Kind = SearchHitKind.Link, Title = L.F($"Open this {link.ServiceName} link"), Subtitle = link.Description };
            (_songHits, _artistHits, _albumHits, _listHits) = ([], [], [], []);
            ShowHits();
            return;
        }

        var here = OfflineMode ? _youtube.WhatIsHere() : _ => true;
        var songs = OwnSongs().Concat(OfflineMode ? _youtube.Offline.Tracks : []).Where(t => MatchesAll($"{t.Title} {t.Artist} {t.Album}", words) && here(t)).DistinctBy(t => t.Key).Take(60).Select(SongHit).ToList();
        var lists = _library.Playlists.Where(p => MatchesAll(p.Name, words))
            .Select(p => new LibraryItem(LibraryItemKind.UserPlaylist, p.Name, PlaylistSubtitle(p), p.DisplayCover, p.Id))
            .Concat(_settings.SavedCollections.Where(s => MatchesAll($"{s.Name} {s.Owner}", words))
                .Select(s => new LibraryItem(LibraryItemKind.Saved, s.Name, s.Kind.IsAlbum() ? L.F($"Album · {s.Owner}") : s.Owner, s.ImageUrl, s.Id, s))).ToList();
        var albums = new List<SearchHit>();
        var playlists = new List<SearchHit>();
        foreach (var l in lists)
            (l.Saved?.Kind.IsAlbum() == true ? albums : playlists).Add(new SearchHit
            {
                Kind = l.Saved?.Kind.IsAlbum() == true ? SearchHitKind.Album : SearchHitKind.Playlist,
                Title = l.Title, Subtitle = $"{l.Subtitle} · {L.T("In your library")}", ImageUrl = l.Image, Library = l,
            });

        // Yours show at once. With none, the last results stay up until the new ones are here.
        if (songs.Count + lists.Count > 0 || SearchHits.Count == 0 || OfflineMode)
        {
            (_songHits, _artistHits, _albumHits, _listHits) = (songs, [], albums, playlists);
            ShowHits();
        }
        if (OfflineMode) return; // what's on this PC is all there is
        IsSearching = true;
        _ = SearchOnlineAsync(query, songs, albums, playlists, cts);
    }

    /// <summary>YouTube Music's results, once typing has really paused, after your library's.</summary>
    private async Task SearchOnlineAsync(string query, List<SearchHit> songs, List<SearchHit> albums, List<SearchHit> playlists, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(220, cts.Token);
            async Task<(T? Found, Exception? Error)> Ask<T>(Func<Task<T>> ask) where T : class
            {
                try { return (await ask(), null); }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                catch (Exception e) { return (null, e); }
            }
            var pagesTask = Ask(() => _music.SearchAsync(query, cts.Token));
            var (online, error) = await Ask(() => _music.SearchSongsAsync(query, cts.Token));
            if (online is not { Count: > 0 }) (online, _) = await Ask(() => _youtube.SearchAsync(query, cts.Token)); // regular YouTube as a fallback
            var (pages, pagesError) = await pagesTask;
            cts.Token.ThrowIfCancellationRequested();

            var have = songs.Select(h => SongIdentity(h.Track!)).ToHashSet();
            var all = songs.Concat((online ?? []).Where(t => have.Add(SongIdentity(t))).Take(30).Select(SongHit)).ToList();
            var ids = albums.Concat(playlists).Select(h => h.Library?.Id).ToHashSet();
            (_songHits, _artistHits, _albumHits, _listHits) = (all,
                (pages?.Artists ?? []).Select(a => ItemHit(SearchHitKind.Artist, a)).ToList(),
                albums.Concat((pages?.Albums ?? []).Where(a => !ids.Contains(a.Id)).Select(a => ItemHit(SearchHitKind.Album, a))).ToList(),
                playlists.Concat((pages?.Playlists ?? []).Concat(pages?.CommunityPlaylists ?? []).Where(p => !ids.Contains(p.Id)).Select(p => ItemHit(SearchHitKind.Playlist, p))).ToList());
            IsSearching = false;
            ShowHits();
            if (online == null && pages == null && (error ?? pagesError) is { } problem) Fail(L.T("Couldn't search online"), problem, "search");
            UpdateSearchBackdrop();
        }
        catch (OperationCanceledException) { }
        finally { if (_searchCts == cts) IsSearching = false; }
    }

    private void ShowHits()
    {
        IEnumerable<SearchHit> shown;
        if (_linkHit != null) shown = [_linkHit];
        else
            shown = SearchFilter switch
            {
                "Songs" => _songHits,
                "Artists" => _artistHits,
                "Albums" => _albumHits,
                "Playlists" => _listHits,
                _ => Everything(),
            };
        var list = shown.ToList();
        foreach (var hit in list) hit.IsSelected = false;
        if (list.Count > 0 && SearchQuery.Trim().Length > 0) list[0].IsSelected = true;
        SearchHits.ReplaceAll(list);
        OnPropertyChanged(nameof(HasSearchHits));
        OnPropertyChanged(nameof(ShowSearchList));
        OnPropertyChanged(nameof(ShowPlayedLately));
        UpdateSearchNote();

        // The artist first when that's clearly what was typed, then songs, then the rest.
        IEnumerable<SearchHit> Everything()
        {
            var q = Squash(SearchQuery);
            var lead = _artistHits.FirstOrDefault(a => q.Length > 1 && (Squash(a.Title).StartsWith(q) || q.StartsWith(Squash(a.Title))));
            return (lead != null ? new[] { lead } : []).Concat(_songHits.Take(q.Length == 0 ? 12 : 8)).Concat(_albumHits.Take(4))
                .Concat(_artistHits.Where(a => a != lead).Take(3)).Concat(_listHits.Take(4)).Concat(_songHits.Skip(8).Take(q.Length == 0 ? 0 : 22));
        }
    }

    partial void OnIsSearchingChanged(bool value) => UpdateSearchNote();

    private void UpdateSearchNote() => SearchNote = SearchHits.Count > 0 || IsSearching || ShowRecentSearches ? ""
        : OfflineMode && SearchQuery.Trim().Length > 0 ? L.F($"Nothing on this PC for “{SearchQuery.Trim()}”. Offline mode is on.")
        : SearchQuery.Trim().Length == 0 ? L.T("Songs, artists, albums, playlists, or a link from another app.")
        : SearchFilter switch
        {
            "Songs" => L.F($"No songs found for “{SearchQuery.Trim()}”."), "Artists" => L.F($"No artists found for “{SearchQuery.Trim()}”."),
            "Albums" => L.F($"No albums found for “{SearchQuery.Trim()}”."), "Playlists" => L.F($"No playlists found for “{SearchQuery.Trim()}”."),
            _ => L.F($"Nothing found for “{SearchQuery.Trim()}”."),
        };

    /// <summary>The arrow keys move the row Enter opens.</summary>
    public SearchHit? MoveSearchSelection(int by)
    {
        if (SearchHits.Count == 0) return null;
        var at = -1;
        for (var i = 0; i < SearchHits.Count; i++) if (SearchHits[i].IsSelected) at = i;
        var to = Math.Clamp(at + by, 0, SearchHits.Count - 1);
        if (at >= 0) SearchHits[at].IsSelected = false;
        SearchHits[to].IsSelected = true;
        return SearchHits[to];
    }

    // ---------------------------------------------------------------- what was searched for before

    /// <summary>The last searches that led somewhere, the latest first.</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> RecentSearches { get; } = [];

    public bool ShowRecentSearches => SearchQuery.Trim().Length == 0 && RecentSearches.Count > 0;

    private void LoadRecentSearches()
    {
        foreach (var s in _settings.RecentSearches.Take(10)) RecentSearches.Add(s);
        RecentSearches.CollectionChanged += (_, _) =>
        {
            _settings.RecentSearches = [.. RecentSearches];
            SaveSettingsSoon();
            OnPropertyChanged(nameof(ShowRecentSearches));
        OnPropertyChanged(nameof(ShowSearchList));
        OnPropertyChanged(nameof(ShowPlayedLately));
        };
    }

    private void RememberSearch()
    {
        var query = SearchQuery.Trim();
        if (query.Length < 2 || MusicLinks.Parse(query) != null) return;
        // "kanye" on the way to "kanye west": only the longer one is worth keeping.
        for (var i = RecentSearches.Count - 1; i >= 0; i--)
            if (query.StartsWith(RecentSearches[i], StringComparison.OrdinalIgnoreCase)) RecentSearches.RemoveAt(i);
        RecentSearches.Insert(0, query);
        while (RecentSearches.Count > 10) RecentSearches.RemoveAt(RecentSearches.Count - 1);
    }

    [RelayCommand] private void SearchAgain(string? query) => SearchQuery = query ?? "";
    [RelayCommand] private void ForgetSearch(string? query) { if (query != null) RecentSearches.Remove(query); }
    [RelayCommand] private void ForgetSearches() => RecentSearches.Clear();

    [RelayCommand]
    private void OpenSelectedHit()
    {
        if ((SearchHits.FirstOrDefault(h => h.IsSelected) ?? SearchHits.FirstOrDefault()) is { } hit) OpenSearchHit(hit);
    }

    /// <summary>A song plays (search stays open, to try the next one); everything else opens its page.</summary>
    [RelayCommand]
    private void OpenSearchHit(SearchHit? hit)
    {
        if (hit != null) RememberSearch();
        switch (hit)
        {
            case null: return;
            case { Kind: SearchHitKind.Link }:
                SearchText = SearchQuery;
                SearchQuery = "";
                IsSearchOpen = false;
                _ = SearchAsync();
                return;
            case { Track: { } track }:
                var songs = SearchHits.Where(h => h.Track != null).Select(h => h.Track!).ToList();
                StartContext(songs, Math.Max(0, songs.IndexOf(track)));
                return;
        }
        IsSearchOpen = false;
        if (hit.Library != null) _ = OpenLibraryItem(hit.Library);
        else _ = OpenHomeItem(hit.Item);
    }

    /// <summary>While searching, the background takes the colors of the best match.</summary>
    private void UpdateSearchBackdrop()
    {
        var url = IsSearchOpen && SearchQuery.Trim().Length > 0 ? SearchHits.FirstOrDefault(h => h.ImageUrl != null)?.ImageUrl : null;
        if (url == _searchBackdrop) return;
        _searchBackdrop = url;
        OnPropertyChanged(nameof(BackdropImageUrl));
    }

    /// <summary>A search or link from the command line.</summary>
    [RelayCommand]
    private async Task SearchAsync()
    {
        var text = SearchText.Trim();
        if (text.Length == 0) return;
        if (MusicLinks.Parse(text) is { } link)
        {
            Working(L.F($"Opening {link.ServiceName} link"));
            try
            {
                link = await _links.ExpandAsync(link, CancellationToken.None)
                       ?? throw new InvalidOperationException("that share link doesn't lead to a playlist, album or song");
            }
            catch (Exception ex)
            {
                Fail(L.T("Couldn't open that link"), ex, "links");
                return;
            }
            WorkCancelled();
            await OpenLinkAsync(link);
            return;
        }
        if (SpotifyEmbedService.ParseLink(text) is { } other)
        {
            Fail(L.F($"Spotify {other.Kind} links can't be opened. Try a playlist, album or song."));
            return;
        }
        SearchQuery = text;
        IsSearchOpen = true;
    }
}
