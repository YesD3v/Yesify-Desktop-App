// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text.Json;
using Yesify.Models;

namespace Yesify.Services;

public sealed class Settings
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
    public long CacheLimitMb { get; set; } = 0; // songs stream from memory; the cache is for replays and offline
    // Show what's playing on Discord (Rich Presence).
    public bool DiscordRpc { get; set; } = true;
    // What the Discord status shows. Without the song it's just "Listening to Yesify".
    public bool DiscordShowSong { get; set; } = true;
    public bool DiscordShowCover { get; set; } = true;
    public bool DiscordShowProgress { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public bool SidebarCollapsed { get; set; }
    // Miniplayer position and size, in device-independent pixels.
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public double MiniWidth { get; set; } = 320;
    public double MiniHeight { get; set; } = 320;
    // Playlists / albums the user pinned to the sidebar from pasted links.
    public List<PlaylistInfo> SavedCollections { get; set; } = [];
    // Library tiles pinned to the top, in pin order (LibraryItem.PinKey).
    public List<string> PinnedLibrary { get; set; } = [];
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
    public string LookColor { get; set; } = "#DFF5CB";
    // Idle screen: seconds without using Yesify before it rests on the "Z z z" screen; 0 = never.
    public int IdleSeconds { get; set; } = 180;
    // What it shows: "clock", "cover" (the playing song) or "dots" (the visualizer).
    public string IdleStyle { get; set; } = "clock";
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
