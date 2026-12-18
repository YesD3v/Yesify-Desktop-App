// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text.Json;

namespace Yesify.Services;

/// <summary>
/// Where the big things are kept: downloads, your own files and the song cache. Usually with the rest of
/// Yesify's data; Settings, Storage can move them to another folder or drive.
/// <para>A move copies everything first, while Yesify goes on playing. Only once it's all there is the new place
/// written down, and Yesify starts again: then, before anything is loaded, the saved lists are pointed at the new
/// folder and the old copies go. So whatever happens on the way, the songs are in one place or the other.</para>
/// </summary>
public static class StoragePlace
{
    private const string PlaceFile = "place.json";
    private static readonly string[] Folders = ["Offline", "Music", "cache"];

    public sealed class Place
    {
        /// <summary>The folder they were moved to; null for the usual places.</summary>
        public string? Dir { get; set; }
        /// <summary>Where they were before a move that still has to be finished, in the order of <see cref="Folders"/>.</summary>
        public List<string>? From { get; set; }
    }

    private static readonly Place Now = Storage.Load<Place>(PlaceFile);

    /// <summary>The folder everything was moved to; null for the usual places.</summary>
    public static string? Dir => Now.Dir;

    /// <summary>The drive it was moved to isn't there now (unplugged).</summary>
    public static bool IsMissing => Now.Dir is { } dir && !Directory.Exists(dir);

    public static readonly string Offline = In(Now.Dir, 0);
    public static readonly string Music = In(Now.Dir, 1);
    // Songs can go on without their cache: with the drive unplugged, it's kept in its usual place.
    public static readonly string Cache = IsMissing ? In(null, 2) : In(Now.Dir, 2);

    private static string In(string? dir, int which) => dir != null ? Path.Combine(dir, Folders[which])
        : Path.Combine(which == 2 ? Storage.LocalDir : Storage.AppDataDir, Folders[which]);

    // ---------------------------------------------------------------- moving

    /// <summary>Why a folder can't be used; null when it can.</summary>
    public static string? Problem(string? dir)
    {
        try
        {
            if (dir != null)
            {
                var to = Path.GetFullPath(dir);
                foreach (var here in new[] { Offline, Music, Cache, Storage.AppDataDir, Storage.LocalDir })
                    if ((to + Path.DirectorySeparatorChar).StartsWith(Path.GetFullPath(here) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return L.T("That's inside Yesify's own folder");
                Directory.CreateDirectory(to);
                var test = Path.Combine(to, ".yesify");
                File.WriteAllText(test, "");
                File.Delete(test);
                var size = Size(Offline) + Size(Music) + Size(Cache);
                if (new DriveInfo(Path.GetPathRoot(to)!).AvailableFreeSpace < size + (200L << 20)) return L.F($"There isn't enough room: it needs {size / (double)(1L << 30):0.0} GB");
            }
            return null;
        }
        catch (UnauthorizedAccessException) { return L.T("Windows doesn't allow Yesify to write there"); }
        catch (Exception e)
        {
            Log.Warn("storage", $"can't use {dir}: {Log.Describe(e)}");
            return L.T("That folder can't be used");
        }
    }

    private static long Size(string dir)
    {
        try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch { return 0; }
    }

    /// <summary>Copies everything to its new place (null: the usual ones). Yesify has to start again afterwards.</summary>
    public static async Task CopyAsync(string? dir, IProgress<(long Done, long Total)> progress, CancellationToken ct)
    {
        var from = new[] { Offline, Music, Cache };
        var to = Enumerable.Range(0, 3).Select(i => In(dir, i)).ToArray();
        await Task.Run(async () =>
        {
            var files = new List<(FileInfo File, string To)>();
            for (var i = 0; i < 3; i++)
                if (Directory.Exists(from[i]))
                    foreach (var f in new DirectoryInfo(from[i]).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.Extension is not (".part" or ".tmp")))
                        files.Add((f, Path.Combine(to[i], Path.GetRelativePath(from[i], f.FullName))));
            var total = files.Sum(f => f.File.Length);
            long done = 0;
            var made = new List<string>();
            try
            {
                foreach (var d in to) Directory.CreateDirectory(d);
                foreach (var (file, target) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!File.Exists(target) || new FileInfo(target).Length != file.Length)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        made.Add(target);
                        await using var read = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        await using (var write = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
                            await read.CopyToAsync(write, 1 << 20, ct);
                        File.SetLastWriteTimeUtc(target, file.LastWriteTimeUtc);
                        if (new FileInfo(target).Length != file.Length) throw new IOException($"{file.Name} didn't copy whole");
                    }
                    progress.Report((done += file.Length, total));
                }
            }
            catch
            {
                foreach (var f in made) try { File.Delete(f); } catch { /* left behind */ }
                throw;
            }
            Storage.Save(PlaceFile, new Place { Dir = dir, From = [.. from] });
        }, ct);
    }

    /// <summary>
    /// At the next start, before anything is loaded: the lists that name your own files (playlists, liked songs,
    /// the last session...) are pointed at the new folder, and the old copies are deleted.
    /// </summary>
    public static void Finish()
    {
        if (Now.From is not { Count: 3 } from) return;
        try
        {
            string[] to = [Offline, Music, Cache];
            foreach (var file in Directory.EnumerateFiles(Storage.AppDataDir, "*.json"))
            {
                if (Path.GetFileName(file) == PlaceFile) continue;
                var text = File.ReadAllText(file);
                var now = text;
                for (var i = 0; i < 3; i++)
                {
                    now = now.Replace(Json(from[i]), Json(to[i]), StringComparison.OrdinalIgnoreCase);
                }
                // Songs are also known by "file:" and their path in small letters.
                if (now == text) continue;
                var tmp = file + ".tmp";
                File.WriteAllText(tmp, Small(now, to));
                File.Move(tmp, file, overwrite: true);
            }
            Storage.Save(PlaceFile, new Place { Dir = Now.Dir });
            Now.From = null;
            Log.Info("storage", $"moved to {Now.Dir ?? "the usual place"}");
            Task.Run(() => Clear(from, to));
        }
        catch (Exception e) { Log.Error("storage", "couldn't finish moving", e); }

        // As it's written inside a JSON file.
        static string Json(string path) => JsonSerializer.Serialize(path + Path.DirectorySeparatorChar)[1..^1];

        // The replacement above put the folder's own capitals into keys that are all small.
        static string Small(string text, string[] to)
        {
            foreach (var dir in to)
                text = text.Replace("file:" + Json(dir), "file:" + Json(dir.ToLowerInvariant()), StringComparison.Ordinal);
            return text;
        }
    }

    private static void Clear(IReadOnlyList<string> from, string[] to)
    {
        for (var i = 0; i < 3; i++)
            try
            {
                if (!Directory.Exists(from[i]) || Path.GetFullPath(from[i]).Equals(Path.GetFullPath(to[i]), StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var f in new DirectoryInfo(from[i]).EnumerateFiles("*", SearchOption.AllDirectories).ToList())
                {
                    var copy = Path.Combine(to[i], Path.GetRelativePath(from[i], f.FullName));
                    // Only what's safely in the new place (and leftovers of downloads).
                    if (f.Extension is ".part" or ".tmp" || File.Exists(copy) && new FileInfo(copy).Length == f.Length) f.Delete();
                }
                foreach (var d in Directory.EnumerateDirectories(from[i], "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(from[i]).ToList())
                    if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            }
            catch (Exception e) { Log.Warn("storage", $"couldn't clear {from[i]}: {Log.Describe(e)}"); }
    }
}
