// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>A color theme's card in Settings, Appearance. The last card of the row is "+", which makes a new one.</summary>
public sealed partial class ThemeCard : ObservableObject
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    [ObservableProperty] private Color _main = Colors.White;
    [ObservableProperty] private Color _second = Color.FromRgb(0x14, 0x14, 0x18);
    [ObservableProperty] private bool _isSelected;
    public bool IsOwn { get; init; }
    public bool IsAdd { get; init; }
}

/// <summary>
/// Settings, Appearance: the look ("Liquid glass" or "Halftone") and its color theme. Dynamic follows the
/// cover of what's playing or open; the others keep their colors, in either look. <see cref="LookController"/>
/// and MainWindow put them on screen.
/// </summary>
public sealed partial class MainViewModel
{
    private const string DynamicTheme = "dynamic";

    private static readonly ColorTheme[] ReadyThemes =
    [
        new() { Id = "mint", Name = "Mint", Main = "#DFF5CB", Second = "#0A2410" },
        new() { Id = "lemon", Name = "Lemon", Main = "#FFDE59", Second = "#2B1C05" },
        new() { Id = "peach", Name = "Peach", Main = "#FFB27A", Second = "#2B1207" },
        new() { Id = "coral", Name = "Coral", Main = "#FF7A6B", Second = "#260A12" },
        new() { Id = "rose", Name = "Rose", Main = "#FFA3C4", Second = "#240A1E" },
        new() { Id = "lavender", Name = "Lavender", Main = "#CDB8FF", Second = "#0E0B22" },
        new() { Id = "sky", Name = "Sky", Main = "#9CCBFF", Second = "#07142B" },
        new() { Id = "aqua", Name = "Aqua", Main = "#8FEBDD", Second = "#04201B" },
        new() { Id = "snow", Name = "Snow", Main = "#F2F2F0", Second = "#141418" },
    ];

    /// <summary>"glass" or "halftone".</summary>
    public string Look => _settings.Look;

    public bool IsHalftone => _settings.Look == "halftone";

    /// <summary>"dark", "light" or "windows" (the same as Windows).</summary>
    public string LightMode => _settings.LightMode is "light" or "windows" ? _settings.LightMode : "dark";

    public bool IsLight => LightMode == "light" || LightMode == "windows" && Theme.WindowsIsLight();

    [RelayCommand]
    private void SetLightMode(string? mode)
    {
        if (mode is not ("dark" or "light" or "windows") || mode == _settings.LightMode) return;
        _settings.LightMode = mode;
        SaveSettingsSoon();
        OnLightChanged();
        LookChanged?.Invoke();
    }

    public void OnLightChanged()
    {
        OnPropertyChanged(nameof(LightMode));
        OnPropertyChanged(nameof(IsLight));
    }

    /// <summary>Where Halftone's accent comes from: "cover" or "theme".</summary>
    public string LookColorMode => _settings.LookColorMode;

    public Color LookAccent => ParseColor(_settings.LookColor) ?? Color.FromRgb(0xDF, 0xF5, 0xCB);

    [RelayCommand]
    private void SetLook(string? look)
    {
        var value = look == "halftone" ? "halftone" : "glass";
        if (value == _settings.Look) return;
        _settings.Look = value;
        SaveSettingsSoon();
        OnPropertyChanged(nameof(Look));
        OnPropertyChanged(nameof(IsHalftone));
        LookChanged?.Invoke();
    }

    // ---------------------------------------------------------------- color themes

    public ObservableCollection<ThemeCard> Themes { get; } = [];

    /// <summary>The colors the two looks' previews are painted in: the theme in use (Dynamic: the cover's).</summary>
    public Color PreviewMain => Themes.FirstOrDefault(t => t.IsSelected)?.Main ?? _coverMain;
    public Color PreviewSecond => Themes.FirstOrDefault(t => t.IsSelected)?.Second ?? _coverSecond;

    private Color _coverMain = Color.FromRgb(0xB9, 0xA8, 0xFF), _coverSecond = Color.FromRgb(0x16, 0x12, 0x2A);

