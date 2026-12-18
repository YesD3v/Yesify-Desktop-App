// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Yesify.Services;

/// <summary>How the running copy was made, which decides how it is updated.</summary>
public enum UpdateKind
{
    /// <summary>The single-file Yesify.exe from GitHub Releases: download the new exe and swap it in.</summary>
    Release,
    /// <summary>Built from a git clone: pull, rebuild, swap the build output.</summary>
    SourceGit,
    /// <summary>Built from source without git (a downloaded zip): fetch the latest source, rebuild, swap.</summary>
    SourceZip,
}

public sealed record UpdateInfo(
    UpdateKind Kind,
    string Title,               // "Yesify 2026.11.27"
    string Tagline,             // "New look, Cinema & a smarter Library"
    DateTimeOffset PublishedAt, // when the exe was uploaded / the newest commit
    long SizeBytes,             // the exe (releases only)
    string Notes,               // Markdown: the release notes, or one "- " line per commit
    string? DownloadUrl,
    string? Sha256,             // lower-case hex, from GitHub's asset digest
    int CommitCount,            // or, for releases, how many versions newer than this copy there are
    string? Branch,
    DateTime LocalTime);        // when this copy was downloaded / built

public sealed record UpdateProgress(string Stage, double? Fraction, string Detail, bool CanCancel);

/// <summary>
/// Yesify's updater. At launch and every few hours it asks GitHub whether there's something newer than the running copy:
/// <list type="bullet">
/// <item>The released exe: the latest release's <c>Yesify.exe</c> counts as newer when it was uploaded after
/// this exe was downloaded (its file time), unless it is in fact the very same file (same SHA-256).</item>
/// <item>Built from a git clone: the commit it was built from (stamped in at build time) is compared with
/// the default branch on GitHub.</item>
/// <item>Built from source without git: commits on the default branch newer than the newest source file.</item>
/// </list>
/// Getting one (<see cref="PrepareAsync"/>) leaves the running copy alone: the download goes to the app's own
/// folder, carries on from what's there after a pause, a lost connection or a restart, and is checked. It goes in
/// (<see cref="PutIn"/>) when Yesify closes, or else the next time it starts: Windows lets a running exe or dll be
/// renamed (not deleted), so the old files step aside as <c>*.yesify-old</c> and are cleared away by the new copy.
/// </summary>
public static class Updater
{
    public const string Repo = "YesD3v/Yesify-Desktop-App";
    public const string RepoUrl = "https://github.com/" + Repo;
    private const string Api = "https://api.github.com/repos/" + Repo;
    private const string ExeName = "Yesify.exe";
    private const string OldSuffix = ".yesify-old";

    private static readonly HttpClient Http = CreateHttp();

    /// <summary>
    /// `--simulate-update`: offers the latest release even when this copy is newer, and goes through the whole
    /// install (real download and checksum) except the swap: it restarts the same exe. For seeing the updater.
    /// </summary>
    public static bool Simulate { get; set; }

    private static HttpClient CreateHttp()
    {
        var http = Net.Compressed(0); // no time limit: each call brings its own cancellation
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Yesify-Updater");
        return http;
    }

    // ---------------------------------------------------------------- the running copy

    /// <summary>The day this copy was made: "2026.12.17", with a number after it when there were more that day.</summary>
    public static string Version => typeof(Updater).Assembly.GetName().Version is { } v ? v.ToString(v.Revision > 0 ? 4 : 3) : "";

    /// <summary>The git commit this copy was built from, when it was built in a clone.</summary>
    public static string? BuildCommit => Metadata("YesifyCommit");

    /// <summary>The project folder a source build came from (not stamped into released exes).</summary>
    private static string? ProjectDir => Metadata("YesifyProjectDir");

    /// <summary>A published single-file exe (the release) rather than a build output folder.</summary>
    public static bool IsSingleFile => string.IsNullOrEmpty(typeof(Updater).Assembly.Location);

    private static string? Metadata(string key) =>
        typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value?.Trim() is { Length: > 0 } v ? v : null;

    private static string? SourceDir() =>
        ProjectDir is { } dir && File.Exists(Path.Combine(dir, "Yesify.csproj")) ? dir : null;

