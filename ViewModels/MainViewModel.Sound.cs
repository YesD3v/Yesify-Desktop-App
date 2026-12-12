// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.Input;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// Settings, Sound: the equalizer (presets or five bands you drag, as on Android) and the music quality
/// (which of YouTube's audio files plays). Both change the sound at once.
/// </summary>
public sealed partial class MainViewModel
{
    public IReadOnlyList<string> EqPresets { get; } = Equalizer.Presets.Select(p => p.Name).ToList();

    public bool EqEnabled
    {
        get => _settings.EqEnabled;
        set
        {
            if (_settings.EqEnabled == value) return;
            _settings.EqEnabled = value;
            SoundChanged();
        }
    }

    /// <summary>The five bands' gains in dB (60 Hz, 230 Hz, 910 Hz, 3.6 kHz, 14 kHz). Moving one turns the equalizer on.</summary>
    public double[] EqGains
    {
        get
        {
            var g = new double[5];
            for (var i = 0; i < 5 && i < _settings.EqGains.Count; i++) g[i] = _settings.EqGains[i];
            return g;
        }
        set
        {
            _settings.EqGains = value.Select(v => Math.Round(Math.Clamp(v, -Equalizer.MaxDb, Equalizer.MaxDb) * 2) / 2).ToList();
            _settings.EqEnabled = true;
            SoundChanged();
        }
    }

    /// <summary>The preset the bands match, or "Custom".</summary>
    public string EqPreset => Equalizer.PresetOf(EqGains);

    public string EqDetail => EqEnabled ? $"{EqPreset}: drag a band up or down, double-click it to set it back to 0" : "Off: songs sound as they were made";

    [RelayCommand]
    private void SetEqPreset(string? name)
    {
        if (Equalizer.Presets.FirstOrDefault(p => p.Name == name).Gains is { } gains) EqGains = gains;
    }

    [RelayCommand]
    private void ResetEq()
    {
        _settings.EqGains = [0, 0, 0, 0, 0];
        _settings.EqEnabled = false;
        SoundChanged();
    }

    private void SoundChanged()
    {
        Equalizer.Set(_settings.EqEnabled, EqGains);
        OnPropertyChanged(nameof(EqEnabled));
        OnPropertyChanged(nameof(EqGains));
        OnPropertyChanged(nameof(EqPreset));
        OnPropertyChanged(nameof(EqDetail));
        SaveSettingsSoon();
    }

    // ---------------------------------------------------------------- quality

    /// <summary>"high", "normal" or "saver".</summary>
    public string Quality => _settings.AudioQuality is "high" or "saver" ? _settings.AudioQuality : "normal";

    public string QualityDetail => Quality switch
    {
        "high" when !YouTubeService.OpusDecoder.Value => "This PC's Windows can't play Opus, so songs play at Normal quality",
        "high" => "Opus, about 150 kbps: the best YouTube gives. Songs kept on disk stay as they were downloaded.",
        "saver" => "Opus, about 50 kbps: a third of the data. Songs kept on disk stay as they were downloaded.",
        _ => "AAC, 128 kbps. Songs kept on disk stay as they were downloaded.",
    };

    [RelayCommand]
    private void SetQuality(string? quality)
    {
        if (quality is not ("high" or "normal" or "saver") || quality == _settings.AudioQuality) return;
        _settings.AudioQuality = quality;
        ApplySound();
        OnPropertyChanged(nameof(Quality));
        OnPropertyChanged(nameof(QualityDetail));
        SaveSettings();
    }

    private void ApplySound()
    {
        Equalizer.Set(_settings.EqEnabled, EqGains);
        _youtube.Quality = Quality switch { "high" => AudioQuality.High, "saver" => AudioQuality.DataSaver, _ => AudioQuality.Normal };
    }
}