    /// <summary>Called as covers change, so Dynamic's card (and the previews) always show what it looks like now.</summary>
    public void SetCoverColors(Color main, Color second)
    {
        (_coverMain, _coverSecond) = (main, second);
        if (Themes.FirstOrDefault(t => t.Id == DynamicTheme) is not { } card) return;
        (card.Main, card.Second) = (main, second);
        OnPropertyChanged(nameof(PreviewMain));
        OnPropertyChanged(nameof(PreviewSecond));
    }

    private void LoadThemes()
    {
        if (_settings.ThemeId == null)
        {
            // From a version with a separate color for each look: the one in use becomes the theme.
            var picked = IsHalftone ? _settings.LookColorMode == "theme" ? _settings.LookColor : null
                : _settings.BackdropMode == "color" ? _settings.BackdropColor1 : null;
            if (picked == null) _settings.ThemeId = DynamicTheme;
            else if (IsHalftone && ReadyThemes.FirstOrDefault(t => t.Main.Equals(picked, StringComparison.OrdinalIgnoreCase)) is { } same) _settings.ThemeId = same.Id;
            else
            {
                var mine = new ColorTheme { Id = Guid.NewGuid().ToString("N"), Name = L.T("My colors"), Main = picked, Second = IsHalftone ? "#101014" : _settings.BackdropColor2, IsOwn = true };
                _settings.OwnThemes.Add(mine);
                _settings.ThemeId = mine.Id;
            }
            PutTheme(_settings.ThemeId);
            SaveSettings();
        }
        FillThemes();
    }

    private ColorTheme? FindTheme(string? id) => ReadyThemes.Concat(_settings.OwnThemes).FirstOrDefault(t => t.Id == id);

    private void FillThemes()
    {
        Themes.Clear();
        Themes.Add(new ThemeCard { Id = DynamicTheme, Name = L.T("Dynamic"), Main = _coverMain, Second = _coverSecond });
        foreach (var t in ReadyThemes.Concat(_settings.OwnThemes))
            Themes.Add(new ThemeCard { Id = t.Id, Name = t.IsOwn ? t.Name : L.T(t.Name), IsOwn = t.IsOwn, Main = ParseColor(t.Main) ?? Colors.White, Second = ParseColor(t.Second) ?? Colors.Black });
        Themes.Add(new ThemeCard { Id = "add", Name = L.T("New theme"), IsAdd = true });
        var now = FindTheme(_settings.ThemeId) != null ? _settings.ThemeId : DynamicTheme;
        foreach (var card in Themes) card.IsSelected = card.Id == now;
        OnPropertyChanged(nameof(PreviewMain));
        OnPropertyChanged(nameof(PreviewSecond));
    }

    /// <summary>Writes a theme's colors to the settings both looks read.</summary>
    private void PutTheme(string? id)
    {
        if (FindTheme(id) is { } t)
        {
            _settings.LookColorMode = "theme";
            _settings.LookColor = t.Main;
            _settings.BackdropMode = "color";
            _settings.BackdropColor1 = Hex(GlassTop(ParseColor(t.Main) ?? Colors.White));
            _settings.BackdropColor2 = t.Second;
        }
        else
        {
            _settings.LookColorMode = "cover";
            _settings.BackdropMode = "album";
        }
    }

    /// <summary>A theme's main color as Liquid glass's background: deep enough for white text.</summary>
    public static Color GlassTop(Color main)
    {
        var (h, s, l) = CoverColors.ToHsl(main);
        return CoverColors.FromHsl(h, s < 0.2 ? s * 0.5 : Math.Clamp(s, 0.35, 0.72), Math.Min(l, 0.42));
    }

    /// <summary>A card was clicked: use that theme, or make a new one.</summary>
    [RelayCommand]
    private void PickTheme(ThemeCard? card)
    {
        if (card == null) return;
        if (card.IsAdd) BeginTheme(null);
        else UseTheme(card.Id);
    }

    private void UseTheme(string id)
    {
        _settings.ThemeId = id;
        PutTheme(id);
        foreach (var c in Themes) c.IsSelected = c.Id == id;
        SaveSettingsSoon();
        OnPropertyChanged(nameof(PreviewMain));
        OnPropertyChanged(nameof(PreviewSecond));
        OnPropertyChanged(nameof(BackdropMode));
        LookChanged?.Invoke();
        BackdropSettingsChanged?.Invoke();
    }

