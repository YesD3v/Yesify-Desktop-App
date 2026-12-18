// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>A setting found by the search box in Settings, and the page it's on.</summary>
public sealed record SettingHit(string Page, string PageName, string Title, string Words);

/// <summary>A language to translate lyrics into.</summary>
public sealed record LanguageChoice(string Code, string Name);

/// <summary>How lyrics look in one place, for the sliders: every change shows at once.</summary>
public sealed class LyricsLookView(LyricsLook look, Action changed) : ObservableObject
{
    /// <summary>Percent of the usual size.</summary>
    public double Size { get => look.Size; set => Set(Math.Clamp(Math.Round(value), 60, 160), look.Size, v => look.Size = v, nameof(Size)); }
    /// <summary>Percent of the usual room between lines.</summary>
    public double Gap { get => look.Gap; set => Set(Math.Clamp(Math.Round(value), 20, 300), look.Gap, v => look.Gap = v, nameof(Gap)); }
    /// <summary>Percent of the usual blur on the lines not being sung.</summary>
    public double Blur { get => look.Blur; set => Set(Math.Clamp(Math.Round(value), 0, 200), look.Blur, v => look.Blur = v, nameof(Blur)); }

    private void Set(double value, double current, Action<double> store, string name)
    {
        if (value == current) return;
        store(value);
        OnPropertyChanged(name);
        changed();
    }

    public void Reset() => (Size, Gap, Blur) = (100, 100, 100);
}

