// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Security.Cryptography;
using System.Text;
using Yesify.Models;

namespace Yesify.Services;

/// <summary>
/// Your own music files. They live in an ordinary folder (<see cref="Dir"/>): drop songs or whole albums in
/// with Explorer, or add them from the app, which copies them there. The folder is watched, so what's dropped
/// in shows up by itself. Titles, artists, albums and covers come from the files' own tags.
/// </summary>
public sealed class LocalMusic : IDisposable
{
    public static string Dir => StoragePlace.Music;
    private static readonly string ArtDir = Path.Combine(Storage.LocalDir, "local-covers");
    private const string IndexFile = "local-music.json";

    /// <summary>What Windows decodes by itself.</summary>
    public static readonly string[] Types = [".mp3", ".m4a", ".aac", ".flac", ".wav", ".wma"];

    /// <summary>A file's tags as last read, so only new and changed files are opened.</summary>
    public sealed class Entry
    {
        public DateTime Changed { get; set; }
        public long Size { get; set; }
        public Track? Track { get; set; }
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private FileSystemWatcher? _watcher;
    private Timer? _settle;

    public IReadOnlyList<Track> Tracks { get; private set; } = [];

    /// <summary>Raised (on a worker thread) when the songs changed.</summary>
    public event Action? Changed;

    public static bool IsMusic(string path) => Types.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Reads the folder and starts watching it.</summary>
    public async Task StartAsync()
    {
        await ScanAsync();
        try
        {
            _watcher = new FileSystemWatcher(Dir) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
            _settle = new Timer(_ => _ = ScanAsync());
            // Copying an album in raises hundreds of these: look once it has been quiet for a moment.
            void Soon(object _, FileSystemEventArgs e) => _settle.Change(1200, Timeout.Infinite);
            _watcher.Created += Soon;
            _watcher.Deleted += Soon;
            _watcher.Changed += Soon;
            _watcher.Renamed += (s, e) => Soon(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Warn("local", $"can't watch the music folder: {Log.Describe(e)}"); }
    }

    public async Task ScanAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var changed = await Task.Run(Scan);
            if (changed) Changed?.Invoke();
        }
        catch (Exception e) { Log.Error("local", "couldn't read the music folder", e); }
        finally { _gate.Release(); }
    }

    private bool Scan()
    {
        Directory.CreateDirectory(Dir);
        var known = Storage.Load<Dictionary<string, Entry>>(IndexFile);
        var now = new Dictionary<string, Entry>();
        var fresh = false;
        foreach (var file in new DirectoryInfo(Dir).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => IsMusic(f.Name)))
        {
            if (known.TryGetValue(file.FullName, out var had) && had.Track != null && had.Size == file.Length && had.Changed == file.LastWriteTimeUtc)
            {
                now[file.FullName] = had;
                continue;
            }
            if (ReadTags(file.FullName) is not { } track) continue;
            now[file.FullName] = new Entry { Changed = file.LastWriteTimeUtc, Size = file.Length, Track = track };
            fresh = true;
        }
        fresh |= now.Count != known.Count;
        if (fresh) Storage.Save(IndexFile, now);
        var tracks = now.Values.Select(e => e.Track!).OrderBy(t => t.PrimaryArtist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.LocalPath, StringComparer.OrdinalIgnoreCase).ToList();
        var first = Tracks.Count == 0 && tracks.Count > 0;
        if (fresh || first) Tracks = tracks;
        return fresh || first;
    }

    private static Track? ReadTags(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            using var file = TagLib.File.Create(path);
            var tag = file.Tag;
            var (artist, title) = FromName(name);
            var art = tag.Pictures?.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? tag.Pictures?.FirstOrDefault();
            return new Track
            {
                Title = tag.Title is { Length: > 0 } t ? t : title,
                Artist = tag.Performers is { Length: > 0 } by ? string.Join(", ", by) : tag.FirstAlbumArtist ?? artist,
                Album = tag.Album ?? "",
                Duration = file.Properties?.Duration ?? TimeSpan.Zero,
                ImageUrl = art?.Data is { Count: > 0 } data ? SaveArt(data.Data) : FolderArt(path),
                LocalPath = path,
            };
        }
        catch (IOException) { return null; } // still being copied: the next look gets it
        catch (Exception e)
        {
            // No readable tags: the file name says enough.
            Log.Info("local", $"{Path.GetFileName(path)} has no readable tags: {Log.Describe(e)}");
            var (artist, title) = FromName(name);
            return new Track { Title = title, Artist = artist, LocalPath = path, ImageUrl = FolderArt(path) };
        }
    }

    /// <summary>"01 Artist - Song" → Artist, Song.</summary>
    private static (string Artist, string Title) FromName(string name)
    {
        var at = name.IndexOf(" - ", StringComparison.Ordinal);
        return at > 0 ? (name[..at].TrimStart("0123456789. ".ToCharArray()).Trim(), name[(at + 3)..].Trim()) : ("Unknown artist", name);
    }

    private static string? FolderArt(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        return new[] { "cover.jpg", "folder.jpg", "cover.png", "folder.png", "front.jpg" }.Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);
    }

    private static string? SaveArt(byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(ArtDir);
            var file = Path.Combine(ArtDir, Convert.ToHexString(SHA1.HashData(bytes)) + ".img"); // an album's songs share one
            if (!File.Exists(file)) File.WriteAllBytes(file, bytes);
            return file;
        }
        catch { return null; }
    }

    /// <summary>Copies files (and folders of them) into the music folder. Returns how many songs came in.</summary>
    public async Task<int> AddAsync(IEnumerable<string> paths, IProgress<(int Done, int Total)>? progress = null)
    {
        var added = await Task.Run(() =>
        {
            Directory.CreateDirectory(Dir);
            var files = new List<(string From, string To)>();
            foreach (var path in paths)
            {
                if (Directory.Exists(path))
                {
                    if (Path.GetFullPath(path).StartsWith(Dir, StringComparison.OrdinalIgnoreCase)) continue; // already here
                    var top = Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar)) ?? path;
                    foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(IsMusic))
                        files.Add((f, Path.Combine(Dir, Path.GetRelativePath(top, f))));
                }
                else if (File.Exists(path) && IsMusic(path)) files.Add((path, Path.Combine(Dir, Path.GetFileName(path))));
            }
            var done = 0;
            var copied = 0;
            foreach (var (from, to) in files)
            {
                if (!Path.GetFullPath(from).Equals(Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase))
                {
                    var target = Free(from, to);
                    if (target != null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(from, target);
                        copied++;
                    }
                }
                progress?.Report((++done, files.Count));
            }
            return copied;
        });
        await ScanAsync();
        return added;
    }

    /// <summary>A name that's not taken; null when the very same song is there already.</summary>
    private static string? Free(string from, string to)
    {
        for (var n = 2; File.Exists(to); n++)
        {
            if (new FileInfo(to).Length == new FileInfo(from).Length) return null;
            to = Path.Combine(Path.GetDirectoryName(to)!, $"{Path.GetFileNameWithoutExtension(from)} ({n}){Path.GetExtension(from)}");
        }
        return to;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _settle?.Dispose();
    }
}
