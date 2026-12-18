// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using Yesify.Models;

namespace Yesify.Services;

/// <summary>
/// Songs you downloaded: kept in a folder of their own (<see cref="Dir"/>) until you remove them, and played
/// from there without the internet. Apart from your own files (Music) and from the song cache, which comes
/// and goes by itself and has a size limit; these have none and don't count towards it.
/// </summary>
public sealed class OfflineMusic
{
    public static string Dir => StoragePlace.Offline;
    private const string IndexFile = "offline.json";

    public sealed class Entry
    {
        public required Track Track { get; init; }
        /// <summary>Its name in the folder. The same recording in two playlists is two entries, one file.</summary>
        public required string File { get; init; }
        public required string VideoId { get; init; }
        public long Size { get; init; }
    }

    public sealed class Index
    {
        public List<Entry> Songs { get; set; } = []; // newest last
        /// <summary>Removed while playing, so still there: deleted at the next start.</summary>
        public List<string> Leftovers { get; set; } = [];
    }

    private readonly object _gate = new();
    private readonly Index _index;
    private readonly Dictionary<string, Entry> _byKey = [];

    public OfflineMusic()
    {
        _index = Storage.Load<Index>(IndexFile);
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var part in Directory.EnumerateFiles(Dir, "*.part")) TryDelete(part);
            _index.Leftovers.RemoveAll(f => _index.Songs.Any(s => s.File == f) || TryDelete(Path.Combine(Dir, f)));
            // Deleted in Explorer: not downloaded any more.
            _index.Songs.RemoveAll(s => !File.Exists(Path.Combine(Dir, s.File)));
        }
        catch (Exception e) { Log.Warn("offline", $"couldn't look through the folder: {Log.Describe(e)}"); }
        finally { foreach (var s in _index.Songs) _byKey[s.Track.Key] = s; }
    }

    /// <summary>The downloaded songs, the latest first.</summary>
    public List<Track> Tracks { get { lock (_gate) return _index.Songs.Select(s => s.Track).Reverse().ToList(); } }

    public int Count { get { lock (_gate) return _index.Songs.Count; } }

    public long TotalBytes { get { lock (_gate) return _index.Songs.DistinctBy(s => s.File).Sum(s => s.Size); } }

    public bool Has(Track track) { lock (_gate) return _byKey.ContainsKey(track.Key); }

    /// <summary>The song's file, if it's downloaded (and still there).</summary>
    public string? Find(Track track)
    {
        Entry? entry;
        lock (_gate) if (!_byKey.TryGetValue(track.Key, out entry)) return null;
        track.YouTubeId ??= entry.VideoId;
        var path = Path.Combine(Dir, entry.File);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The file of a recording, whichever playlist's song it was downloaded for.</summary>
    public string? FindVideo(string videoId)
    {
        string? file;
        lock (_gate) file = _index.Songs.FirstOrDefault(s => s.VideoId == videoId)?.File;
        return file != null && File.Exists(Path.Combine(Dir, file)) ? Path.Combine(Dir, file) : null;
    }

    /// <summary>Puts a song in the folder: <paramref name="write"/> writes it to the path it's given.</summary>
    public void Add(Track track, string videoId, string extension, Action<string> write)
    {
        var path = FindVideo(videoId);
        if (path == null)
        {
            Directory.CreateDirectory(Dir);
            // "Artist - Title [id].m4a": readable in Explorer, and never the same for two songs.
            path = Path.Combine(Dir, $"{Safe($"{track.PrimaryArtist} - {track.Title}")} [{videoId}].{extension}");
            var part = path + ".part";
            try
            {
                write(part);
                File.Move(part, path, overwrite: true);
            }
            catch
            {
                TryDelete(part);
                throw;
            }
        }
        lock (_gate)
        {
            var entry = new Entry { Track = track, File = Path.GetFileName(path), VideoId = videoId, Size = new FileInfo(path).Length };
            _index.Songs.RemoveAll(s => s.Track.Key == track.Key);
            _index.Songs.Add(entry);
            _index.Leftovers.Remove(entry.File);
            _byKey[track.Key] = entry;
            Save();
        }
    }

    /// <summary>Removes downloads. One that's playing goes from the list now and from the disk at the next start.</summary>
    public void Remove(IEnumerable<Track> tracks)
    {
        lock (_gate)
        {
            var keys = tracks.Select(t => t.Key).ToHashSet();
            var gone = _index.Songs.Where(s => keys.Contains(s.Track.Key)).ToList();
            _index.Songs.RemoveAll(gone.Contains);
            foreach (var s in gone) _byKey.Remove(s.Track.Key);
            foreach (var file in gone.Select(s => s.File).Distinct().Where(f => _index.Songs.All(s => s.File != f)))
                if (!TryDelete(Path.Combine(Dir, file))) _index.Leftovers.Add(file);
            Save();
        }
    }

    private void Save()
    {
        try { Storage.Save(IndexFile, _index); }
        catch (Exception e) { Log.Error("offline", "couldn't save the list of downloads", e); }
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch { return false; } // playing
    }

    private static string Safe(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return s.Length > 100 ? s[..100].TrimEnd() : s;
    }
}
