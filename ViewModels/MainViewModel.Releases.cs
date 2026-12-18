// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>An artist's page (their photo across the top, About), following them, and saying when they have something new.</summary>
public sealed partial class MainViewModel
{
    /// <summary>"73.9M" and "monthly listeners".</summary>
    public sealed record ViewNumber(string Number, string What);

    // ================================================================ the open artist

    /// <summary>The artist's wide photo, across the top of their page; null for every other page.</summary>
    [ObservableProperty] private string? _viewBanner;

    /// <summary>The artist's story, for About.</summary>
    [ObservableProperty] private string _viewBio = "";
    [ObservableProperty] private bool _isBioOpen;
    public bool IsBioLong => ViewBio.Length > 420;
    public bool IsBioFromWikipedia { get; private set; }

    /// <summary>Numbers about the artist: "73.9M" and "monthly listeners"...</summary>
    public ObservableCollection<ViewNumber> ViewNumbers { get; } = [];
    public bool HasAbout => ViewIsArtist && (ViewBio.Length > 0 || ViewNumbers.Count > 0);

    /// <summary>The name fills the page's width, whatever its length.</summary>
    public double ViewNameSize => ViewTitle.Length switch { <= 9 => 88, <= 13 => 74, <= 18 => 60, <= 26 => 46, _ => 36 };

    private string? _viewArtistId;

    partial void OnViewBioChanged(string value)
    {
        IsBioOpen = false;
        OnPropertyChanged(nameof(IsBioLong));
    }

    partial void OnViewTitleChanged(string value) => OnPropertyChanged(nameof(ViewNameSize));

    [RelayCommand] private void ToggleBio() => IsBioOpen = !IsBioOpen;

    private void ShowArtist(MusicPage? page)
    {
        ViewBanner = page?.BannerUrl;
        IsBioFromWikipedia = page?.Bio.Contains("From Wikipedia") == true;
        ViewBio = page == null ? "" : page.Bio.Split("From Wikipedia (")[0].Trim();
        ViewNumbers.Clear();
        if (page != null)
        {
            if (page.Listeners.Length > 0) ViewNumbers.Add(new(page.Listeners, L.T("monthly listeners")));
            if (page.Subscribers.Length > 0) ViewNumbers.Add(new(page.Subscribers, L.T("subscribers")));
            if (page.Views.Length > 0) ViewNumbers.Add(new(page.Views, L.T("views")));
        }
        _viewArtistId = page?.ChannelId;
        OnPropertyChanged(nameof(IsBioFromWikipedia));
        OnPropertyChanged(nameof(HasAbout));
        OnPropertyChanged(nameof(CanFollowView));
        OnPropertyChanged(nameof(IsFollowingView));
    }

    // ================================================================ following

    private readonly Releases _releases = new();

    public bool CanFollowView => _viewArtistId != null;
    public bool IsFollowingView => _releases.Follows(_viewArtistId);

    /// <summary>The artists you follow, for Settings.</summary>
    public ObservableCollection<FollowedArtist> FollowedArtists { get; } = [];
    public bool FollowsNobody => FollowedArtists.Count == 0;

    [RelayCommand]
    private void ToggleFollowView()
    {
        if (_viewArtistId is not { } id) return;
        if (IsFollowingView)
        {
            _releases.Unfollow(id);
            Note(L.F($"You won’t hear about {ViewTitle}’s new music any more"));
        }
        else
        {
            _releases.Follow(id, ViewTitle, ViewImageUrl);
            if (!NewMusic) NewMusic = true;
            Tell(L.F($"You’ll hear when {ViewTitle} has something new"));
            _ = RememberArtistAsync(id);
        }
        ShowFollowed();
    }

    /// <summary>What's out already is remembered right away: the next thing is new.</summary>
    private async Task RememberArtistAsync(string id)
    {
        if (_releases.Artists.FirstOrDefault(a => a.Id == id) is not { } artist || artist.Seen.Count > 0) return;
        try { Releases.Compare(artist, await _music.ArtistAsync(id, CancellationToken.None, fans: false), DateTime.UtcNow); }
        catch (Exception e) { Log.Info("releases", $"{artist.Name}: {Log.Describe(e)}"); } // at the next check, then
    }

    [RelayCommand]
    private void Unfollow(FollowedArtist? artist)
    {
        if (artist == null) return;
        _releases.Unfollow(artist.Id);
        ShowFollowed();
    }

    private void ShowFollowed()
    {
        FollowedArtists.Clear();
        foreach (var a in _releases.Artists.Where(a => a.IsChosen)) FollowedArtists.Add(a);
        OnPropertyChanged(nameof(FollowsNobody));
        OnPropertyChanged(nameof(IsFollowingView));
    }

    // ================================================================ their new music

    /// <summary>Says when there's new music (Settings, Recommendations).</summary>
    public bool NewMusic { get => _settings.NewMusic; set { Set(_settings.NewMusic, value, v => _settings.NewMusic = v); if (value) _ = CheckReleasesAsync(asked: false); } }

    /// <summary>"followed", or "played": also the artists you play a lot.</summary>
    public string NewMusicFrom => _settings.NewMusicFrom;

    [RelayCommand]
    private void SetNewMusicFrom(string? from)
    {
        if (from is not ("followed" or "played") || from == _settings.NewMusicFrom) return;
        _settings.NewMusicFrom = from;
        SaveSettings();
        OnPropertyChanged(nameof(NewMusicFrom));
        _ = CheckReleasesAsync(asked: false);
    }