    // ---------------------------------------------------------------- checking

    /// <summary>Asks GitHub for something newer than the running copy. Null when it's up to date (or can't tell).</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct)
    {
        if (IsSingleFile || Simulate) return await CheckReleaseAsync(ct);
        if (SourceDir() is not { } dir) return null; // a build copied away from its source: nothing to rebuild
        return BuildCommit is { } commit ? await CheckGitAsync(commit, ct) : await CheckZipAsync(dir, ct);
    }

    private static async Task<UpdateInfo?> CheckReleaseAsync(CancellationToken ct)
    {
        if (Environment.ProcessPath is not { } exe || !File.Exists(exe)) return null;
        using var doc = await GetJsonAsync($"{Api}/releases?per_page=20", ct);
        if (doc == null) return null;
        var local = File.GetLastWriteTimeUtc(exe);
        string? mine = null; // this exe's checksum, once it's needed
        var newer = new List<(JsonElement Release, JsonElement Asset)>(); // newest first
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (Bool(release, "draft") || Bool(release, "prerelease")) continue;
            var asset = release.GetProperty("assets").EnumerateArray()
                .FirstOrDefault(a => string.Equals(Str(a, "name"), ExeName, StringComparison.OrdinalIgnoreCase));
            if (asset.ValueKind != JsonValueKind.Object || Str(asset, "browser_download_url") == null) continue;
            if (!Simulate)
            {
                // Uploaded before this exe was downloaded (or made here): nothing newer from here on.
                if (asset.GetProperty("updated_at").GetDateTimeOffset().UtcDateTime <= local) break;
                // Newer on paper, but maybe the very same file (downloaded again, or the build that was uploaded).
                if (Digest(asset) is { } sha ? sha == (mine ??= await Task.Run(() => HashFile(exe), ct)) : new FileInfo(exe).Length == Size(asset)) break;
            }
            newer.Add((release, asset));
            if (Simulate) break;
        }
        if (newer.Count == 0) return null;

