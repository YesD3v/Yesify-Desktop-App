// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text.Json;
using Yesify.Models;

namespace Yesify.Services;

public sealed class Settings : ISoundSettings
{
    public double Volume { get; set; } = 0.8;
    public bool ShowLyrics { get; set; } = true;
    /// <summary>Playlists doubled up by older versions (see LibraryService.RemoveDoubles) were cleaned.</summary>
    public bool PlaylistsDeduped { get; set; }
    public bool ShowQueue { get; set; }
    public double RightPanelWidth { get; set; } = 340;
    // Most downloaded audio to keep, in MB (Settings → Storage).
    /// <summary>Settings → Sound: the equalizer, and which of YouTube's audio files to play.</summary>
    public bool EqEnabled { get; set; }
    public List<double> EqGains { get; set; } = [0, 0, 0, 0, 0];
    public string AudioQuality { get; set; } = "normal"; // high, normal, saver
    // Settings → Audio: speed (1 = as recorded), pitch in semitones, and 8D with the seconds one turn takes.
    public double Speed { get; set; } = 1;
    public double Semitones { get; set; }
    public bool PitchFollows { get; set; }
    public double Reverb { get; set; } // 0 to 100
    public string Room { get; set; } = "hall"; // room, hall, space
    public bool Orbit { get; set; }
    public double OrbitSeconds { get; set; } = 10;
    /// <summary>Equalizer curves you saved.</summary>
    public List<EqCurve> EqOwn { get; set; } = [];
    // Every song at the same loudness: quiet, normal or loud.
    public bool SameLoudness { get; set; }
    public string LoudnessLevel { get; set; } = "normal";
    // Where the music plays (null: wherever Windows does), and what happens when headphones are unplugged.
    public string? OutputDevice { get; set; }
    public string? OutputName { get; set; }
    public bool PauseOnUnplug { get; set; } = true;
    public bool PlayOnReplug { get; set; }
    // Settings → Lyrics, for the side panel and for cinema: size (%), room between lines (px), blur (%).
    public LyricsLook SideLyrics { get; set; } = new();
    public LyricsLook CinemaLyrics { get; set; } = new();
    /// <summary>Where lyrics are looked for first: "auto" (the best there are), "netease", "lrclib" or "youtube".</summary>
    public string LyricsFirst { get; set; } = "auto";
    public bool TranslateLyrics { get; set; }
    public string TranslateTo { get; set; } = "en";
    // Settings → Covers: switches that go together any way you like.
    public bool MixDots { get; set; } = true;
    public bool MixDynamic { get; set; }
    public bool MixNames { get; set; } = true;
    public bool MixOwn { get; set; } // MixImage instead of the mix's own picture
    public string? MixImage { get; set; }
    public bool GenreDots { get; set; } = true;
    public bool GenreIcons { get; set; } = true;
    public bool GenreNames { get; set; } = true;
    public bool GenreDynamic { get; set; }
    // The color theme in use ("dynamic", a ready-made one's id or your own's); null until it's first worked out.
    public string? ThemeId { get; set; }
    public List<ColorTheme> OwnThemes { get; set; } = [];
    public long CacheLimitMb { get; set; } = 0; // songs stream from memory; the cache is for replays and offline
    // Show what's playing on Discord (Rich Presence).
    public bool DiscordRpc { get; set; } = true;
    // What the Discord status shows. Without the song it's just "Listening to Yesify".
    public bool DiscordShowSong { get; set; } = true;
    public bool DiscordShowCover { get; set; } = true;
    public bool DiscordShowProgress { get; set; } = true;
    public bool DiscordShowAlbum { get; set; } = true;
    public bool DiscordWhilePaused { get; set; }
    public bool DiscordButtons { get; set; } = true; // "Play this song" and "Get Yesify"
    /// <summary>What the member list says you're listening to: "app" (Yesify), "song" or "artist".</summary>
    public string DiscordStatus { get; set; } = "app";
    public List<string> RecentSearches { get; set; } = [];
    // New albums and singles: whether to say so, and from whom ("followed", or "played": also who you play a lot).
    public bool NewMusic { get; set; } = true;
    public string NewMusicFrom { get; set; } = "followed";
    public bool TrayHintShown { get; set; }
    /// <summary>Download new versions without asking; and the one that was skipped (when it was published).</summary>
    public bool UpdatesAuto { get; set; }
    public string? SkippedUpdate { get; set; }
    public bool SidebarCollapsed { get; set; }
    // Miniplayer position and size, in device-independent pixels.
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public double MiniWidth { get; set; } = 320;
    public double MiniHeight { get; set; } = 320;
    // Settings → Miniplayer.
    public bool MiniOnTop { get; set; } = true;
    public double MiniOpacity { get; set; } = 100; // percent, while the pointer isn't on it
    public bool MiniLyrics { get; set; }
    public bool MiniQuiet { get; set; }            // its buttons only show under the pointer
    public bool MiniSnap { get; set; } = true;
    public bool MiniTaskbar { get; set; }
    public bool MiniAuto { get; set; }             // opens when Yesify is minimized
    public string MiniBack { get; set; } = "colors"; // colors, cover, plain
    public string MiniClicks { get; set; } = "never";
    public bool ImportCheck { get; set; } = true;
    public string HomeVisual { get; set; } = "circle"; // Home's visualizer: circle, bars, wave // after an import, its songs are looked up on YouTube // clicks pass through it: never, games (while something full screen is in front), always
    // Where the window was: left, top, width, height.
    public double[]? WindowPlace { get; set; }
    public bool WindowMaximized { get; set; }
    /// <summary>A double-click on a song: play, only, next or queue.</summary>
    public string DoubleClick { get; set; } = "play";
    /// <summary>Shortcuts that were changed, by what they do (see <see cref="Shortcuts"/>).</summary>
    public Dictionary<string, ShortcutSetting> Shortcuts { get; set; } = [];
    /// <summary>Only what's on this PC, whether or not there's internet.</summary>
    public bool OfflineMode { get; set; }
    // Playlists / albums the user pinned to the sidebar from pasted links.
    public List<PlaylistInfo> SavedCollections { get; set; } = [];
    // Library tiles pinned to the top, in pin order (LibraryItem.PinKey).
    public List<string> PinnedLibrary { get; set; } = [];
    public string LibraryOrder { get; set; } = "own";    // own (as you dragged them), az, added (newest first)
    public List<string> LibraryCustom { get; set; } = []; // your own order, by pin key
    public bool LibraryList { get; set; }                // a list instead of a grid
    // Background (Settings → Background): "album" (the cover, blurred and tinted) or "color" (custom gradient).
    public string BackdropMode { get; set; } = "album";
    public double BackdropTint { get; set; } = 50;       // 0–100: how strongly the cover's colors tint it
    public double BackdropBrightness { get; set; } = 50; // 0–100: 50 is the default darkening
    public string BackdropColor1 { get; set; } = "#3A2A8C";
    public string BackdropColor2 { get; set; } = "#0E0B22";
    public bool BackdropMotion { get; set; }
    public double BackdropMotionFps { get; set; } = 30;
    // Look (Settings → Appearance): "glass" (liquid glass) or "halftone"; halftone's accent color comes from
    // the playing cover ("cover") or is picked ("theme").
    public string Look { get; set; } = "glass";
    public string LookColorMode { get; set; } = "cover";
    /// <summary>What Yesify speaks: "en", "fr"... (see L.Languages), or "windows" for Windows' own language.</summary>
    public string Language { get; set; } = "windows";
    /// <summary>"dark", "light", or "windows" for whichever Windows uses.</summary>
    public string LightMode { get; set; } = "dark";
    public string LookColor { get; set; } = "#DFF5CB";
    // Settings → Recommendations: how Home, Explore, mixes and what plays after the queue are picked.
    public TasteSettings Taste { get; set; } = new();
    /// <summary>The list showing under "What's hot" in Explore (an id from <see cref="Charts.Lists"/>); null until one is picked.</summary>
    public string? HotList { get; set; }
    // Idle screen: seconds without using Yesify before it rests on the "Z z z" screen; 0 = never.
    public int IdleSeconds { get; set; } = 180;
    // What it shows: "clock", "cover" (the playing song) or "dots" (the visualizer).
    public string IdleStyle { get; set; } = "clock";
}

