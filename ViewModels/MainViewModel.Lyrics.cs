// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// The playing song's lyrics: where they come from (and switching to another place's), and nudging them when
/// they run ahead or behind. Both are remembered with the song.
/// </summary>
public sealed partial class MainViewModel
{
    private TimeSpan _lyricsShift;
    private LyricsSet? _lyricsFound;

    // ---------------------------------------------------------------- timing

    private void TakeLyricsShift(Track track)
    {
        var shift = TimeSpan.FromMilliseconds(_songPrefs.Of(track)?.LyricsShift ?? 0);
        if (shift == _lyricsShift) return;
        _lyricsShift = shift;
        OnPropertyChanged(nameof(LyricsShiftText));
        OnPropertyChanged(nameof(IsLyricsShifted));
    }

    public bool IsLyricsShifted => _lyricsShift != TimeSpan.Zero;

    /// <summary>"+0.3 s": the lyrics come that much later than they were written for.</summary>
    public string LyricsShiftText => _lyricsShift == TimeSpan.Zero ? "0.0 s" : $"{_lyricsShift.TotalSeconds:+0.0;−0.0} s";

    /// <summary>Lyrics that can be nudged are showing.</summary>
    public bool CanShiftLyrics => Lyrics.Count > 0 && _lyricsFound != null && LyricsKind is "words" or "lines";

    [RelayCommand] private void LyricsSooner() => ShiftLyrics(_lyricsShift - TimeSpan.FromMilliseconds(100));
    [RelayCommand] private void LyricsLater() => ShiftLyrics(_lyricsShift + TimeSpan.FromMilliseconds(100));
    [RelayCommand] private void ResetLyricsShift() => ShiftLyrics(TimeSpan.Zero);

    private void ShiftLyrics(TimeSpan to)
    {
        if (_lyricsTrack is not { } track || !CanShiftLyrics) return;
        _lyricsShift = TimeSpan.FromMilliseconds(Math.Clamp(Math.Round(to.TotalMilliseconds / 100) * 100, -15000, 15000));
        _songPrefs.Change(track, p => p.LyricsShift = (int)_lyricsShift.TotalMilliseconds);
        OnPropertyChanged(nameof(LyricsShiftText));
        OnPropertyChanged(nameof(IsLyricsShifted));
        FollowLyrics();
        LyricsLookChanged?.Invoke(); // paused, nothing would move by itself
    }

    // ---------------------------------------------------------------- where they come from

    /// <summary>"words", "lines" or "plain"; null without lyrics.</summary>
    public string? LyricsKind { get; private set; }

    /// <summary>The name of the place the lyrics showing come from.</summary>
    [ObservableProperty] private string _lyricsSource = "";

    /// <summary>The playing song is one lyrics can be looked up for, so there's something to choose.</summary>
    [ObservableProperty] private bool _canPickLyrics;

    public string LyricsFirst => _settings.LyricsFirst;

    [RelayCommand]
    private void SetLyricsFirst(string? first)
    {
        if (first is not ("auto" or "netease" or "lrclib" or "youtube") || first == _settings.LyricsFirst) return;
        _settings.LyricsFirst = first;
        SaveSettings();
        OnPropertyChanged(nameof(LyricsFirst));
        ShowPickedLyrics();
    }

    /// <summary>Everything there is for a song. YouTube Music is asked as well when it's the one that's wanted.</summary>
    private async Task<LyricsSet> FindLyricsAsync(Track track, TimeSpan duration, CancellationToken ct)
    {
        var set = await _lyrics.GetAsync(track, duration, ct);
        if (set.AskedYouTube || (_songPrefs.Of(track)?.LyricsFrom ?? _settings.LyricsFirst) != "youtube") return set;
        try { return await _lyrics.AskYouTubeAsync(track, set, ct).WaitAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            Log.Info("lyrics", $"YouTube Music: {Log.Describe(e)}");
            return set;
        }
    }

    private LyricsOption? PickLyrics(Track track, LyricsSet set) =>
        set.Pick(_songPrefs.Of(track)?.LyricsFrom, _settings.LyricsFirst == "auto" ? null : _settings.LyricsFirst);

    private void ShowLyricsSource(LyricsSet set, LyricsOption? shown)
    {
        _lyricsFound = set;
        LyricsKind = shown?.Kind;
        LyricsSource = shown != null ? LyricsOption.NameOf(shown.From) : set.Options.Count > 0 ? L.T("Hidden") : L.T("None");
        CanPickLyrics = true;
        OnPropertyChanged(nameof(CanShiftLyrics));
    }

    private static string TimingName(string? kind) => kind switch { "words" => L.T("word by word"), "lines" => L.T("line by line"), _ => L.T("not timed") };

    /// <summary>The lyrics of this song to choose from, for a menu: what to pick, its name, and whether it's the one showing.</summary>
    public async Task<List<(string? From, string Name, bool On)>> LyricsChoicesAsync()
    {
        var list = new List<(string?, string, bool)>();
        if (_lyricsTrack is not { } track || _lyricsFound is not { } set) return list;
        if (!set.AskedYouTube)
            try { await _lyrics.AskYouTubeAsync(track, set, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (Exception e) { Log.Info("lyrics", $"YouTube Music: {Log.Describe(e)}"); }
        var picked = _songPrefs.Of(track)?.LyricsFrom;
        list.Add((null, L.T("Automatic"), picked == null));
        foreach (var o in set.Options)
            list.Add((o.From, $"{LyricsOption.NameOf(o.From)}, {TimingName(o.Kind)}", picked == o.From));
        list.Add(("none", L.T("No lyrics for this song"), picked == "none"));
        return list;
    }

    public void PickLyricsFrom(string? from)
    {
        if (_lyricsTrack is not { } track) return;
        _songPrefs.Change(track, p => p.LyricsFrom = from);
        ShowPickedLyrics();
    }

    private void ShowPickedLyrics()
    {
        if (_lyricsTrack is not { } track) return;
        _lyricsTrack = null; // shown afresh, rather than kept until something better comes
        _ = LoadLyricsAsync(track, _lyricsDuration);
    }
}
