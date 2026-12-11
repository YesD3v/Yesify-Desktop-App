// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;

namespace Yesify.ViewModels;

/// <summary>
/// Settings, Appearance: which look Yesify wears ("Liquid glass" or "Halftone") and where Halftone's accent
/// color comes from (the playing cover, or a color you pick). <see cref="LookController"/> applies them.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>"glass" or "halftone".</summary>
    public string Look
    {
        get => _settings.Look;
        set => SetLookValue(value is "halftone" ? "halftone" : "glass", _settings.Look, v => _settings.Look = v);
    }

    public bool IsHalftone => _settings.Look == "halftone";

    /// <summary>"cover" or "theme".</summary>
    public string LookColorMode
    {
        get => _settings.LookColorMode;
        set => SetLookValue(value is "theme" ? "theme" : "cover", _settings.LookColorMode, v => _settings.LookColorMode = v);
    }

    /// <summary>Halftone with a picked color: the color row shows in Settings.</summary>
    public bool ShowLookColors => IsHalftone && LookColorMode == "theme";

    /// <summary>Hex text (#RRGGBB). Anything that isn't a color yet (half typed) is simply not applied.</summary>
    public string LookColor
    {
        get => _settings.LookColor;
        set { if (ParseColor(value) is { } c) SetLookValue(Hex(c), _settings.LookColor, v => _settings.LookColor = v); }
    }

    public Color LookAccent
    {
        get => ParseColor(_settings.LookColor) ?? Color.FromRgb(0xDF, 0xF5, 0xCB);
        set => LookColor = Hex(value);
    }

    public IReadOnlyList<string> LookPresets { get; } =
    [
        "#DFF5CB", // mint
        "#FFDE59", // yellow
        "#FFB27A", // peach
        "#FF7A6B", // coral
        "#FFA3C4", // pink
        "#CDB8FF", // lavender
        "#9CCBFF", // sky
        "#8FEBDD", // aqua
        "#F2F2F0", // white
    ];

    [RelayCommand]
    private void SetLook(string? look) => Look = look ?? "glass";

    [RelayCommand]
    private void SetLookColorMode(string? mode) => LookColorMode = mode ?? "cover";

    [RelayCommand]
    private void SetLookPreset(string? color)
    {
        if (color != null) LookColor = color;
    }

    private void SetLookValue(string value, string current, Action<string> store)
    {
        if (value == current) return;
        store(value);
        SaveSettingsSoon();
        OnPropertyChanged(nameof(Look));
        OnPropertyChanged(nameof(IsHalftone));
        OnPropertyChanged(nameof(LookColorMode));
        OnPropertyChanged(nameof(ShowLookColors));
        OnPropertyChanged(nameof(LookColor));
        OnPropertyChanged(nameof(LookAccent));
        LookChanged?.Invoke();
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

    /// <summary>Saves the settings once they've stopped changing (dragging a color changes them many times a second).</summary>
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
        var songs = HomeSections.SelectMany(s => s.Items)
            .Where(i => i.Kind == Services.HomeItemKind.Mix && i.Id is { } id && (id == "discover" || id.StartsWith("daily-")))
            .SelectMany(i => i.Tracks ?? []).DistinctBy(t => t.Key).ToList();
        if (songs.Count == 0) songs = _liked.Tracks.ToList();
        if (songs.Count == 0)
        {
            StatusText = "Play or like a few songs first, and your mix fills up from them.";
            return;
        }
        var order = songs.ToArray();
        Random.Shared.Shuffle(order);
        foreach (var t in order) t.IsLiked = _liked.Contains(t);
        StartContext(order.ToList(), 0);
    }
}
