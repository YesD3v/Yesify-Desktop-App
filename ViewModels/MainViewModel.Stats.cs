// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>Stats for nerds: what the playing song is made of and what's being done to it. Shown by StatsPanel.</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private bool _showStats;

    [RelayCommand] private void ToggleStats() => ShowStats = !ShowStats;

    /// <summary>The lines of the panel, read afresh every time.</summary>
    public IReadOnlyList<(string Name, string Value)> Stats()
    {
        var list = new List<(string, string)>();
        if (CurrentTrack is not { } track) return [(L.T("Song"), L.T("Nothing is playing"))];

        list.Add((L.T("Song"), track.IsLocal ? Path.GetFileName(track.LocalPath!) : $"YouTube {track.YouTubeId ?? L.T("(not looked up yet)")}" + (track.SpotifyId != null ? $", Spotify {track.SpotifyId}" : "")));
        if (_playing is { } source && _player.HasTrack)
        {
            var seconds = Math.Max(1, _player.Duration.TotalSeconds);
            string from, kind;
            long size;
            if (source.Buffer is { } song)
            {
                size = song.Length;
                kind = song.Extension;
                from = song.IsComplete ? L.T("YouTube, all of it in memory") : L.F($"YouTube, {song.Available * 100.0 / song.Length:0}% here") + (song.Speed > 0 ? $", {song.Speed / (1 << 20):0.0} MB/s" : "");
            }
            else
            {
                var path = source.Path!;
                kind = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
                try { size = new FileInfo(path).Length; } catch { size = 0; }
                from = track.IsLocal ? L.T("Your own file") : path.StartsWith(OfflineMusic.Dir, StringComparison.OrdinalIgnoreCase) ? L.T("Downloaded") : L.T("The song cache");
            }
            list.Add((L.T("Plays from"), from));
            var codec = kind switch { "webm" => "Opus", "m4a" or "aac" or "mp4" => "AAC", "mp3" => "MP3", "flac" => "FLAC", "wav" => "PCM", _ => kind.ToUpperInvariant() };
            var inside = _player.Inside;
            list.Add((L.T("Format"), $"{codec}, {size * 8 / seconds / 1000:0} kbps" + (inside is { } i ? $", {i.Rate / 1000.0:0.#} kHz, {(i.Channels == 1 ? L.T("mono") : L.T("stereo"))}" : "")));
            list.Add((L.T("Size"), size >= 1 << 20 ? L.F($"{size / (double)(1 << 20):0.0} MB") : L.F($"{size / 1024.0:0} KB")));
            var lufs = _player.Lufs;
            list.Add((L.T("Loudness"), (lufs is { } l ? $"{l:0.0} LUFS" : L.T("not known")) + (inside is { } x && x.LevelDb != 0 ? ", " + (x.LevelDb > 0 ? L.F($"turned up {x.LevelDb:0.0} dB") : L.F($"turned down {-x.LevelDb:0.0} dB")) : "")));
            list.Add((L.T("Sound"), SoundWords()));
            if (inside is { } y)
            {
                list.Add((L.T("Limiter"), y.LimitDb < -0.05 ? L.F($"holding back {-y.LimitDb:0.0} dB") : AudioEffects.MayPeak ? L.T("ready") : L.T("not needed")));
                list.Add((L.T("Buffer"), L.F($"{y.AheadMs:0} ms ahead of your ears")));
            }
            list.Add((L.T("Plays on"), AudioOutputs.All.FirstOrDefault(o => o.Id == _settings.OutputDevice)?.Name ?? AudioOutputs.All.FirstOrDefault(o => o.IsDefault)?.Name ?? L.T("whatever Windows uses")));
            list.Add((L.T("Position"), $"{_player.Position:m\\:ss\\.ff} / {_player.Duration:m\\:ss\\.ff}"));
        }
        list.Add((L.T("Lyrics"), Lyrics.Count == 0 ? L.T("none") : $"{LyricsSource}, {TimingName(LyricsKind)}" + (IsLyricsShifted ? $", {LyricsShiftText}" : "")));
        if (PeekNext() is { } next) list.Add((L.T("Next"), $"{next.Title} ({(_youtube.IsHere(next) ? L.T("on this PC") : _youtube.IsInMemory(next) ? L.T("in memory") : L.T("to be fetched"))})"));
        list.Add(("Yesify", $"{Updater.Version}, {L.F($"{Environment.WorkingSet / (1 << 20):N0} MB in use, {GC.GetTotalMemory(false) / (1 << 20):N0} MB of it its own")}"));
        return list;
    }

    private string SoundWords()
    {
        var words = new List<string>();
        if (Speed != 1) words.Add(SpeedText);
        if (PitchFollows && Speed != 1) words.Add(L.T("pitch follows"));
        if (Semitones != 0) words.Add(L.F($"{SemitonesText} semitones"));
        if (EqEnabled) words.Add(L.F($"equalizer ({L.T(EqPreset ?? "your own")})"));
        if (HasReverb) words.Add(L.F($"reverb {Reverb:0}%"));
        if (Orbit) words.Add("8D");
        return words.Count == 0 ? L.T("as it was made") : string.Join(", ", words) + (JustThisSong ? ", " + L.T("just this song") : "");
    }
}
