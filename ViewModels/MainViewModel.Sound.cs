// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// Settings, Playback and Equalizer: speed, pitch, rooms and 8D, the same loudness for every song, which speakers
/// play, the equalizer (presets or five bands you drag, as on Android) and the music quality. Everything changes the
/// sound at once. A song can keep a sound of its own (<see cref="JustThisSong"/>): then these change that one.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly SongPrefs _songPrefs = new();
    private SongSound? _songSound;

    /// <summary>The sound the sliders show and change: the playing song's own, or everything's.</summary>
    private ISoundSettings Sound => (ISoundSettings?)_songSound ?? _settings;

    // ---------------------------------------------------------------- one song's own sound

    /// <summary>The playing song keeps its own speed, pitch, effects and equalizer.</summary>
    public bool JustThisSong
    {
        get => _songSound != null;
        set
        {
            if (value == (_songSound != null) || CurrentTrack is not { } track) return;
            var own = value ? SongSound.CopyOf(Sound) : null;
            _songPrefs.Change(track, p => p.Sound = own);
            _songSound = own;
            ShowSound();
        }
    }

    public bool CanHaveOwnSound => CurrentTrack != null;

    public string JustThisSongText => CurrentTrack is not { } t ? L.T("Play a song first")
        : JustThisSong ? L.F($"What you change here stays with “{t.Title}”")
        : L.F($"Give “{t.Title}” a speed, pitch, effects and equalizer of its own");

    /// <summary>The song changed: its own sound, if it has one, takes over.</summary>
    private void TakeSongSound(Track? track)
    {
        var own = _songPrefs.Of(track)?.Sound;
        var same = ReferenceEquals(own, _songSound);
        _songSound = own;
        if (!same) ShowSound();
        else
        {
            OnPropertyChanged(nameof(JustThisSongText));
            OnPropertyChanged(nameof(CanHaveOwnSound));
        }
    }

    /// <summary>Puts the sound in force and shows it.</summary>
    private void ShowSound()
    {
        ApplySound();
        foreach (var name in new[]
                 {
                     nameof(JustThisSong), nameof(JustThisSongText), nameof(CanHaveOwnSound), nameof(Speed), nameof(Semitones), nameof(PitchFollows), nameof(Reverb), nameof(Room), nameof(Orbit),
                     nameof(OrbitSeconds), nameof(SpeedText), nameof(SpeedDetail), nameof(SemitonesText), nameof(ReverbText), nameof(HasReverb), nameof(HasEffects), nameof(SoundStyle),
                     nameof(EqEnabled), nameof(EqGains), nameof(EqPreset), nameof(EqDetail), nameof(CanSaveEq), nameof(IsOwnEq),
                 })
            OnPropertyChanged(name);
    }

    private void SaveSound()
    {
        if (_songSound != null && CurrentTrack is { } track) _songPrefs.Change(track, p => p.Sound = _songSound);
        else SaveSettingsSoon();
    }

    // ---------------------------------------------------------------- equalizer

    /// <summary>The curves that come with Yesify, then your own ("a|b|c", for the chips).</summary>
    public string EqOptions => string.Join('|', Equalizer.Presets.Select(p => p.Name).Concat(_settings.EqOwn.Select(p => p.Name)));

    public bool EqEnabled
    {
        get => Sound.EqEnabled;
        set
        {
            if (Sound.EqEnabled == value) return;
            Sound.EqEnabled = value;
            EqChanged();
        }
    }

    /// <summary>The five bands' gains in dB (60 Hz, 230 Hz, 910 Hz, 3.6 kHz, 14 kHz). Moving one turns the equalizer on.</summary>
    public double[] EqGains
    {
        get
        {
            var g = new double[5];
            for (var i = 0; i < 5 && i < Sound.EqGains.Count; i++) g[i] = Sound.EqGains[i];
            return g;
        }
        set
        {
            Sound.EqGains = value.Select(v => Math.Round(Math.Clamp(v, -Equalizer.MaxDb, Equalizer.MaxDb) * 2) / 2).ToList();
            Sound.EqEnabled = true;
            EqChanged();
        }
    }

    /// <summary>The curve the bands make; null when it has no name.</summary>
    public string? EqPreset
    {
        get
        {
            var now = EqGains;
            return _settings.EqOwn.FirstOrDefault(p => Equalizer.Same(p.Gains, now))?.Name ?? Equalizer.Presets.FirstOrDefault(p => Equalizer.Same(p.Gains, now)).Name;
        }
    }

    public string EqDetail => EqEnabled ? L.F($"{L.T(EqPreset ?? "Your own")}: drag a band up or down, double-click it to set it back to 0") : L.T("Off: songs sound as they were made");

    [RelayCommand]
    private void SetEqPreset(string? name)
    {
        if (_settings.EqOwn.FirstOrDefault(p => p.Name == name) is { } own) EqGains = [.. own.Gains];
        else if (Equalizer.Presets.FirstOrDefault(p => p.Name == name).Gains is { } gains) EqGains = gains;
        IsNamingEq = false;
    }

    [RelayCommand]
    private void ResetEq()
    {
        Sound.EqGains = [0, 0, 0, 0, 0];
        Sound.EqEnabled = false;
        EqChanged();
    }

    private void EqChanged()
    {
        Equalizer.Set(Sound.EqEnabled, EqGains);
        foreach (var name in new[] { nameof(EqEnabled), nameof(EqGains), nameof(EqPreset), nameof(EqDetail), nameof(CanSaveEq), nameof(IsOwnEq) }) OnPropertyChanged(name);
        SaveSound();
    }

    // Curves of your own.

    /// <summary>The bands make a curve that has no name yet.</summary>
    public bool CanSaveEq => EqEnabled && EqPreset == null;
    public bool IsOwnEq => EqEnabled && EqPreset is { } name && _settings.EqOwn.Any(p => p.Name == name);

    [ObservableProperty] private bool _isNamingEq;
    [ObservableProperty] private string _eqName = "";

    [RelayCommand]
    private void NameEq()
    {
        EqName = "";
        IsNamingEq = true;
    }

    [RelayCommand] private void CancelNameEq() => IsNamingEq = false;

    [RelayCommand]
    private void SaveEq()
    {
        var name = new string(EqName.Where(c => c is not ('|' or '=')).ToArray()).Trim();
        if (name.Length == 0) return;
        if (Equalizer.Presets.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name += " 2";
        _settings.EqOwn.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _settings.EqOwn.Add(new EqCurve { Name = name, Gains = [.. EqGains] });
        IsNamingEq = false;
        EqCurvesChanged();
        Tell(L.F($"Saved “{name}”"));
    }

    [RelayCommand]
    private void DeleteEq()
    {
        if (EqPreset is not { } name || _settings.EqOwn.RemoveAll(p => p.Name == name) == 0) return;
        EqCurvesChanged();
    }

    private void EqCurvesChanged()
    {
        SaveSettings();
        foreach (var name in new[] { nameof(EqOptions), nameof(EqPreset), nameof(EqDetail), nameof(CanSaveEq), nameof(IsOwnEq) }) OnPropertyChanged(name);
    }

    // ---------------------------------------------------------------- quality

    /// <summary>"high", "normal" or "saver".</summary>
    public string Quality => _settings.AudioQuality is "high" or "saver" ? _settings.AudioQuality : "normal";

    public string QualityDetail => Quality switch
    {
        "high" when !YouTubeService.OpusDecoder.Value => L.T("This PC's Windows can't play Opus, so songs play at Normal quality"),
        "high" => L.T("Opus, about 150 kbps: the best YouTube gives. Songs kept on disk stay as they were downloaded."),
        "saver" => L.T("Opus, about 50 kbps: a third of the data. Songs kept on disk stay as they were downloaded."),
        _ => L.T("AAC, 128 kbps. Songs kept on disk stay as they were downloaded."),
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

    // ---------------------------------------------------------------- speed, pitch, rooms, 8D

    /// <summary>1 is as recorded.</summary>
    public double Speed
    {
        get => Sound.Speed;
        set => SetEffect(Math.Round(Math.Clamp(value, AudioEffects.MinSpeed, AudioEffects.MaxSpeed), 2), Sound.Speed, v => Sound.Speed = v);
    }

    public double Semitones
    {
        get => Sound.Semitones;
        set => SetEffect(Math.Round(Math.Clamp(value, -AudioEffects.MaxSemitones, AudioEffects.MaxSemitones)), Sound.Semitones, v => Sound.Semitones = v);
    }

    /// <summary>Slower is deeper too, and faster higher: like a record.</summary>
    public bool PitchFollows { get => Sound.PitchFollows; set => SetEffect(value, Sound.PitchFollows, v => Sound.PitchFollows = v); }

    /// <summary>0 to 100.</summary>
    public double Reverb { get => Sound.Reverb; set => SetEffect(Math.Round(Math.Clamp(value, 0, 100)), Sound.Reverb, v => Sound.Reverb = v); }

    public string Room => Sound.Room;

    [RelayCommand]
    private void SetRoom(string? room)
    {
        if (room is "room" or "hall" or "space") SetEffect(room, Sound.Room, v => Sound.Room = v);
    }

    public bool Orbit { get => Sound.Orbit; set => SetEffect(value, Sound.Orbit, v => Sound.Orbit = v); }

    public double OrbitSeconds { get => Sound.OrbitSeconds; set => SetEffect(Math.Round(Math.Clamp(value, 3, 30)), Sound.OrbitSeconds, v => Sound.OrbitSeconds = v); }

    public string SpeedText => $"{Speed:0.##}×";
    public string SpeedDetail => PitchFollows ? L.T("The pitch goes along with it") : L.T("The pitch stays as it is");
    public string SemitonesText => Semitones == 0 ? "0" : $"{Semitones:+0;-0}";
    public string ReverbText => Reverb == 0 ? L.T("Off") : $"{Reverb:0}%";
    public bool HasReverb => Reverb > 0;
    public bool HasEffects => Speed != 1 || Semitones != 0 || Orbit || Reverb > 0 || PitchFollows;

    /// <summary>Speed, pitch and room together, under one name; null when they're something else.</summary>
    public string? SoundStyle => Semitones != 0 ? null : (Speed, PitchFollows, Reverb) switch
    {
        (1, _, 0) => "normal",
        (0.85, true, 0) => "slowed",
        (0.85, true, 40) => "slowedreverb",
        (1.25, true, 0) => "nightcore",
        _ => null,
    };

    [RelayCommand]
    private void SetSoundStyle(string? style)
    {
        (double Speed, bool Follows, double Reverb) to = style switch
        {
            "slowed" => (0.85, true, 0),
            "slowedreverb" => (0.85, true, 40),
            "nightcore" => (1.25, true, 0),
            _ => (1, false, 0),
        };
        (Sound.Speed, Sound.PitchFollows, Sound.Reverb, Sound.Semitones) = (to.Speed, to.Follows, to.Reverb, 0);
        if (style == "slowedreverb") Sound.Room = "hall";
        EffectsChanged();
    }

    [RelayCommand]
    private void ResetEffects()
    {
        (Sound.Speed, Sound.Semitones, Sound.PitchFollows, Sound.Reverb, Sound.Room, Sound.Orbit, Sound.OrbitSeconds) = (1, 0, false, 0, "hall", false, 10);
        EffectsChanged();
    }

    private void SetEffect<T>(T value, T current, Action<T> store)
    {
        if (EqualityComparer<T>.Default.Equals(value, current)) return;
        store(value);
        EffectsChanged();
    }

    private void EffectsChanged()
    {
        ApplyEffects();
        foreach (var name in new[]
                 {
                     nameof(Speed), nameof(Semitones), nameof(PitchFollows), nameof(Reverb), nameof(Room), nameof(Orbit), nameof(OrbitSeconds),
                     nameof(SpeedText), nameof(SpeedDetail), nameof(SemitonesText), nameof(ReverbText), nameof(HasReverb), nameof(HasEffects), nameof(SoundStyle),
                 })
            OnPropertyChanged(name);
        SaveSound();
    }

    private void ApplyEffects()
    {
        AudioEffects.Speed = Sound.Speed;
        AudioEffects.Semitones = Sound.Semitones;
        AudioEffects.PitchFollows = Sound.PitchFollows;
        AudioEffects.Room = Sound.Room;
        AudioEffects.Reverb = Sound.Reverb / 100;
        AudioEffects.Orbit = Sound.Orbit;
        AudioEffects.TurnSeconds = Sound.OrbitSeconds;
    }

    private void ApplySound()
    {
        ApplyEffects();
        Equalizer.Set(Sound.EqEnabled, EqGains);
        AudioEffects.Level = _settings.SameLoudness;
        AudioEffects.LevelTarget = LevelTargets.GetValueOrDefault(LoudnessLevel, -14);
        _youtube.Quality = Quality switch { "high" => AudioQuality.High, "saver" => AudioQuality.DataSaver, _ => AudioQuality.Normal };
    }

    // ---------------------------------------------------------------- the same loudness

    private static readonly Dictionary<string, double> LevelTargets = new() { ["quiet"] = -18, ["normal"] = -14, ["loud"] = -11 };

    /// <summary>Every song at the same loudness.</summary>
    public bool SameLoudness
    {
        get => _settings.SameLoudness;
        set
        {
            if (_settings.SameLoudness == value) return;
            _settings.SameLoudness = value;
            ApplySound();
            SaveSettings();
            OnPropertyChanged();
            if (value && CurrentTrack is { } track && _playing is { } source) _ = KnowLoudnessAsync(track, source);
        }
    }

    /// <summary>"quiet", "normal" or "loud".</summary>
    public string LoudnessLevel => LevelTargets.ContainsKey(_settings.LoudnessLevel) ? _settings.LoudnessLevel : "normal";

    [RelayCommand]
    private void SetLoudnessLevel(string? level)
    {
        if (level == null || !LevelTargets.ContainsKey(level)) return;
        _settings.LoudnessLevel = level;
        ApplySound();
        SaveSettings();
        OnPropertyChanged(nameof(LoudnessLevel));
    }

    private AudioSource? _playing; // what the playing song is read from
    private CancellationTokenSource? _measureCts;

    /// <summary>A song whose loudness nobody knows is measured while it plays, then eased to where it belongs.</summary>
    private async Task KnowLoudnessAsync(Track track, AudioSource source)
    {
        _measureCts?.Cancel();
        if (!SameLoudness || _player.Lufs != null || Loudness.KeyOf(track) is not { } key) return;
        var cts = _measureCts = new CancellationTokenSource();
        var lufs = Loudness.Of(key) ?? await Loudness.MeasureAsync(source, cts.Token);
        if (lufs is not { } found) return;
        Loudness.Learn(key, found);
        if (!cts.IsCancellationRequested && ReferenceEquals(track, CurrentTrack)) _player.Lufs = found;
    }

    // ---------------------------------------------------------------- speakers and headphones

    private string? _pausedWithout; // the headphones that were unplugged, pausing the music

    private void StartOutputs()
    {
        _player.Device = _settings.OutputDevice;
        _player.WaitWhenLost = () => _settings.PauseOnUnplug && _lostNow;
        _player.WaitingForOutput += PausedWithoutOutput;
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        AudioOutputs.Changed += () => ui.BeginInvoke(() => { OnPropertyChanged(nameof(OutputName)); OnPropertyChanged(nameof(OutputDetail)); });
        AudioOutputs.Lost += (output, used) =>
        {
            var ours = _settings.OutputDevice == output.Id || used && (_settings.OutputDevice == null || AudioOutputs.All.All(o => o.Id != _settings.OutputDevice));
            if (!ours || !AudioOutputs.IsPersonal(output)) return;
            _lostNow = true; // (the player may find out by itself before this gets its turn)
            ui.BeginInvoke(() => OnOutputLost(output));
        };
        AudioOutputs.Back += id => ui.BeginInvoke(() => _ = OnOutputBackAsync(id));
        // Once the start is over, unless the list is needed to play where it should.
        _ = Task.Delay(_settings.OutputDevice != null ? 0 : 2000).ContinueWith(_ => AudioOutputs.Start());
    }

    private volatile bool _lostNow;

    private void OnOutputLost(AudioOutput output)
    {
        Log.Info("audio", $"\"{output.Name}\" went away");
        if (_settings.PauseOnUnplug)
        {
            _pausedWithout = output.Id;
            if (_player.IsPlaying)
            {
                _player.Pause();
                PausedWithoutOutput();
            }
        }
        Task.Delay(1500).ContinueWith(_ => _lostNow = false);
    }

    private void PausedWithoutOutput()
    {
        IsPlaying = false;
        Note(L.T("Paused: your headphones were unplugged"));
    }

    private async Task OnOutputBackAsync(string id)
    {
        await Task.Delay(700); // until Windows has it ready, and has made up its mind about the default
        if (_pausedWithout == id && _settings.PlayOnReplug && !_player.IsPlaying && _player.HasTrack)
        {
            _pausedWithout = null;
            _player.MoveOutput();
            if (_player.Resume()) IsPlaying = true;
        }
        else if (id == _settings.OutputDevice) _player.MoveOutput(); // the one picked in Settings is back
    }

    /// <summary>What's playing the music: the output picked, or the one Windows uses.</summary>
    public string OutputName => AudioOutputs.All.FirstOrDefault(o => o.Id == _settings.OutputDevice)?.Name ?? L.T("Same as Windows");

    public string OutputDetail
    {
        get
        {
            var windows = AudioOutputs.All.FirstOrDefault(o => o.IsDefault)?.Name;
            if (_settings.OutputDevice == null) return windows == null ? L.T("Goes wherever Windows plays its sound") : L.F($"Now {windows}");
            return AudioOutputs.All.Any(o => o.Id == _settings.OutputDevice) ? L.T("Only Yesify plays here, whatever Windows uses")
                : L.F($"{_settings.OutputName} isn't connected, so it's the same as Windows for now");
        }
    }

    /// <param name="output">Null follows Windows.</param>
    public void SetOutput(AudioOutput? output)
    {
        _settings.OutputDevice = output?.Id;
        _settings.OutputName = output?.Name;
        SaveSettings();
        _player.Device = output?.Id;
        OnPropertyChanged(nameof(OutputName));
        OnPropertyChanged(nameof(OutputDetail));
    }

    public bool IsOutput(AudioOutput? output) => output?.Id == _settings.OutputDevice;

    public bool PauseOnUnplug { get => _settings.PauseOnUnplug; set => Set(_settings.PauseOnUnplug, value, v => _settings.PauseOnUnplug = v); }
    public bool PlayOnReplug { get => _settings.PlayOnReplug; set => Set(_settings.PlayOnReplug, value, v => _settings.PlayOnReplug = v); }

    /// <summary>A plain setting: kept, saved, shown.</summary>
    private void Set<T>(T was, T now, Action<T> store, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(was, now)) return;
        store(now);
        SaveSettingsSoon();
        OnPropertyChanged(name);
    }
}