/// <summary>An equalizer curve of your own.</summary>
public sealed class EqCurve
{
    public string Name { get; set; } = "";
    public List<double> Gains { get; set; } = [];
}

/// <summary>How lyrics look in one place (the side panel, or cinema).</summary>
public sealed class LyricsLook
{
    public double Size { get; set; } = 100;
    public double Gap { get; set; } = 100;
    public double Blur { get; set; } = 100;
}

/// <summary>
/// A color theme: <see cref="Main"/> is Halftone's accent and the light of Liquid glass's background,
/// <see cref="Second"/> the color that background fades into.
/// </summary>
public sealed class ColorTheme
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Main { get; set; } = "#FFFFFF";
    public string Second { get; set; } = "#101014";
    public bool IsOwn { get; set; }
}

/// <summary>Small JSON files under %APPDATA%\Yesify, written atomically so a crash can't corrupt them.</summary>
public static class Storage
{
    // Tests point YESIFY_DATA_DIR at a scratch copy, so they never touch the real library or audio cache.
    private static readonly string? Override =
        Environment.GetEnvironmentVariable("YESIFY_DATA_DIR") is { Length: > 0 } dir ? dir : null;

    public static readonly string AppDataDir =
        Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Yesify");

    /// <summary>Things that can always be downloaded again (audio, cover images).</summary>
    public static readonly string LocalDir = Override != null
        ? Path.Combine(Override, "local")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yesify");