        static (string Title, string Tagline) Named(JsonElement r) => SplitName(Str(r, "name") ?? Str(r, "tag_name") ?? "Yesify");
        static string Notes(JsonElement r) => CleanReleaseNotes(Str(r, "body") ?? "");
        var (title, tagline) = Named(newer[0].Release);
        // Several versions behind: what's new in each of them.
        var notes = newer.Count == 1 ? Notes(newer[0].Release)
            : string.Join("\n", newer.Select(n => Named(n.Release) is var (t, line) ? $"## {t}{(line.Length > 0 ? ": " + line : "")}\n{Notes(n.Release)}" : ""));
        var newest = newer[0].Asset;
        return new UpdateInfo(UpdateKind.Release, title, tagline, newest.GetProperty("updated_at").GetDateTimeOffset(), Size(newest), notes,
            Str(newest, "browser_download_url"), Digest(newest), newer.Count, null, local);
    }

    private static long Size(JsonElement asset) => asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;

    private static string? Digest(JsonElement asset) =>
        Str(asset, "digest") is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? d[7..].ToLowerInvariant() : null;

    private static async Task<UpdateInfo?> CheckGitAsync(string commit, CancellationToken ct)
    {
        var branch = await DefaultBranchAsync(ct);
        // A commit GitHub has never seen (local work, a fork) can't be compared: leave that copy alone.
        using var doc = await GetJsonAsync($"{Api}/compare/{commit}...{branch}", ct);
        if (doc == null) return null;
        var cmp = doc.RootElement;
        if (Str(cmp, "status") != "ahead" || !cmp.TryGetProperty("ahead_by", out var a) || a.GetInt32() <= 0) return null;

        var commits = cmp.GetProperty("commits").EnumerateArray().Reverse().ToList(); // newest first
        if (commits.Count == 0) return null;
        var newest = commits[0];
        var count = a.GetInt32();
        return new UpdateInfo(UpdateKind.SourceGit, $"Yesify @ {Str(newest, "sha")![..7]}",
            $"{count} new commit{(count == 1 ? "" : "s")} on {branch}", CommitDate(newest), 0, CommitNotes(commits),
            null, null, count, branch, LocalBuildTime());
    }

    private static async Task<UpdateInfo?> CheckZipAsync(string dir, CancellationToken ct)
    {
        // The newest of the build and its sources: edits made since are newer than anything on GitHub.
        var local = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => IsSourceFile(dir, f))
            .Select(File.GetLastWriteTimeUtc)
            .Append(LocalBuildTime())
            .Max();
        var branch = await DefaultBranchAsync(ct);
        var since = local.AddSeconds(1).ToString("yyyy-MM-ddTHH:mm:ssZ");
        using var doc = await GetJsonAsync($"{Api}/commits?sha={Uri.EscapeDataString(branch)}&since={since}&per_page=50", ct);
        if (doc == null) return null;
        var commits = doc.RootElement.EnumerateArray().ToList(); // newest first
        if (commits.Count == 0) return null;
        // Newer commits, but maybe with the very same files (edits made here, then committed and pushed).
        if (await SameSourceAsync(dir, Str(commits[0], "sha")!, ct)) return null;
        var count = commits.Count;
        return new UpdateInfo(UpdateKind.SourceZip, $"Yesify @ {Str(commits[0], "sha")![..7]}",
            $"{count}{(count == 50 ? "+" : "")} new commit{(count == 1 ? "" : "s")} on {branch}", CommitDate(commits[0]), 0,
            CommitNotes(commits), null, null, count, branch, local);
    }

    /// <summary>
    /// Whether every file of a commit on GitHub is already here, byte for byte (git's blob hash, with Windows
    /// line endings counted as the same file).
    /// </summary>
    private static async Task<bool> SameSourceAsync(string dir, string commit, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"{Api}/git/trees/{commit}?recursive=1", ct);
        if (doc == null || Bool(doc.RootElement, "truncated")) return false;
        var blobs = doc.RootElement.GetProperty("tree").EnumerateArray()
            .Where(e => Str(e, "type") == "blob")
            .Select(e => (Path: Str(e, "path")!, Sha: Str(e, "sha")!))
            .ToList();
        return await Task.Run(() => blobs.All(b =>
        {
            var file = Path.Combine(dir, b.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file)) return false;
            var bytes = File.ReadAllBytes(file);
            if (BlobSha(bytes) == b.Sha) return true;
            var lf = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(bytes).Replace("\r\n", "\n"));
            return lf.Length != bytes.Length && BlobSha(lf) == b.Sha;
        }), ct);
    }

    private static string BlobSha(byte[] content)
    {
        var header = Encoding.ASCII.GetBytes($"blob {content.Length}\0");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        sha.AppendData(header);
        sha.AppendData(content);
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private static DateTime LocalBuildTime() => File.GetLastWriteTimeUtc(typeof(Updater).Assembly.Location);

    private static async Task<string> DefaultBranchAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync(Api, ct);
        return doc != null && Str(doc.RootElement, "default_branch") is { } b ? b : "main";
    }

    // ---------------------------------------------------------------- what's here of one

    /// <param name="File">All of it, checked and waiting to go in; null while only part of it is here.</param>
    public sealed record KeptUpdate(UpdateInfo Update, string? File, bool Paused);

    private static readonly string Dir = Path.Combine(Storage.LocalDir, "update");
    private static readonly string PartFile = Path.Combine(Dir, ExeName + ".part");
    private static readonly string KeptFile = Path.Combine(Dir, "update.json");
    private static readonly string DoneFile = Path.Combine(Dir, "updated.json");
    private static string? _staging; // a finished build from source

    /// <summary>What's on this PC of an update, also from before Yesify was last closed.</summary>
    public static KeptUpdate? Kept { get; private set; } = Read<KeptUpdate>(KeptFile);

    /// <summary>It can go in place of the running copy.</summary>
    public static bool IsReady => _staging != null || Kept?.File is { } f && File.Exists(f);

    /// <summary>Something more urgent needs the connection (a song that's loading): the download waits for it.</summary>
    public static Func<bool>? GiveWay { get; set; }

    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch { return null; }
    }

    private static void Keep(KeptUpdate? kept)
    {
        Kept = kept;
        try
        {
            if (kept == null) { File.Delete(KeptFile); return; }
            Directory.CreateDirectory(Dir);
            File.WriteAllText(KeptFile, JsonSerializer.Serialize(kept));
        }
        catch (Exception e) { Log.Warn("update", "couldn't keep track of the update: " + e.Message); }
    }

    /// <summary>For the next start: a paused download doesn't go on by itself.</summary>
    public static void SetPaused(bool paused)
    {
        if (Kept is { File: null } k && k.Paused != paused) Keep(k with { Paused = paused });
    }

    /// <summary>How much of it is here, 0..1.</summary>
    public static double? PartThere(UpdateInfo update) => update.SizeBytes > 0 ? Math.Min(1, (double)LengthOf(PartFile) / update.SizeBytes) : null;

    /// <summary>Throws away what there is of an update.</summary>
    public static void Discard()
    {
        if (Kept?.File is { } f) TryDelete(f);
        TryDelete(PartFile);
        Keep(null);
    }

    // ---------------------------------------------------------------- getting it

    /// <summary>
    /// Gets an update onto this PC, checked and ready to go in; the running copy isn't touched. Cancelling is how it's
    /// paused: called again, it carries on from what's there. Throws with a readable message when it can't be done.
    /// </summary>
    public static async Task PrepareAsync(UpdateInfo update, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        if (update.Kind != UpdateKind.Release) { await BuildSourceAsync(update, progress, ct); return; }
        if (Kept is not { } kept || kept.Update.PublishedAt != update.PublishedAt || kept.Update.Sha256 != update.Sha256) Discard();
        else if (IsReady) return;

        var exe = Path.GetFullPath(Environment.ProcessPath ?? throw new IOException(L.T("Couldn't find Yesify.exe.")));
        if (!Simulate) CheckRoom(Path.GetDirectoryName(exe)!, update.SizeBytes);
        Keep(new(update, null, false));
        Directory.CreateDirectory(Dir);
        await DownloadAsync(update.DownloadUrl!, PartFile, update.SizeBytes, progress, ct);

        progress.Report(new("Checking", 1, "Comparing it with GitHub's checksum", false));
        if (update.Sha256 != null && await Task.Run(() => HashFile(PartFile), ct) != update.Sha256)
        {
            Discard();
            throw new IOException(L.T("The download didn't match GitHub's checksum, so it was thrown away."));
        }
        // On the same drive as Yesify.exe, so that putting it in is only a rename.
        var ready = string.Equals(Path.GetPathRoot(exe), Path.GetPathRoot(Path.GetFullPath(Dir)), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Dir, ExeName) : exe + ".update";
        await Task.Run(() => File.Move(PartFile, ready, overwrite: true), CancellationToken.None);
        Keep(new(update, ready, false));
    }

    /// <summary>Better to say so now than after the whole download.</summary>
    private static void CheckRoom(string dir, long size)
    {
        try
        {
            var probe = Path.Combine(dir, ".yesify-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            throw new IOException(L.F($"Yesify can't change files in {dir}. Move Yesify.exe to a folder you own, like Documents, and try again."));
        }
        long free;
        var drive = Path.GetPathRoot(Path.GetFullPath(Dir))!;
        try { free = new DriveInfo(drive).AvailableFreeSpace; } catch { return; }
        if (free < size - LengthOf(PartFile) + 50_000_000) throw new IOException(L.F($"There isn't enough room on {drive} The update needs {FormatMb(size)}."));
    }

    // ---------------------------------------------------------------- putting it in

    /// <summary>
    /// Puts the update in place of the running copy; returns what to start. Only for when Yesify is on its way out: a
    /// single-file exe reads parts of itself as it goes, and from here on those are another version's.
    /// </summary>
    public static string PutIn()
    {
        var exe = Environment.ProcessPath ?? throw new IOException(L.T("Couldn't find Yesify.exe."));
        if (Simulate) { Discard(); return exe; }
        if (_staging is { } staging)
        {
            CopyOver(staging, AppContext.BaseDirectory);
            TryDeleteDir(staging);
            _staging = null;
            return Path.Combine(AppContext.BaseDirectory, ExeName);
        }
        if (Kept is not { File: { } ready, Update: var update }) return exe;
        try { File.WriteAllText(DoneFile, JsonSerializer.Serialize(update)); } catch { /* only for "what's new" */ }
        var old = exe + "." + DateTime.UtcNow.Ticks + OldSuffix;
        try
        {
            File.Move(exe, old);
            try { File.Move(ready, exe); }
            catch { File.Move(old, exe); throw; }
        }
        catch { TryDelete(DoneFile); throw; }
        Keep(null);
        return exe;
    }

    /// <summary>
    /// At the start: puts in an update that's ready but didn't go in when Yesify last closed (the PC was switched off,
    /// say). Returns what to start instead of this copy, or null.
    /// </summary>
    public static string? PutInAtStart()
    {
        try
        {
            if (!IsSingleFile || Simulate || Kept is not { File: { } ready, Update: var update } || Environment.ProcessPath is not { } exe) return null;
            // Not over a copy that's newer by now, and only the very file that was checked.
            if (!File.Exists(ready) || update.PublishedAt.UtcDateTime <= File.GetLastWriteTimeUtc(exe) || update.Sha256 != null && HashFile(ready) != update.Sha256)
            {
                Discard();
                return null;
            }
            return PutIn();
        }
        catch (Exception e)
        {
            Log.Error("update", "couldn't put the update in", e);
            return null;
        }
    }

    /// <summary>Starts the new copy; it waits for this one to be gone.</summary>
    public static void Start(string exe, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.ArgumentList.Add("--updated");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        foreach (var a in args) start.ArgumentList.Add(a);
        Process.Start(start)?.Dispose();
    }

    /// <summary>The update that has just gone in; only the first time it's asked for.</summary>
    public static UpdateInfo? TakeUpdated()
    {
        var update = Read<UpdateInfo>(DoneFile);
        TryDelete(DoneFile);
        return update;
    }

    // ---------------------------------------------------------------- building from source

    private static async Task BuildSourceAsync(UpdateInfo update, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        var dir = SourceDir() ?? throw new IOException(L.T("Couldn't find the source folder this copy was built from."));
        if (update.Kind == UpdateKind.SourceGit)
        {
            progress.Report(new("Getting the latest code", null, $"git pull ({update.Branch})", true));
            try { await RunAsync("git", ["-C", dir, "pull", "--ff-only"], ct); }
            catch (System.ComponentModel.Win32Exception) { throw new IOException(L.T("Git isn't installed, so this copy can't pull the latest code.")); }
        }
        else
        {
            var zip = Path.Combine(Path.GetTempPath(), $"yesify-source-{DateTime.UtcNow.Ticks}.zip");
            try
            {
                await DownloadAsync($"{Api}/zipball/{Uri.EscapeDataString(update.Branch ?? "main")}", zip, 0, progress, ct);
                progress.Report(new("Updating the source", null, "Your old source is kept in .yesify-backup", false));
                await Task.Run(() => { BackUpSource(dir); ExtractSource(zip, dir); }, ct);
            }
            finally { TryDelete(zip); }
        }

        // Built next to the source, then copied over the running build: its files are in use.
        progress.Report(new("Building", null, "Compiling the new version, this can take a minute", true));
        var staging = Path.Combine(dir, "obj", "yesify-update");
        TryDeleteDir(staging);
        try
        {
            await RunAsync("dotnet", ["build", Path.Combine(dir, "Yesify.csproj"), "-c", "Release", "-o", staging, "-nologo", "-v", "q"], ct);
        }
        catch (System.ComponentModel.Win32Exception) { throw new IOException(L.T("The .NET SDK isn't installed, so the new code can't be built.")); }

        _staging = staging;
    }

    /// <summary>Copies a build over the running one: files in use are renamed out of the way first.</summary>
    private static void CopyOver(string from, string to)
    {
        var stamp = DateTime.UtcNow.Ticks;
        foreach (var src in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, src));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            try { File.Copy(src, dest, overwrite: true); }
            catch (IOException)
            {
                File.Move(dest, dest + "." + stamp + OldSuffix);
                File.Copy(src, dest);
            }
        }
    }

    /// <summary>Zips the current source (not its build output) into .yesify-backup before it is overwritten.</summary>
    private static void BackUpSource(string dir)
    {
        var backups = Path.Combine(dir, ".yesify-backup");
        Directory.CreateDirectory(backups);
        using var zip = ZipFile.Open(Path.Combine(backups, $"source-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip"), ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => IsSourceFile(dir, f)))
            zip.CreateEntryFromFile(file, Path.GetRelativePath(dir, file).Replace('\\', '/'));
    }

    /// <summary>GitHub's zipball puts everything in one top folder (owner-repo-sha); its contents go over the project.</summary>
    private static void ExtractSource(string zipPath, string dir)
    {
        var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            var slash = entry.FullName.IndexOf('/');
            if (slash < 0 || entry.Name.Length == 0) continue; // the top folder, or a folder entry
            var dest = Path.GetFullPath(Path.Combine(dir, entry.FullName[(slash + 1)..]));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    private static bool IsSourceFile(string dir, string file)
    {
        var rel = Path.GetRelativePath(dir, file);
        var top = rel.Split(Path.DirectorySeparatorChar)[0];
        return top is not ("bin" or "obj" or "publish" or "publish-update" or ".git" or ".vs" or ".yesify-backup");
    }

    /// <summary>Clears what an earlier update left behind. Called at startup, after the old copy has exited.</summary>
    public static void CleanUpAfterUpdate()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            TryDelete(Path.Combine(dir, ExeName + ".download"));
            foreach (var old in Directory.EnumerateFiles(dir, "*" + OldSuffix, IsSingleFile ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories))
                TryDelete(old);
        }
        catch { /* next time */ }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>No answer, or one that stopped partway: worth another try, unlike a full disk.</summary>
    private sealed class LostConnection(Exception inner) : IOException("The connection was lost.", inner);

    private static long LengthOf(string path) => new FileInfo(path) is { Exists: true } f ? f.Length : 0;

    /// <summary>Downloads the rest of a file, however often the connection goes.</summary>
    private static async Task DownloadAsync(string url, string path, long expected, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        for (var tries = 0; ;)
        {
            var had = LengthOf(path);
            try
            {
                await DownloadRestAsync(url, path, had, expected, progress, ct);
                return;
            }
            catch (LostConnection e) when (!ct.IsCancellationRequested)
            {
                var now = LengthOf(path);
                tries = now > had ? 1 : tries + 1;
                if (tries == 1) Log.Warn("update", "the download was interrupted: " + e.InnerException?.Message);
                progress.Report(new("Waiting", expected > 0 ? (double)now / expected : null, "No connection. It carries on by itself", true));
                // Right away when Windows says the network is back.
                var back = new TaskCompletionSource();
                void OnChange(object? _, NetworkAvailabilityEventArgs a) { if (a.IsAvailable) back.TrySetResult(); }
                NetworkChange.NetworkAvailabilityChanged += OnChange;
                try { await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(tries, 5))), ct), back.Task); }
                finally { NetworkChange.NetworkAvailabilityChanged -= OnChange; }
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    private static async Task DownloadRestAsync(string url, string path, long had, long expected, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        if (expected > 0 && had == expected) return;
        if (expected > 0 && had > expected) { File.Delete(path); had = 0; }
        progress.Report(new("Downloading", expected > 0 ? (double)had / expected : null, "Connecting", true));

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task<T> Net<T>(Func<Task<T>> call)
        {
            stall.CancelAfter(TimeSpan.FromSeconds(25));
            try { return await call(); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException) { throw new LostConnection(e); }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (had > 0) request.Headers.Range = new RangeHeaderValue(had, null);
        using var response = await Net(() => Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token));
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) File.Delete(path); // not a part of this file
        if ((int)response.StatusCode is 408 or 416 or 429 or >= 500) throw new LostConnection(new HttpRequestException($"the server answered {(int)response.StatusCode}"));
        response.EnsureSuccessStatusCode();

        var goesOn = response.StatusCode == HttpStatusCode.PartialContent;
        long done = goesOn ? had : 0, total = expected > 0 ? expected : done + (response.Content.Headers.ContentLength ?? 0);
        await using var source = await Net(() => response.Content.ReadAsStreamAsync(stall.Token));
        await using (var file = new FileStream(path, goesOn ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16, useAsync: true))
        {
            var buffer = new byte[1 << 17];
            var clock = Stopwatch.StartNew();
            var marks = new Queue<(long Ms, long Bytes)>([(0, done)]); // the last few seconds, for the speed
            var said = -1000L;
            while (true)
            {
                for (var i = 0; i < 40 && GiveWay?.Invoke() == true; i++) await Task.Delay(200, ct);
                var read = await Net(() => source.ReadAsync(buffer, stall.Token).AsTask());
                if (read == 0) break;
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                var ms = clock.ElapsedMilliseconds;
                if (ms - said < 150) continue;
                said = ms;
                marks.Enqueue((ms, done));
                while (marks.Count > 2 && ms - marks.Peek().Ms > 5000) marks.Dequeue();
                var speed = (done - marks.Peek().Bytes) * 1000.0 / Math.Max(1, ms - marks.Peek().Ms);
                var detail = total > 0 ? L.F($"{FormatMb(done)} of {FormatMb(total)}") : FormatMb(done);
                if (ms > 800 && speed > 1000) detail += $"  ·  {FormatMb((long)speed)}/s" + (total > 0 ? "  ·  " + Left((total - done) / speed) : "");
                progress.Report(new("Downloading", total > 0 ? (double)done / total : null, detail, true));
            }
        }
        if (done < total) throw new LostConnection(new IOException("it stopped early"));
    }

    private static string Left(double seconds) =>
        seconds < 60 ? L.F($"{Math.Max(1, (int)Math.Ceiling(seconds))} s left") : L.F($"{(int)Math.Ceiling(seconds / 60)} min left");

    public static string FormatMb(long bytes) => bytes >= 1024 * 1024 * 10
        ? L.F($"{bytes / (1024.0 * 1024):0} MB")
        : L.F($"{bytes / (1024.0 * 1024):0.0} MB");

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>GETs a GitHub API document; null for 404 (unknown commit, no release yet).</summary>
    private static async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await Http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    /// <summary>Runs a tool with no window; throws with the end of its output when it fails.</summary>
    private static async Task RunAsync(string file, string[] args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; // never wait on a password prompt nobody can see
        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        void Collect(object _, DataReceivedEventArgs e) { if (e.Data != null) lock (output) output.AppendLine(e.Data); }
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        if (process.ExitCode == 0) return;

        string[] lines;
        lock (output) lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var tail = lines.Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).TakeLast(3).ToList();
        if (tail.Count == 0) tail = lines.TakeLast(3).ToList();
        throw new IOException($"{Path.GetFileNameWithoutExtension(file)} failed: {string.Join(" ", tail)}".Trim());
    }

    private static (string Title, string Tagline) SplitName(string name)
    {
        foreach (var sep in new[] { " — ", " – ", " - ", ": " })
        {
            var i = name.IndexOf(sep, StringComparison.Ordinal);
            if (i > 0) return (name[..i].Trim(), name[(i + sep.Length)..].Trim());
        }
        return (name.Trim(), "");
    }

    /// <summary>Just the "what's new" part of a release's notes: no download instructions or checksums.</summary>
    private static string CleanReleaseNotes(string body)
    {
        var lines = body.Replace("\r", "").Split('\n').ToList();
        var start = lines.FindIndex(l => l.TrimStart('#', ' ').StartsWith("New in", StringComparison.OrdinalIgnoreCase));
        if (start >= 0) lines = lines.Skip(start + 1).ToList();
        return string.Join("\n", lines.Where(l => !l.TrimStart().StartsWith("SHA-256", StringComparison.OrdinalIgnoreCase))).Trim();
    }

    private static string CommitNotes(IEnumerable<JsonElement> newestFirst) => string.Join("\n",
        newestFirst.Take(40).Select(c =>
        {
            var message = c.GetProperty("commit").GetProperty("message").GetString() ?? "";
            return "- " + message.Split('\n')[0].Trim();
        }));

    private static DateTimeOffset CommitDate(JsonElement commit) =>
        commit.GetProperty("commit").GetProperty("committer").GetProperty("date").GetDateTimeOffset();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
    private static void TryDeleteDir(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }
}
