// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>One shortcut in Settings.</summary>
public sealed partial class ShortcutRow : ObservableObject
{
    public required ShortcutAction Action { get; init; }
    public string Title => L.T(Action.Name);
    public string Glyph => Action.Glyph;

    /// <summary>The keys, or what to do while new ones are waited for.</summary>
    [ObservableProperty] private string _keysText = "";
    [ObservableProperty] private bool _isRecording;
    /// <summary>It works while another app is in front.</summary>
    [ObservableProperty] private bool _everywhere;
    [ObservableProperty] private bool _isChanged;
    /// <summary>Why it doesn't work (everywhere); null when it does.</summary>
    [ObservableProperty] private string? _problem;

    internal Chord? Chord { get; set; }
}

/// <summary>
/// Keyboard shortcuts: each can be given other keys, and made to work everywhere. The window asks
/// <see cref="RunShortcut"/> about every key pressed in it; those that work everywhere are registered with
/// Windows by App.
/// </summary>
public sealed partial class MainViewModel
{
    private List<ShortcutRow>? _shortcuts;

    private List<ShortcutRow> Shortcut => _shortcuts ??= Shortcuts.All.Select(a =>
    {
        var row = new ShortcutRow { Action = a };
        ShowShortcut(row);
        return row;
    }).ToList();

    public IReadOnlyList<ShortcutRow> PlayingShortcuts => Shortcut.Where(s => s.Action.IsPlaying).ToList();
    public IReadOnlyList<ShortcutRow> OtherShortcuts => Shortcut.Where(s => !s.Action.IsPlaying).ToList();

    private void ShowShortcut(ShortcutRow row)
    {
        var own = _settings.Shortcuts.GetValueOrDefault(row.Action.Id);
        row.Chord = Chord.Parse(own?.Keys ?? row.Action.Keys);
        row.IsRecording = false;
        row.KeysText = row.Chord?.Text ?? L.T("None");
        row.Everywhere = own?.Everywhere == true;
        row.IsChanged = own != null;
    }

    // ---------------------------------------------------------------- changing them

    private ShortcutRow? _recording;

    /// <summary>New keys are waited for: every key pressed is one of them.</summary>
    public bool IsRecordingShortcut => _recording != null;

    [RelayCommand]
    private void RecordShortcut(ShortcutRow? row)
    {
        var again = row == _recording;
        StopRecording();
        if (row == null || again) return;
        _recording = row;
        row.IsRecording = true;
        row.KeysText = L.T("Press keys…");
    }

    public void StopRecording()
    {
        if (_recording is not { } row) return;
        _recording = null;
        ShowShortcut(row);
    }

