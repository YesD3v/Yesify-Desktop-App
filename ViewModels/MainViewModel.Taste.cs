// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>The recommendation settings, for the sliders and switches.</summary>
public sealed class TasteView(TasteSettings s, Action changed) : ObservableObject
{
    private void Set<T>(T was, T now, Action<T> store, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(was, now)) return;
        store(now);
        OnPropertyChanged(name);
        if (name == nameof(Fresh)) OnPropertyChanged(nameof(FreshText));
        if (name == nameof(Depth)) OnPropertyChanged(nameof(DepthText));
        if (name == nameof(MixLength)) OnPropertyChanged(nameof(MixLengthText));
        changed();
    }

    public double Fresh { get => s.Fresh; set => Set(s.Fresh, Math.Clamp(Math.Round(value / 5) * 5, 0, 100), v => s.Fresh = v); }
    public string FreshText => s.Fresh switch { 0 => L.T("Only known"), < 35 => L.T("Familiar"), <= 65 => L.T("Balanced"), < 100 => L.T("Mostly new"), _ => L.T("Only new") };

    public double Depth { get => s.Depth; set => Set(s.Depth, Math.Clamp(Math.Round(value / 5) * 5, 0, 100), v => s.Depth = v); }
    public string DepthText => s.Depth switch { < 20 => L.T("Hits only"), < 45 => L.T("Hits"), <= 55 => L.T("Balanced"), <= 80 => L.T("Deeper"), _ => L.T("Deep cuts") };

    public double MixLength { get => s.MixLength; set => Set(s.MixLength, (int)Math.Clamp(Math.Round(value / 5) * 5, 15, 100), v => s.MixLength = v); }
    public string MixLengthText => L.F($"{s.MixLength} songs");

    public string Reach => s.Reach;
    public string Repeats => s.Repeats;
    public string Pace => s.Pace;
    public string NewPicks => s.NewPicks;

    public bool Explicit { get => s.Explicit; set => Set(s.Explicit, value, v => s.Explicit = v); }
    public bool UsePlays { get => s.UsePlays; set => Set(s.UsePlays, value, v => s.UsePlays = v); }
    public bool UseSkips { get => s.UseSkips; set => Set(s.UseSkips, value, v => s.UseSkips = v); }
    public bool UseLiked { get => s.UseLiked; set => Set(s.UseLiked, value, v => s.UseLiked = v); }
    public bool UsePlaylists { get => s.UsePlaylists; set => Set(s.UsePlaylists, value, v => s.UsePlaylists = v); }
    public bool KeepPlaying { get => s.KeepPlaying; set => Set(s.KeepPlaying, value, v => s.KeepPlaying = v); }
    public bool FreshShuffle { get => s.FreshShuffle; set => Set(s.FreshShuffle, value, v => s.FreshShuffle = v); }
    public bool SmartShuffle { get => s.SmartShuffle; set => Set(s.SmartShuffle, value, v => s.SmartShuffle = v); }

    /// <summary>"2", "3" or "4": one of the list's songs in every so many is followed by a pick.</summary>
    public string SmartEvery => s.SmartEvery.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public IRelayCommand<string> SetSmartEvery => new RelayCommand<string>(v =>
    {
        if (int.TryParse(v, out var n) && n is >= 2 and <= 4) Set(s.SmartEvery, n, x => s.SmartEvery = x, nameof(SmartEvery));
    });

    public IRelayCommand<string> SetReach => new RelayCommand<string>(v => Set(s.Reach, v ?? "normal", x => s.Reach = x, nameof(Reach)));
    public IRelayCommand<string> SetRepeats => new RelayCommand<string>(v => Set(s.Repeats, v ?? "normal", x => s.Repeats = x, nameof(Repeats)));
    public IRelayCommand<string> SetPace => new RelayCommand<string>(v => Set(s.Pace, v ?? "normal", x => s.Pace = x, nameof(Pace)));
    public IRelayCommand<string> SetNewPicks => new RelayCommand<string>(v => Set(s.NewPicks, v ?? "daily", x => s.NewPicks = x, nameof(NewPicks)));

    /// <summary>Everything may be different.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>A type of music in Settings: how much of what you play it is, and how much of it you want.</summary>
public sealed class StyleChoice(string name, double share, string state, Action<StyleChoice, string> pick) : ObservableObject
{
    public string Name => name;
    public string ShownName => L.T(name);
    public string Detail => share >= 0.005 ? L.F($"{Math.Max(1, Math.Round(share * 100)):0}% of what you play") : L.T("Not in what you play");