/// <summary>The Settings pop-up: its pages and search, and the settings for lyrics, covers and your own files.</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private bool _isSettingsOpen;
    /// <summary>The page showing: "playback", "equalizer", "lyrics", "appearance"...</summary>
    [ObservableProperty] private string _settingsPage = "playback";
    [ObservableProperty] private string _settingsQuery = "";

    /// <param name="page">The page to open at; the last one when it isn't said.</param>
    [RelayCommand]
    private void OpenSettings(string? page)
    {
        IsSearchOpen = false;
        SettingsQuery = "";
        if (!string.IsNullOrEmpty(page)) SettingsPage = page;
        UpdateCacheText();
        if (SettingsPage == "storage") _ = MeasureStorageAsync();
        if (SettingsPage == "taste") _ = ShowTasteAsync();
        IsSettingsOpen = true;
    }

    partial void OnSettingsPageChanged(string value)
    {
        if (value == "storage") _ = MeasureStorageAsync();
        if (value == "taste") _ = ShowTasteAsync();
    }

    partial void OnIsSettingsOpenChanged(bool value)
    {
        if (!value) ApplyTaste();
    }

    // ---------------------------------------------------------------- what takes up space

    /// <summary>What Yesify keeps on this PC, the bar at the top of Storage.</summary>
    [ObservableProperty] private IReadOnlyList<StoragePart> _storageParts = [];
    [ObservableProperty] private string _storageTotal = "";

    private async Task MeasureStorageAsync()
    {
        static long SizeOf(params string[] folders) => folders.Where(Directory.Exists).Sum(d =>
        {
            try { return new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
            catch { return 0; }
        });
        var sizes = await Task.Run(() => new[]
        {
            SizeOf(OfflineMusic.Dir), SizeOf(LocalMusic.Dir), YouTubeService.CacheSize(),
            SizeOf(Path.Combine(Storage.LocalDir, "covers"), Path.Combine(Storage.LocalDir, "local-covers"), MixCovers.Dir, LibraryService.CoversDir),
        });
        string[] names = [L.T("Downloads"), L.T("Your files"), L.T("Song cache"), L.T("Covers")];
        double[] shades = [1, 0.72, 0.46, 0.26];
        StorageParts = sizes.Select((bytes, i) => new StoragePart(names[i], FormatSize(bytes), bytes, shades[i])).Where(p => p.Bytes > 0).ToList();
        StorageTotal = FormatSize(sizes.Sum());
    }

    [RelayCommand]
    private void CloseSettings()
    {
        IsEditingTheme = false;
        IsSettingsOpen = false;
    }

    [RelayCommand]
    private void ShowSettingsPage(string? page)
    {
        IsEditingTheme = false;
        SettingsPage = page ?? "playback";
        SettingsQuery = "";
    }

    private static readonly SettingHit[] AllSettings =
    [
        new("playback", "Playback", "Speed", "faster slower tempo"),
        new("playback", "Playback", "Slowed, nightcore", "reverb style edit sped up"),
        new("playback", "Playback", "Pitch", "higher lower semitones key follows speed record"),
        new("playback", "Playback", "Reverb", "room hall echo space"),
        new("playback", "Playback", "Just for this song", "own speed equalizer remember per song"),
        new("playback", "Playback", "Same loudness for every song", "normalize volume level quiet loud lufs replaygain"),
        new("playback", "Playback", "Speakers and headphones", "output device play on bluetooth headset"),
        new("playback", "Playback", "Pause when headphones are unplugged", "disconnect resume bluetooth"),
        new("playback", "Playback", "8D audio", "spatial surround headphones orbit circle"),
        new("playback", "Playback", "Music quality", "opus aac data saver bitrate kbps"),
        new("equalizer", "Equalizer", "Equalizer", "eq bass treble bands presets boost"),
        new("equalizer", "Equalizer", "Save a curve", "own preset custom equalizer"),
        new("lyrics", "Lyrics", "Lyrics timing", "sync offset delay early late sooner later nudge"),
        new("lyrics", "Lyrics", "Where lyrics come from", "source netease lrclib youtube music wrong switch"),
        new("lyrics", "Lyrics", "Translate lyrics", "language translation"),
        new("lyrics", "Lyrics", "Side panel lyrics", "text size spacing distance blur sidebar"),
        new("lyrics", "Lyrics", "Cinema lyrics", "text size spacing distance blur"),
        new("shortcuts", "Shortcuts", "Keyboard shortcuts", "keys space change hotkey custom"),
        new("shortcuts", "Shortcuts", "Shortcuts in games and other apps", "global hotkey system wide everywhere"),
        new("mini", "Miniplayer", "Miniplayer", "small floating window on top opacity transparent see-through taskbar snap"),
        new("mini", "Miniplayer", "Lyrics in the miniplayer", "line words"),
        new("mini", "Miniplayer", "Open when minimized", "automatic"),
        new("playback", "Playback", "What a double-click does", "click play next queue"),
        new("appearance", "Appearance", "Dark or light", "white bright night day mode theme windows"),
        new("appearance", "Appearance", "Language", "english français español português deutsch italiano translate"),
        new("appearance", "Appearance", "Look", "halftone liquid glass theme style"),
        new("appearance", "Appearance", "Color theme", "dynamic album cover accent custom preset background"),
        new("appearance", "Appearance", "Tint, brightness and motion", "background fps frame rate darker"),
        new("covers", "Covers", "Mix covers", "photo full dotted dynamic color background custom own picture name text"),
        new("covers", "Covers", "Genre cards", "dotted dynamic color background icons names text explore"),
        new("sleep", "Sleep screen", "Sleep screen", "idle clock screensaver start after"),
        new("taste", "Recommendations", "Familiar or new", "algorithm recommendations discover mix known fresh taste"),
        new("taste", "Recommendations", "Hits or deep cuts", "algorithm popular underground"),
        new("taste", "Recommendations", "How far it looks", "algorithm similar artists reach"),
        new("taste", "Recommendations", "Songs in a mix", "length size daily"),
        new("taste", "Recommendations", "Explicit songs", "clean swearing"),
        new("taste", "Recommendations", "Types of music", "genre style hip-hop rock pop more less never"),
        new("taste", "Recommendations", "Not interested", "hidden blocked artist album song reset undo"),
        new("taste", "Recommendations", "New music from artists you follow", "releases album single notification bell alert"),
        new("taste", "Recommendations", "Learns from", "history skips liked playlists data"),
        new("taste", "Recommendations", "Rows on Home", "hide show mixes releases recently played"),
        new("taste", "Recommendations", "Charts", "country explore"),
        new("taste", "Recommendations", "Keep playing", "autoplay queue ends radio"),
        new("taste", "Recommendations", "Shuffle", "random fresh"),
        new("taste", "Recommendations", "Listening history", "clear forget"),
        new("local", "Your files", "Your own music", "local files folder mp3 flac add songs"),
        new("import", "Import", "Import a playlist", "spotify apple music youtube soundcloud deezer link"),
        new("discord", "Discord", "Discord status", "rich presence rpc"),
        new("discord", "Discord", "Discord buttons, album, pause", "link member list name"),
        new("storage", "Storage", "Offline mode", "no internet airplane"),
        new("storage", "Storage", "Move it to another folder or drive", "storage place location disk path change"),
        new("storage", "Storage", "Downloaded songs", "offline download saved folder remove"),
        new("storage", "Storage", "Song cache", "cache disk space keep audio"),
        new("about", "About", "Updates", "version new update check download restart automatic"),
        new("about", "About", "About Yesify", "version license libraries"),
        new("about", "About", "Stats for nerds", "bitrate codec numbers debug info"),
        new("about", "About", "Log", "errors problems diagnostics"),
    ];

    public IReadOnlyList<SettingHit> SettingHits
    {
        get
        {
            var words = QueryWords(SettingsQuery);
            return words.Length == 0 ? [] : AllSettings.Select(s => (Said: s with { Title = L.T(s.Title), PageName = L.T(s.PageName) }, s))
                .Where(x => MatchesAll($"{x.Said.Title} {x.Said.PageName} {L.T(x.s.Words)} {x.s.Title} {x.s.PageName} {x.s.Words}", words)).Select(x => x.Said).ToList();
        }
    }

    public bool IsSearchingSettings => SettingsQuery.Trim().Length > 0;

    partial void OnSettingsQueryChanged(string value)
    {
        OnPropertyChanged(nameof(SettingHits));
        OnPropertyChanged(nameof(IsSearchingSettings));
    }

    // ---------------------------------------------------------------- language

    /// <summary>What Yesify speaks: "windows" (the same as Windows) or one of <see cref="L.Languages"/>.</summary>
    public string Language => L.Languages.Any(l => l.Code == _settings.Language) ? _settings.Language : "windows";

    public string LanguageName => OwnLanguages.First(l => l.Code == Language).Name;

    public IReadOnlyList<(string Code, string Name)> OwnLanguages => [("windows", L.T("Same as Windows")), .. L.Languages];

    /// <summary>Under its name in English too, for whoever ended up in a language they can't read.</summary>
    public string? LanguageDetail => L.Code == "en" ? null : "Language";

    /// <summary>The windows are made again, in the new language.</summary>
    public event Action? LanguageChanged;

    public void SetLanguage(string code)
    {
        if (code == Language) return;
        _settings.Language = code;
        SaveSettings();
        var before = L.Code;
        L.Use(code);
        if (L.Code == before)
        {
            OnPropertyChanged(nameof(LanguageName));
            return;
        }
        // What was put into words before is said again.
        StopRecording();
        _releaseRow = null;
        foreach (var row in Shortcut) ShowShortcut(row);
        FillThemes();
        RefreshLibrary();
        UpdateCacheText();
        UpdateStatus = L.T("Looks for a newer version when it starts, and every few hours");
        OnImportTextChanged(ImportText);
        RunSearch();
        _ = MeasureStorageAsync();
        if (_explore != null) _ = ArrangeExploreAsync();
        ExploreRows.Clear();
        ShowHomeData(_home, redraw: true);
        ShowHome();
        OnPropertyChanged(string.Empty);
        LanguageChanged?.Invoke();
    }

    // ---------------------------------------------------------------- lyrics

    private readonly Translator _translator = new();
    private LyricsLookView? _sideLook, _cinemaLook;

    public LyricsLookView SideLook => _sideLook ??= new(_settings.SideLyrics, OnLyricsLook);
    public LyricsLookView CinemaLook => _cinemaLook ??= new(_settings.CinemaLyrics, OnLyricsLook);

    /// <summary>Raised when the lyrics' size, spacing or blur changed, or translations came in.</summary>
    public event Action? LyricsLookChanged;

    private void OnLyricsLook()
    {
        SaveSettingsSoon();
        LyricsLookChanged?.Invoke();
    }

    [RelayCommand] private void ResetSideLook() => SideLook.Reset();
    [RelayCommand] private void ResetCinemaLook() => CinemaLook.Reset();

    public IReadOnlyList<LanguageChoice> Languages { get; } = Translator.Languages.Select(l => new LanguageChoice(l.Code, l.Name)).ToList();

    public bool TranslateLyrics
    {
        get => _settings.TranslateLyrics;
        set
        {
            if (_settings.TranslateLyrics == value) return;
            _settings.TranslateLyrics = value;
            SaveSettings();
            OnPropertyChanged();
            _ = TranslateShownAsync(redo: true);
        }
    }

    public string TranslateTo => _settings.TranslateTo;

    [RelayCommand]
    private void SetTranslateTo(string? code)
    {
        if (code == null || _settings.TranslateTo == code) return;
        _settings.TranslateTo = code;
        SaveSettings();
        OnPropertyChanged(nameof(TranslateTo));
        if (!TranslateLyrics) TranslateLyrics = true;
        else _ = TranslateShownAsync(redo: true);
    }

    private CancellationTokenSource? _translateCts;
    private string? _translatedTo;

    /// <summary>Puts translations under the lyrics showing (or takes them away).</summary>
    private async Task TranslateShownAsync(bool redo = false)
    {
        _translateCts?.Cancel();
        var cts = _translateCts = new CancellationTokenSource();
        var lines = Lyrics.ToList();
        if (redo || !TranslateLyrics || _translatedTo != TranslateTo)
            foreach (var l in lines) l.Translation = null;
        if (TranslateLyrics && lines.Count > 0 && lines.All(l => l.Translation == null))
        {
            _translatedTo = TranslateTo;
            try { await _translator.TranslateAsync(lines, TranslateTo, cts.Token); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                if (!cts.IsCancellationRequested) Fail(L.T("Couldn't translate the lyrics"), e, "lyrics");
                return;
            }
        }
        if (!cts.IsCancellationRequested) LyricsLookChanged?.Invoke();
    }

    /// <summary>Has the next song's lyrics (and their translation) ready before it starts.</summary>
    private async Task PreloadLyricsAsync(Track? next)
    {
        if (next == null || next.Duration <= TimeSpan.Zero) return; // without its length they'd be fetched again anyway
        try
        {
            await Task.Delay(1500);
            if (!ReferenceEquals(PeekNext(), next)) return; // skipped on meanwhile
            var lines = PickLyrics(next, await FindLyricsAsync(next, next.Duration, CancellationToken.None))?.Lines ?? [];
            if (TranslateLyrics && _translatedTo == TranslateTo && lines.Count > 0 && lines.All(l => l.Translation == null))
                await _translator.TranslateAsync(lines, TranslateTo, CancellationToken.None);
        }
        catch (Exception e) { Log.Info("lyrics", $"couldn't preload \"{next.Title}\": {Log.Describe(e)}"); }
    }

    // ---------------------------------------------------------------- covers

    /// <summary>"photo", "dots", "mono" or "custom".</summary>
    // Switches that go together any way you like: dotted in the background's color, in full with the name on it...
    public bool MixDots { get => _settings.MixDots; set => SetCover(_settings.MixDots, value, v => _settings.MixDots = v); }
    public bool MixDynamic { get => _settings.MixDynamic; set => SetCover(_settings.MixDynamic, value, v => _settings.MixDynamic = v); }
    public bool MixNames { get => _settings.MixNames; set => SetCover(_settings.MixNames, value, v => _settings.MixNames = v); }
    /// <summary>One picture of yours on every mix. The first time, the Settings page asks for it.</summary>
    public bool MixOwn { get => _settings.MixOwn && HasMixImage; set => SetCover(_settings.MixOwn, value && HasMixImage, v => _settings.MixOwn = v); }

    public bool GenreDots { get => _settings.GenreDots; set => SetCover(_settings.GenreDots, value, v => _settings.GenreDots = v); }
    public bool GenreDynamic { get => _settings.GenreDynamic; set => SetCover(_settings.GenreDynamic, value, v => _settings.GenreDynamic = v); }
    // The picture, the name or both: switching the last one off switches the other on.
    public bool GenreIcons { get => _settings.GenreIcons; set => SetCover(_settings.GenreIcons, value, v => { _settings.GenreIcons = v; _settings.GenreNames |= !v; }); }
    public bool GenreNames { get => _settings.GenreNames; set => SetCover(_settings.GenreNames, value, v => { _settings.GenreNames = v; _settings.GenreIcons |= !v; }); }

    private void SetCover(bool was, bool now, Action<bool> set)
    {
        if (was == now) return;
        set(now);
        CoversChanged();
    }

    /// <summary>Whether a picture of yours has been chosen.</summary>
    public bool HasMixImage => _settings.MixImage is { } f && File.Exists(f);

    /// <summary>Your own picture for every mix (copied, so it can be moved or deleted afterwards).</summary>
    public void SetMixImage(string path)
    {
        try
        {
            Directory.CreateDirectory(LibraryService.CoversDir);
            var file = Path.Combine(LibraryService.CoversDir, $"mix-{DateTime.Now:yyyyMMddHHmmss}{Path.GetExtension(path).ToLowerInvariant()}");
            File.Copy(path, file, overwrite: true);
            _settings.MixImage = file;
            _settings.MixOwn = true;
            CoversChanged();
        }
        catch (Exception e) { Fail(L.T("Couldn't use that picture"), e, "covers"); }
    }

    private void ApplyCoverStyle()
    {
        MixCovers.Dotted = _settings.MixDots;
        MixCovers.Dynamic = _settings.MixDynamic;
        MixCovers.Names = _settings.MixNames;
        MixCovers.OwnImage = MixOwn ? _settings.MixImage : null;
        MixCovers.GenreDots = _settings.GenreDots;
        MixCovers.GenreIcons = _settings.GenreIcons;
        MixCovers.GenreNames = _settings.GenreNames;
        MixCovers.GenreDynamic = _settings.GenreDynamic;
    }

    private CancellationTokenSource? _restyleCts;

    private async void CoversChanged()
    {
        SaveSettings();
        ApplyCoverStyle();
        foreach (var name in new[] { nameof(MixDots), nameof(MixDynamic), nameof(MixNames), nameof(MixOwn), nameof(HasMixImage), nameof(GenreDots), nameof(GenreDynamic), nameof(GenreIcons), nameof(GenreNames) }) OnPropertyChanged(name);
        _restyleCts?.Cancel();
        var cts = _restyleCts = new CancellationTokenSource();
        Working(L.T("Drawing your covers"));
        try
        {
            AsyncImage.ClearCache();
            await MixCovers.FillAsync(_home.Sections.SelectMany(s => s.Items).ToList(), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            ShowHomeData(_home, redraw: true);
            SaveHome();
            var rows = ExploreRows.ToList(); // the genres' cards
            ExploreRows.Clear();
            foreach (var row in rows) ExploreRows.Add(row);
            WorkDone(L.T("Covers updated"));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Fail(L.T("Couldn't draw the covers"), e, "covers"); }
    }

    // ---------------------------------------------------------------- your own files

    private readonly LocalMusic _local = new();

    public string LocalFolder => LocalMusic.Dir;
    public bool HasLocalMusic => _local.Tracks.Count > 0;
    public string LocalSummary => _local.Tracks.Count switch
    {
        0 => L.T("No songs yet. Add some, or drop them in the folder: MP3, M4A, AAC, FLAC, WAV or WMA."),
        1 => L.T("1 song"),
        var n => L.F($"{n:N0} songs"),
    };

    private void StartLocalMusic()
    {
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _local.Changed += () => ui.BeginInvoke(() =>
        {
            OnPropertyChanged(nameof(HasLocalMusic));
            OnPropertyChanged(nameof(LocalSummary));
            RefreshLibrary();
            if (ViewIsLocal) _ = LoadLocalAsync();
        });
        _ = Task.Run(_local.StartAsync);
    }

    /// <summary>Copies files or folders into the music folder.</summary>
    public async Task AddLocalAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        Working(L.T("Adding songs"));
        try
        {
            var running = true;
            var progress = new Progress<(int Done, int Total)>(p => { if (running) Working(L.F($"Adding {p.Done} of {p.Total} songs"), p.Done / (double)p.Total); });
            var n = await _local.AddAsync(paths, progress);
            running = false;
            Tell(n == 0 ? L.T("No new songs in there") : n == 1 ? L.T("Added 1 song") : L.F($"Added {n:N0} songs"));
        }
        catch (Exception e) { Fail(L.T("Couldn't add those songs"), e, "local"); }
    }

    [RelayCommand]
    private void OpenLocalFolder()
    {
        Directory.CreateDirectory(LocalMusic.Dir);
        OpenPlace(LocalMusic.Dir);
    }

    /// <summary>The open page is your own files': it has Add songs and Open folder.</summary>
    [ObservableProperty] private bool _viewIsLocal;

    [RelayCommand]
    private Task OpenLocal()
    {
        IsSettingsOpen = false;
        Visit("local", OpenLocal);
        SelectedPlaylist = null;
        return LoadLocalAsync();
    }

    private Task LoadLocalAsync() => LoadViewAsync(_ =>
    {
        ViewIsLocal = true;
        ViewDescription = HasLocalMusic ? "" : LocalSummary;
        var tracks = _local.Tracks.ToList();
        return Task.FromResult((L.T("Your files"), L.T("On this PC"), tracks.Select(t => t.ImageUrl).FirstOrDefault(u => u != null), tracks));
    });
}