    /// <summary>Keys were pressed while recording. Esc leaves them as they were, Backspace takes them away.</summary>
    public void TakeKeys(Key key, ModifierKeys modifiers)
    {
        if (_recording is not { } row || Chord.IsModifier(key)) return;
        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            StopRecording();
            return;
        }
        var none = key is Key.Back or Key.Delete && modifiers == ModifierKeys.None;
        Chord? chord = none ? null : new Chord(modifiers, key);
        _recording = null;
        // Those keys did something else: that goes without from now on.
        if (chord is { } c && Shortcut.FirstOrDefault(s => s != row && s.Chord == c) is { } other)
        {
            SetShortcut(other, null, other.Everywhere);
            Note(L.F($"{c.Text} was “{other.Title}”, which has no keys now"));
        }
        SetShortcut(row, chord, row.Everywhere && chord?.FitsEverywhere == true);
        ShortcutsChanged();
    }

    private void SetShortcut(ShortcutRow row, Chord? chord, bool everywhere)
    {
        var keys = chord?.ToString() ?? "";
        if (keys == row.Action.Keys && !everywhere) _settings.Shortcuts.Remove(row.Action.Id);
        else _settings.Shortcuts[row.Action.Id] = new ShortcutSetting { Keys = keys, Everywhere = everywhere };
        row.Problem = null;
        ShowShortcut(row);
    }

    [RelayCommand]
    private void ToggleEverywhere(ShortcutRow? row)
    {
        if (row == null) return;
        StopRecording();
        if (!row.Everywhere && row.Chord == null)
        {
            row.Problem = L.T("Give it keys first");
            return;
        }
        if (!row.Everywhere && row.Chord is { FitsEverywhere: false })
        {
            row.Problem = L.T("Add Ctrl or Alt to use it everywhere, or you couldn't type that key any more");
            return;
        }
        SetShortcut(row, row.Chord, !row.Everywhere);
        ShortcutsChanged();
    }

    [RelayCommand]
    private void ResetShortcut(ShortcutRow? row)
    {
        if (row == null) return;
        StopRecording();
        var keys = Chord.Parse(row.Action.Keys);
        if (keys != null && Shortcut.FirstOrDefault(s => s != row && s.Chord == keys) is { } other) SetShortcut(other, null, false);
        SetShortcut(row, keys, false);
        ShortcutsChanged();
    }

    [RelayCommand]
    private void ResetShortcuts()
    {
        StopRecording();
        _settings.Shortcuts.Clear();
        foreach (var row in Shortcut)
        {
            row.Problem = null;
            ShowShortcut(row);
        }
        ShortcutsChanged();
    }

    private void ShortcutsChanged()
    {
        SaveSettings();
        HotkeysChanged?.Invoke();
    }

    // ---------------------------------------------------------------- those that work everywhere

    /// <summary>Raised when App has to register them afresh.</summary>
    public event Action? HotkeysChanged;

    public IReadOnlyList<(string Id, Chord Keys)> EverywhereShortcuts =>
        Shortcut.Where(s => s is { Everywhere: true, Chord: not null }).Select(s => (s.Action.Id, s.Chord!.Value)).ToList();

    /// <summary>Windows wouldn't give these keys: another app has them.</summary>
    public void ShortcutTaken(string id, bool taken)
    {
        if (Shortcut.FirstOrDefault(s => s.Action.Id == id) is { } row) row.Problem = taken ? L.T("Another app uses these keys already") : null;
    }

    // ---------------------------------------------------------------- using them

    /// <summary>Raised for what only a window can do: "fullscreen", "show".</summary>
    public event Action<string>? WindowAction;

    /// <summary>Keys were pressed in one of Yesify's windows. True if they did something.</summary>
    /// <param name="typing">A text box has the cursor.</param>
    public bool RunShortcut(Chord keys, bool typing)
    {
        if (typing && keys.IsForTyping) return false;
        var row = Shortcut.FirstOrDefault(s => s.Chord == keys);
        // Ctrl+F opens search too, unless it was given to something else.
        if (row == null && keys == new Chord(ModifierKeys.Control, Key.F)) row = Shortcut.First(s => s.Action.Id == "search");
        if (row == null) return false;
        RunAction(row.Action.Id);
        return true;
    }

    public void RunAction(string id)
    {
        switch (id)
        {
            case "play": TogglePlay(); break;
            case "next": _ = NextAsync(); break;
            case "previous": _ = PreviousAsync(); break;
            case "forward": SeekBy(10); break;
            case "back": SeekBy(-10); break;
            case "louder": Volume = Math.Min(1, Math.Round(Volume + 0.05, 2)); break;
            case "quieter": Volume = Math.Max(0, Math.Round(Volume - 0.05, 2)); break;
            case "mute": ToggleMute(); break;
            case "like": ToggleLike(CurrentTrack); break;
            case "shuffle": ToggleShuffle(); break;
            case "repeat": CycleRepeat(); break;
            case "search": if (!IsCinema) IsSearchOpen = !IsSearchOpen; break;
            case "lyrics": if (!NoLyrics || ShowLyrics) ToggleLyrics(); break;
            case "queue": ToggleQueue(); break;
            case "cinema": ToggleCinema(); break;
            case "fullscreen": if (IsCinema) WindowAction?.Invoke(id); break;
            case "mini": OpenMiniPlayer(); break;
            case "settings":
                if (IsCinema) break;
                if (IsSettingsOpen) CloseSettings();
                else OpenSettings(null);
                break;
            case "show": WindowAction?.Invoke(id); break;
            case "offline": OfflineMode = !OfflineMode; break;
            case "sooner": LyricsSooner(); break;
            case "later": LyricsLater(); break;
            case "stats": ShowStats = !ShowStats; break;
        }
    }

    /// <summary>Jumps within the song.</summary>
    private void SeekBy(double seconds)
    {
        if (CurrentTrack == null) return;
        SeekTo(Math.Clamp(PlaybackPosition.TotalSeconds + seconds, 0, Math.Max(0, DurationSeconds - 1)));
    }
}