    /// <summary>"never", "less", "normal" or "more".</summary>
    public string State { get; private set; } = state;
    public bool IsNever => State == "never";

    public IRelayCommand<string> Pick => new RelayCommand<string>(to =>
    {
        if (to == null || to == State) return;
        State = to;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsNever));
        pick(this, to);
    });

    /// <summary>For the small chips: none of it, or as usual again.</summary>
    public IRelayCommand Flip => new RelayCommand(() => Pick.Execute(IsNever ? "normal" : "never"));
}

/// <summary>A row of Home that can be switched off.</summary>
public sealed class HomeRowChoice(string name, string detail, bool on, Action<string, bool> changed) : ObservableObject
{
    private bool _on = on;
    public string Name => name;
    public string ShownName => L.T(name);
    public string Detail => L.T(detail);
    public bool IsOn
    {
        get => _on;
        set
        {
            if (SetProperty(ref _on, value)) changed(name, value);
        }
    }
}

/// <summary>
/// Settings, Recommendations: everything that decides what Yesify picks for you, and "Not Interested" wherever it's
/// clicked. Changes to what's picked make Home again once Settings is closed.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Which type of music an artist makes (shared: it's asked from several places).</summary>
    private static readonly Styles TypesOfMusic = new();
    private readonly NotInterestedService _notInterested = new(TypesOfMusic.Known);

    private TasteView? _tasteView;
    public TasteView Taste => _tasteView ??= new(_settings.Taste, OnTasteChanged);

    private TasteRules TasteRules() => new(_settings.Taste.Copy(), _notInterested.Current, TypesOfMusic.Known);

    private void OnTasteChanged()
    {
        SaveSettingsSoon();
        OnPropertyChanged(nameof(IsTasteChanged));
        if (!_settings.Taste.SmartShuffle && SmartShuffle) StopSmartShuffle(); // switched off: what it mixed in goes
        OnPropertyChanged(nameof(ShuffleTip));
    }

    /// <summary>Anything on the page isn't as it came.</summary>
    public bool IsTasteChanged => _settings.Taste is var t && (t.PicksBy != new TasteSettings().PicksBy || t.HiddenRows.Count > 0 || t.NewPicks != "daily" || t.Charts != "" || !t.KeepPlaying || !t.FreshShuffle || !t.SmartShuffle || t.SmartEvery != 2);

    [RelayCommand]
    private void ResetTaste()
    {
        var (now, came) = (_settings.Taste, new TasteSettings());
        (now.Fresh, now.Depth, now.Reach, now.Repeats, now.Pace, now.Explicit, now.MixLength) = (came.Fresh, came.Depth, came.Reach, came.Repeats, came.Pace, came.Explicit, came.MixLength);
        (now.UsePlays, now.UseSkips, now.UseLiked, now.UsePlaylists, now.NewPicks, now.Charts, now.KeepPlaying, now.FreshShuffle) =
            (came.UsePlays, came.UseSkips, came.UseLiked, came.UsePlaylists, came.NewPicks, came.Charts, came.KeepPlaying, came.FreshShuffle);
        (now.SmartShuffle, now.SmartEvery) = (came.SmartShuffle, came.SmartEvery);
        now.Styles.Clear();
        now.HiddenRows.Clear();
        Taste.Refresh();
        ShowHomeData(_home);
        OnPropertyChanged(nameof(ChartsCountry));
        OnTasteChanged();
        _ = ShowTasteAsync();
        Tell(L.T("Recommendations are back to how they came"));
    }

    // ---------------------------------------------------------------- what you play, by artist and by type of music

    /// <param name="Artists">How much you play each artist.</param>
    /// <param name="Shares">Each type of music's part of that, 0 to 1 (of the artists whose type is known).</param>
    private sealed record Profile(Dictionary<string, double> Artists, Dictionary<string, double> Shares, DateTime AtUtc);

    private Profile? _profile;

    private async Task<Profile> TasteProfileAsync(bool now = false)
    {
        if (!now && _profile is { } had && DateTime.UtcNow - had.AtUtc < TimeSpan.FromMinutes(20)) return had;
        // As they are: the lists keep changing while this is worked out.
        var (history, liked, library, rules) = (_listening.Events.ToList(), _liked.Tracks.ToList(), _library.AllTracks([]).ToList(), TasteRules());
        return _profile = await Task.Run(() =>
        {
            var artists = Recommender.ArtistScores(history, liked, library, rules);
            var known = artists.Select(a => (Style: TypesOfMusic.Known(a.Key), a.Value)).Where(a => a.Style != null).ToList();
            var total = Math.Max(1e-9, known.Sum(a => a.Value));
            return new Profile(artists, known.GroupBy(a => a.Style!).ToDictionary(g => g.Key, g => g.Sum(a => a.Value) / total), DateTime.UtcNow);
        });
    }

    private Task? _learning;

    /// <summary>Finds out what the artists you play most make, a few at a time; each is asked about once and remembered.</summary>
    private Task LearnStylesAsync() => _learning is { IsCompleted: false } busy ? busy : _learning = LearnAsync();

    private async Task LearnAsync()
    {
        try
        {
            var profile = await TasteProfileAsync();
            var top = profile.Artists.OrderByDescending(a => a.Value).Take(40).Select(a => a.Key).ToList();
            if (top.All(a => TypesOfMusic.Known(a) != null)) return;
            await TypesOfMusic.LearnAsync(top, 40, CancellationToken.None);
            await TasteProfileAsync(now: true);
            OnPropertyChanged(nameof(HotOptions));
        }
        catch (Exception e) { Log.Info("taste", Log.Describe(e)); }
    }

    // ---------------------------------------------------------------- the page

    /// <summary>What you play most, each with how much of it you want.</summary>
    public ObservableCollection<StyleChoice> MainStyles { get; } = [];
    /// <summary>Every other type of music: on, or turned down.</summary>
    public ObservableCollection<StyleChoice> OtherStyles { get; } = [];
    public ObservableCollection<NotEntry> TurnedDown { get; } = [];
    public ObservableCollection<HomeRowChoice> HomeRows { get; } = [];

    [ObservableProperty] private bool _isLearningStyles;

    /// <summary>Fills the page in: what's known at once, and again when the rest has been looked up.</summary>
    private async Task ShowTasteAsync()
    {
        if (HomeRows.Count == 0)
            foreach (var (name, detail) in RowNames) HomeRows.Add(new HomeRowChoice(name, detail, !_settings.Taste.HiddenRows.Contains(name), SetHomeRow));
        else
            foreach (var row in HomeRows) row.IsOn = !_settings.Taste.HiddenRows.Contains(row.Name);
        RefreshTurnedDown();
        ShowStyles(await TasteProfileAsync(now: true));
        var before = _profile!.Shares.Count;
        IsLearningStyles = true;
        await LearnStylesAsync();
        IsLearningStyles = false;
        if (_profile.Shares.Count != before || MainStyles.Count == 0) ShowStyles(_profile);
    }

    private string StateOf(string style) => _notInterested.Current.Style(style) ? "never" : _settings.Taste.Styles.GetValueOrDefault(style, "normal");

    private void ShowStyles(Profile profile)
    {
        // Yours first; anything you've asked for more or less of stays with them.
        var mine = Styles.All.Where(s => profile.Shares.GetValueOrDefault(s) >= 0.02 || StateOf(s) is "more" or "less")
            .OrderByDescending(s => profile.Shares.GetValueOrDefault(s)).Take(8).ToList();
        StyleChoice Choice(string s) => new(s, profile.Shares.GetValueOrDefault(s), StateOf(s), SetStyle);
        if (!mine.SequenceEqual(MainStyles.Select(s => s.Name)) || MainStyles.Any(s => s.State != StateOf(s.Name)))
        {
            MainStyles.Clear();
            foreach (var s in mine) MainStyles.Add(Choice(s));
        }
        OtherStyles.Clear();
        foreach (var s in Styles.All.Except(mine)) OtherStyles.Add(Choice(s));
        OnPropertyChanged(nameof(HasMainStyles));
    }

    public bool HasMainStyles => MainStyles.Count > 0;

    private void SetStyle(StyleChoice style, string state)
    {
        var entry = new NotEntry(NotKind.Style, style.Name, style.Name);
        _settings.Taste.Styles.Remove(style.Name);
        if (state is "more" or "less") _settings.Taste.Styles[style.Name] = state;
        if (state == "never") _notInterested.Add(entry);
        else if (_notInterested.Has(entry)) _notInterested.Remove(entry);
        OnTasteChanged();
        OnNotInterestedChanged();
    }

    private static readonly (string Name, string Detail)[] RowNames =
    [
        ("Your Mixes", "Discover Mix and your Daily Mixes"),
        ("Songs you might like", "New songs, one by one"),
        ("More mixes for you", "On Repeat, Rewind and a mix for each of your top artists"),
        (ReleaseRowName, "Their albums and singles, as they come out"),
        ("New releases for you", "From artists you listen to"),
        ("Your top artists", "Who you play most"),
        ("Artists you might like", "Who fans of your favourites listen to"),
        ("Recently played", "Your last songs"),
    ];

    private void SetHomeRow(string name, bool on)
    {
        if (on) _settings.Taste.HiddenRows.Remove(name);
        else if (!_settings.Taste.HiddenRows.Contains(name)) _settings.Taste.HiddenRows.Add(name);
        ShowHomeData(_home);
        OnTasteChanged();
    }

    /// <summary>Whose charts Explore shows, in words.</summary>
    public string ChartsCountry => _settings.Taste.Charts.Length == 2 ? Charts.CountryName(_settings.Taste.Charts) : L.F($"This PC's ({Charts.CountryName(Charts.Country(""))})");

    /// <summary>The countries to choose from; "" is this PC's.</summary>
    public IReadOnlyList<(string Code, string Name)> ChartCountries =>
        [("", L.F($"This PC's ({Charts.CountryName(Charts.Country(""))})")), .. Charts.Countries.Select(c => (c, Charts.CountryName(c))).OrderBy(c => c.Item2)];

    public void SetChartsCountry(string code)
    {
        if (_settings.Taste.Charts == code) return;
        _settings.Taste.Charts = code;
        OnPropertyChanged(nameof(ChartsCountry));
        OnTasteChanged();
    }

    private string? _picksBy; // what Home's picks were last made by

    private string PicksBy => $"{_settings.Taste.PicksBy}|{string.Join(',', _notInterested.Entries.Where(e => e.Kind is NotKind.Style or NotKind.Artist).Select(e => e.Key).Order())}";

    /// <summary>Settings was closed: if what picks the songs has changed, they're picked again.</summary>
    private void ApplyTaste()
    {
        if (_picksBy == null || _picksBy == PicksBy) return;
        _ = RemakeHomeAsync();
        DropFromExplore();
    }

    private async Task RemakeHomeAsync()
    {
        _picksBy = PicksBy;
        Working(L.T("Making your mixes again"));
        await BuildHomeAsync(DaySeed());
        WorkDone(L.T("Your mixes are up to date"));
    }

    // ================================================================ not interested

    public bool HasNotInterested => _notInterested.Count > 0;

    public string NotInterestedSummary => _notInterested.Count == 0
        ? L.T("Nothing yet. Right-click a song, album, artist or mix and open Not Interested")
        : L.F($"{_notInterested.Count:N0} kept out of everything Yesify picks. Click one to allow it again");

    private void RefreshTurnedDown()
    {
        // (Types of music have their own place on the page.)
        var wanted = _notInterested.Entries.Where(e => e.Kind != NotKind.Style).ToList();
        if (wanted.SequenceEqual(TurnedDown)) return;
        TurnedDown.Clear();
        foreach (var e in wanted) TurnedDown.Add(e);
    }

    private void OnNotInterestedChanged()
    {
        OnPropertyChanged(nameof(HasNotInterested));
        OnPropertyChanged(nameof(NotInterestedSummary));
        RefreshTurnedDown();
    }

    /// <summary>What about a song can be turned down (its type of music only once that's known).</summary>
    public List<NotEntry> NotChoices(Track t) => NotInterestedService.About(t, TypesOfMusic.Known(t.Artist));

    public List<NotEntry> NotChoices(HomeItem i) => NotInterestedService.About(i, StyleOf(i));

    private static string? StyleOf(HomeItem i) => i.Kind switch
    {
        HomeItemKind.MusicCategory => Styles.Match(i.KeptTitle),
        HomeItemKind.Artist or HomeItemKind.MusicArtist => TypesOfMusic.Known(i.Title),
        HomeItemKind.Track when i.Tracks != null && i.Index < i.Tracks.Count => TypesOfMusic.Known(i.Tracks[i.Index].Artist),
        _ => i.Style ?? (i.By.Length > 0 ? TypesOfMusic.Known(i.By) : null),
    };

    /// <summary>The artist's type of music, looked up for a menu that's open.</summary>
    public Task<string?> TypeOfMusicAsync(string artist) => TypesOfMusic.GetAsync(artist);

    public bool IsNotInterested(NotEntry e) => _notInterested.Has(e);
    public bool IsNotInterested(Track t) => _notInterested.Current.Song(t);

    /// <summary>
    /// "Not Interested" in a song, an artist, an album, a type of music or a tile: everything Yesify picks leaves it
    /// out from now on, and what's on screen goes at once. Clicking the pill takes it back.
    /// </summary>
    public void NotInterested(NotEntry entry)
    {
        var before = RememberHome();
        _notInterested.Add(entry);
        _settings.Taste.Styles.Remove(entry.Kind == NotKind.Style ? entry.Key : "");
        DropFromHome();
        DropFromExplore();
        DropFromQueue();
        OnNotInterestedChanged();
        var said = entry.Kind switch
        {
            NotKind.Song => L.F($"“{entry.Name}” won't be picked for you again"),
            NotKind.Album => L.F($"Nothing from “{entry.Name}” will be picked for you"),
            NotKind.Artist => L.F($"No more {entry.Name} in your picks"),
            NotKind.Style => L.F($"No more {L.T(entry.Name)} in your picks"),
            _ => L.F($"“{entry.Name}” won't show up again"),
        };
        Flash(new Notice(EndWork(), NoticeKind.Done, $"{said}  ·  {L.T("Undo")}", Click: () =>
        {
            _remake?.Stop();
            _notInterested.Remove(entry);
            PutHomeBack(before);
            AfterAllowed(entry);
        }, Tip: L.T("Click to undo")), 5);
        // An artist or a whole type of music leaves gaps: the mixes are filled up again, once you're done clicking.
        if (entry.Kind is NotKind.Artist or NotKind.Style) RemakeSoon();
    }

    /// <summary>Takes it back.</summary>
    [RelayCommand]
    private void AllowAgain(NotEntry? entry)
    {
        if (entry == null) return;
        _notInterested.Remove(entry);
        AfterAllowed(entry);
        if (entry.Kind is NotKind.Artist or NotKind.Style && !IsSettingsOpen) RemakeSoon();
    }

    private void AfterAllowed(NotEntry entry)
    {
        DropFromExplore();
        OnNotInterestedChanged();
        if (IsSettingsOpen) return; // it's gone from the list: that says it
        Tell(entry.Kind is NotKind.Artist or NotKind.Style ? L.F($"{entry.ShownName} can be picked again") : L.F($"“{entry.ShownName}” can be picked again"));
    }

    private DispatcherTimer? _remake;

    private void RemakeSoon()
    {
        if (_remake == null)
        {
            _remake = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(8) };
            _remake.Tick += (_, _) =>
            {
                _remake.Stop();
                if (IsSettingsOpen || _picksBy == PicksBy) return; // (closing Settings does it)
                _picksBy = PicksBy;
                _ = BuildHomeAsync(DaySeed(), quietly: true);
            };
        }
        _remake.Stop();
        _remake.Start();
    }

    [RelayCommand]
    private void ClearNotInterested()
    {
        _notInterested.Clear();
        OnNotInterestedChanged();
        DropFromExplore();
        if (_profile != null) ShowStyles(_profile);
        Tell(L.T("Everything can be picked for you again"));
        if (!IsSettingsOpen) RemakeSoon();
    }

    // ---------------------------------------------------------------- what Yesify queued itself

    /// <summary>From this song of the queue's on, Yesify picked them (a mix, a radio, what plays after the queue).</summary>
    private int _pickedFrom = int.MaxValue;

    /// <summary>Songs turned down leave the queue too, if it was Yesify that put them there.</summary>
    private void DropFromQueue()
    {
        if (_pickedFrom == int.MaxValue && _smartPicks.Count == 0 || _orderPos + 1 >= _order.Count) return;
        var rules = _notInterested.Current;
        var rest = _order.Skip(_orderPos + 1).ToList();
        var stay = rest.Where(i => i < _pickedFrom && !_smartPicks.Contains(_context[i]) || !rules.Rejects(_context[i])).ToList();
        if (stay.Count == rest.Count) return;
        _order = [.. _order.Take(_orderPos + 1), .. stay];
        RefreshQueue();
        _youtube.Prefetch(PeekNext());
    }
}