    private static readonly JsonSerializerOptions Options = new();

    /// <summary>
    /// Writes a file on a background thread, in the order asked. For the big files that are saved while
    /// music plays (session, listening history), so the window never waits on the disk. The value must not
    /// be changed afterwards by the caller: pass a snapshot.
    /// </summary>
    public static void SaveInBackground<T>(string name, T snapshot)
    {
        lock (WriteLock)
            _writes = _writes.ContinueWith(_ =>
            {
                try { Save(name, snapshot); } catch { /* best effort, like the callers' own try/catch */ }
            }, TaskScheduler.Default);
    }

    /// <summary>Waits for background saves to finish (on exit).</summary>
    public static void Flush()
    {
        Task pending;
        lock (WriteLock) pending = _writes;
        try { pending.Wait(TimeSpan.FromSeconds(5)); } catch { /* exiting anyway */ }
    }

    private static readonly object WriteLock = new();
    private static Task _writes = Task.CompletedTask;

    public static T Load<T>(string name) where T : new()
    {
        var path = Path.Combine(AppDataDir, name);
        try
        {
            if (File.Exists(path))
            {
                // Read and parsed bit by bit: some of these files are megabytes.
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
                return JsonSerializer.Deserialize<T>(file, Options) ?? new T();
            }
        }
        catch
        {
            // Keep the unreadable file around instead of silently overwriting it later.
            try { File.Copy(path, path + ".broken", overwrite: true); } catch { }
        }
        return new T();
    }

    public static void Save<T>(string name, T value)
    {
        Directory.CreateDirectory(AppDataDir);
        var path = Path.Combine(AppDataDir, name);
        var tmp = path + ".tmp";
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
            JsonSerializer.Serialize(file, value, Options);
        File.Move(tmp, path, overwrite: true);
    }
}
