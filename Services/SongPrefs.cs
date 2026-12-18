// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using Yesify.Models;

namespace Yesify.Services;

/// <summary>Everything that shapes the sound. Settings has one for all songs; a song can have one of its own.</summary>
public interface ISoundSettings
{
    double Speed { get; set; }
    double Semitones { get; set; }
    /// <summary>The pitch goes along with the speed, like a record.</summary>
    bool PitchFollows { get; set; }
    /// <summary>0 to 100: how much of a room is heard; and which one ("room", "hall", "space").</summary>
    double Reverb { get; set; }
    string Room { get; set; }
    bool Orbit { get; set; }
    double OrbitSeconds { get; set; }
    bool EqEnabled { get; set; }
    List<double> EqGains { get; set; }
}

/// <summary>A song's own sound.</summary>
public sealed class SongSound : ISoundSettings
{
    public double Speed { get; set; } = 1;
    public double Semitones { get; set; }
    public bool PitchFollows { get; set; }
    public double Reverb { get; set; }
    public string Room { get; set; } = "hall";
    public bool Orbit { get; set; }
    public double OrbitSeconds { get; set; } = 10;
    public bool EqEnabled { get; set; }
    public List<double> EqGains { get; set; } = [0, 0, 0, 0, 0];

    public static SongSound CopyOf(ISoundSettings s) => new()
    {
        Speed = s.Speed, Semitones = s.Semitones, PitchFollows = s.PitchFollows, Reverb = s.Reverb, Room = s.Room,
        Orbit = s.Orbit, OrbitSeconds = s.OrbitSeconds, EqEnabled = s.EqEnabled, EqGains = [.. s.EqGains],
    };
}

/// <summary>What was set for one song only.</summary>
public sealed class SongPref
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public SongSound? Sound { get; set; }
    /// <summary>How much later (or, below 0, earlier) its lyrics come, in milliseconds.</summary>
    public int LyricsShift { get; set; }
    /// <summary>Where its lyrics come from ("netease", "lrclib"...); null lets Yesify pick.</summary>
    public string? LyricsFrom { get; set; }
    /// <summary>The video picked for it by hand (a match that was wrong, see Import).</summary>
    public string? Video { get; set; }

    public bool IsEmpty => Sound == null && LyricsShift == 0 && LyricsFrom == null && Video == null;
}

/// <summary>What was set for single songs: their sound, their lyrics' timing and source. Kept by the song, wherever it plays from.</summary>
public sealed class SongPrefs
{
    private const string StoreFile = "songs.json";
    private readonly Dictionary<string, SongPref> _songs = Storage.Load<Dictionary<string, SongPref>>(StoreFile);
    private readonly object _gate = new();

    public SongPref? Of(Track? track)
    {
        if (track == null) return null;
        lock (_gate) return _songs.GetValueOrDefault(track.Key);
    }

    public void Change(Track track, Action<SongPref> change)
    {
        lock (_gate)
        {
            if (!_songs.TryGetValue(track.Key, out var pref)) _songs[track.Key] = pref = new SongPref { Title = track.Title, Artist = track.Artist };
            change(pref);
            if (pref.IsEmpty) _songs.Remove(track.Key);
            Save();
        }
    }

    /// <summary>How many songs have a sound of their own.</summary>
    public int OwnSounds { get { lock (_gate) return _songs.Values.Count(s => s.Sound != null); } }

    public void ForgetSounds()
    {
        lock (_gate)
        {
            foreach (var (key, pref) in _songs.ToList())
            {
                pref.Sound = null;
                if (pref.IsEmpty) _songs.Remove(key);
            }
            Save();
        }
    }

    private Timer? _save;

    // A slider being dragged changes these many times a second.
    private void Save()
    {
        _save ??= new Timer(_ => Flush());
        _save.Change(900, Timeout.Infinite);
    }

    public void Flush()
    {
        lock (_gate) Storage.SaveInBackground(StoreFile, System.Text.Json.JsonSerializer.SerializeToNode(_songs));
    }
}
