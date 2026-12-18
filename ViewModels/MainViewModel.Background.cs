// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;

namespace Yesify.ViewModels;

/// <summary>
/// Liquid glass's background: the album cover (blurred, tinted with its colors) or a color theme's gradient;
/// how strong the tint is, how bright, and whether it slowly moves. MainWindow applies these to the backdrop
/// whenever one of the Backdrop* properties changes.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>"album" (the cover) or "color" (a color theme's two colors).</summary>
    public string BackdropMode => _settings.BackdropMode;

    public double BackdropTint
    {
        get => _settings.BackdropTint;
        set => SetBackdrop(Math.Round(Math.Clamp(value, 0, 100)), _settings.BackdropTint, v => _settings.BackdropTint = v);
    }

    public double BackdropBrightness
    {
        get => _settings.BackdropBrightness;
        set => SetBackdrop(Math.Round(Math.Clamp(value, 0, 100)), _settings.BackdropBrightness, v => _settings.BackdropBrightness = v);
    }

    public bool BackdropMotion
    {
        get => _settings.BackdropMotion;
        set => SetBackdrop(value, _settings.BackdropMotion, v => _settings.BackdropMotion = v);
    }

    public Color BackdropColorA => ParseColor(_settings.BackdropColor1) ?? Color.FromRgb(0x3A, 0x2A, 0x8C);
    public Color BackdropColorB => ParseColor(_settings.BackdropColor2) ?? Color.FromRgb(0x0E, 0x0B, 0x22);

    [RelayCommand]
    private void ResetBackdrop()
    {
        BackdropTint = 50;
        BackdropBrightness = 50;
        BackdropMotion = false;
        BackdropMotionFps = 30;
    }

    private void SetBackdrop<T>(T value, T current, Action<T> store, string? also = null)
    {
        if (EqualityComparer<T>.Default.Equals(value, current)) return;
        store(value);
        SaveSettingsSoon();
        OnPropertyChanged(nameof(BackdropTint));
        OnPropertyChanged(nameof(BackdropBrightness));
        OnPropertyChanged(nameof(BackdropMotion));
        OnPropertyChanged(nameof(BackdropMotionFps));
        if (also != null) OnPropertyChanged(also);
        BackdropSettingsChanged?.Invoke();
    }

    /// <summary>Raised when any background setting changes (MainWindow re-applies the backdrop).</summary>
    public event Action? BackdropSettingsChanged;

    private static Color? ParseColor(string? text)
    {
        text = text?.Trim() ?? "";
        if (!text.StartsWith('#')) text = "#" + text;
        if (text.Length != 7) return null;
        try { return (Color)ColorConverter.ConvertFromString(text); }
        catch { return null; }
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