    // ---------------------------------------------------------------- your own themes

    [ObservableProperty] private bool _isEditingTheme;
    [ObservableProperty] private bool _isNewTheme;
    [ObservableProperty] private string _editThemeName = "";
    [ObservableProperty] private Color _editThemeMain;
    [ObservableProperty] private Color _editThemeSecond;
    private string? _editThemeId;

    [RelayCommand]
    private void EditTheme(ThemeCard? card) => BeginTheme(card);

    private void BeginTheme(ThemeCard? card)
    {
        _editThemeId = card?.Id;
        IsNewTheme = card == null;
        EditThemeName = card?.Name ?? "";
        EditThemeMain = card?.Main ?? PreviewMain;
        EditThemeSecond = card?.Second ?? PreviewSecond;
        IsEditingTheme = true;
    }

    [RelayCommand]
    private void CancelTheme() => IsEditingTheme = false;

    [RelayCommand]
    private void SaveTheme()
    {
        var name = EditThemeName.Trim();
        var theme = _settings.OwnThemes.FirstOrDefault(t => t.Id == _editThemeId);
        if (theme == null) _settings.OwnThemes.Add(theme = new ColorTheme { Id = Guid.NewGuid().ToString("N"), IsOwn = true });
        theme.Name = name.Length > 0 ? name : L.F($"Theme {_settings.OwnThemes.Count}");
        theme.Main = Hex(EditThemeMain);
        theme.Second = Hex(EditThemeSecond);
        IsEditingTheme = false;
        _settings.ThemeId = theme.Id;
        FillThemes();
        UseTheme(theme.Id);
    }

    [RelayCommand]
    private void DeleteTheme()
    {
        if (_settings.OwnThemes.RemoveAll(t => t.Id == _editThemeId) == 0) return;
        IsEditingTheme = false;
        if (_settings.ThemeId == _editThemeId) UseTheme(DynamicTheme);
        FillThemes();
        SaveSettingsSoon();
    }

    // ---------------------------------------------------------------- sleep screen

    /// <summary>What the sleep screen shows: "clock", "cover" or "dots".</summary>
    public string IdleStyle => _settings.IdleStyle is "cover" or "dots" ? _settings.IdleStyle : "clock";

    [RelayCommand]
    private void SetIdleStyle(string? style)
    {
        if (style == null || style == _settings.IdleStyle) return;
        _settings.IdleStyle = style;
        SaveSettings();
        OnPropertyChanged(nameof(IdleStyle));
    }

    private System.Windows.Threading.DispatcherTimer? _saveSoon;

    /// <summary>Saves the settings once they've stopped changing (dragging a slider changes them many times a second).</summary>
    private void SaveSettingsSoon()
    {
        if (_saveSoon == null)
        {
            _saveSoon = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveSoon.Tick += (_, _) =>
            {
                _saveSoon.Stop();
                SaveSettings();
            };
        }
        _saveSoon.Stop();
        _saveSoon.Start();
    }

    /// <summary>Raised when an Appearance setting changes.</summary>
    public event Action? LookChanged;

    /// <summary>The new colors are in place: what reads them through a converter reads them again.</summary>
    public void OnLookApplied()
    {
        OnPropertyChanged(nameof(Shuffle));
        OnPropertyChanged(nameof(Repeat));
    }

    /// <summary>Home's big Play: all your mixes together, shuffled.</summary>
    [RelayCommand]
    private void PlayMyMix()
    {
        var songs = _home.Sections.SelectMany(s => s.Items)
            .Where(i => i.Kind == Services.HomeItemKind.Mix && i.Id is { } id && (id == "discover" || id.StartsWith("daily-")))
            .SelectMany(i => i.Tracks ?? []).DistinctBy(t => t.Key).ToList();
        if (songs.Count == 0) songs = _liked.Tracks.ToList();
        if (songs.Count == 0)
        {
            Tell(L.T("Play or like a few songs first, and your mix fills up from them."));
            return;
        }
        var order = songs.ToArray();
        Random.Shared.Shuffle(order);
        foreach (var t in order) t.IsLiked = _liked.Contains(t);
        StartContext(order.ToList(), 0, picked: true);
    }
}