    /// <summary>Raised with a line about new music, for when no window shows it.</summary>
    public event Action<string>? NewMusicFound;

    [ObservableProperty] private bool _isCheckingReleases;

    /// <summary>Looks a while after the start, then every few hours while Yesify runs.</summary>
    private async Task WatchReleasesAsync()
    {
        ShowFollowed();
        await Task.Delay(TimeSpan.FromSeconds(45));
        while (true)
        {
            if (NewMusic && !IsOffline && DateTime.UtcNow - _releases.CheckedUtc > TimeSpan.FromHours(8)) await CheckReleasesAsync(asked: false);
            await Task.Delay(TimeSpan.FromMinutes(40));
        }
    }

    [RelayCommand] private Task CheckReleases() => CheckReleasesAsync(asked: true);

    private async Task CheckReleasesAsync(bool asked)
    {
        if (IsCheckingReleases || !NewMusic && !asked) return;
        IsCheckingReleases = true;
        try
        {
            await PickPlayedArtistsAsync();
            if (_releases.Artists.Count == 0)
            {
                if (asked) Note(L.T("Follow an artist first, with the bell on their page"));
                return;
            }
            var fresh = await _releases.CheckAsync(_music, CancellationToken.None);
            if (fresh.Count > 0) TellReleases(fresh);
            else if (asked) Tell(L.T("Nothing new since the last time"));
        }
        catch (Exception e)
        {
            if (asked) Fail(L.T("Couldn't look for new music"), e, "releases");
            else Log.Info("releases", Log.Describe(e));
        }
        finally { IsCheckingReleases = false; }
    }

    private void TellReleases(List<FoundRelease> fresh)
    {
        _releaseRow = null;
        ShowHomeData(_home, quietly: true);
        var artists = fresh.Select(f => f.Artist).Distinct().ToList();
        var line = fresh.Count == 1 ? L.F($"New from {fresh[0].Artist}: “{fresh[0].Title}”")
            : artists.Count == 1 ? L.F($"{fresh.Count} new releases from {artists[0]}")
            : artists.Count == 2 ? L.F($"New music from {artists[0]} and {artists[1]}")
            : L.F($"New music from {artists[0]}, {artists[1]} and {artists.Count - 2} more");
        Offer(line, () => _ = fresh.Count == 1 ? OpenMusicAlbumAsync(fresh[0].Id) : OpenReleases(), L.T("Click to have a look"));
        NewMusicFound?.Invoke(line);
    }

    /// <summary>The artists you've played most in the last two months are watched as well, if that's wanted.</summary>
    private async Task PickPlayedArtistsAsync()
    {
        if (NewMusicFrom != "played")
        {
            if (_releases.Artists.Any(a => !a.IsChosen)) _releases.Watch([]);
            return;
        }
        var since = DateTime.UtcNow.AddDays(-60);
        var names = _listening.Events.Where(e => e.AtUtc > since && e.Fraction > 0.4).GroupBy(e => NotInterestedService.SplitArtists(e.Artist).FirstOrDefault() ?? "", StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && g.Count() >= 4).OrderByDescending(g => g.Count()).Take(12).Select(g => g.Key).ToList();
        var known = _releases.Artists;
        var played = new List<(string, string, string?)>();
        foreach (var name in names)
        {
            if (known.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } a)
            {
                played.Add((a.Id, a.Name, a.ImageUrl));
                continue;
            }
            try
            {
                if (await _music.FindArtistAsync(name, CancellationToken.None) is { Id: { } id } found && found.Title.Equals(name, StringComparison.OrdinalIgnoreCase)) played.Add((id, found.Title, found.ImageUrl));
            }
            catch (Exception e) { Log.Info("releases", $"{name}: {Log.Describe(e)}"); }
        }
        _releases.Watch(played);
    }

    // ---------------------------------------------------------------- on Home, and on a page of its own

    private const string ReleaseRowName = "New from artists you follow";
    private HomeSection? _releaseRow;

    private static HomeItem ReleaseTile(FoundRelease r) =>
        new() { Kind = HomeItemKind.MusicAlbum, Id = r.Id, Title = r.Title, Subtitle = $"{r.Artist} · {r.Kind}", Artist = r.Artist, ImageUrl = r.ImageUrl };

    /// <summary>Home's row of what came out in the last month; null without anything.</summary>
    private HomeSection? ReleaseRow()
    {
        if (_releaseRow != null) return _releaseRow;
        var lately = _releases.Found.Where(f => DateTime.UtcNow - f.FoundUtc < TimeSpan.FromDays(30)).Select(ReleaseTile).ToList();
        return lately.Count == 0 ? null : _releaseRow = new HomeSection { Title = ReleaseRowName, Subtitle = "As it comes out", Items = lately };
    }

    [RelayCommand]
    private Task OpenReleases()
    {
        Visit("releases", OpenReleases);
        SelectedPlaylist = null;
        return LoadViewAsync(_ =>
        {
            ViewDescription = _releases.Found.Count == 0 ? L.T("Nothing yet. Follow artists with the bell on their page, and what they release shows up here.") : "";
            var tiles = _releases.Found.Select(ReleaseTile).ToList();
            if (tiles.Count > 0) ViewSections.Add(new HomeSection { Title = "", Items = tiles, Wrap = true });
            return Task.FromResult((L.T("New music"), L.T("From the artists you follow"), (string?)null, new List<Track>()));
        });
    }
}
