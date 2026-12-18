// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.IO;
using System.Text;

namespace Yesify.Services;

/// <summary>
/// A small diagnostic log on this PC (%LOCALAPPDATA%\Yesify\logs, one file a day, the last 5 days kept),
/// so a problem like "songs and covers won't load" can be looked into afterwards. It records errors,
/// how long songs take to start, and what the app's worker threads are doing when they back up. It never
/// leaves the PC. Writing is done on a background thread: logging never slows the app down.
/// </summary>
public static class Log
{
    public static readonly string Dir = Path.Combine(Storage.LocalDir, "logs");
    private const int KeepDays = 5;

    private static readonly ConcurrentQueue<string> Pending = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static readonly ConcurrentDictionary<string, (DateTime At, int Repeats)> Recent = new();
    private static int _started;

    public static void Info(string area, string message) => Write("INFO", area, message);
    public static void Warn(string area, string message) => Write("WARN", area, message);

    public static void Error(string area, string message, Exception? e = null) =>
        Write("ERROR", area, e == null ? message : $"{message}: {Describe(e)}");

    /// <summary>The exception's type and message, and the innermost cause (without the stack, which is noise here).</summary>
    public static string Describe(Exception e)
    {
        var inner = e;
        while (inner.InnerException != null) inner = inner.InnerException;
        var text = $"{e.GetType().Name}: {e.Message}";
        if (!ReferenceEquals(inner, e)) text += $" (cause: {inner.GetType().Name}: {inner.Message})";
        return text.Replace('\n', ' ').Replace('\r', ' ');
    }

    /// <summary>The full exception with its stack, for crashes.</summary>
    public static void Crash(string area, Exception e) => Write("CRASH", area, e.ToString());

    private static void Write(string level, string area, string message)
    {
        // The same message over and over (a cover host that's down, a lookup failing for every song) is
        // written once, then counted.
        var key = area + "|" + message;
        var now = DateTime.Now;
        if (level != "CRASH" && Recent.TryGetValue(key, out var seen) && now - seen.At < TimeSpan.FromSeconds(30))
        {
            Recent[key] = (seen.At, seen.Repeats + 1);
            return;
        }
        if (Recent.TryRemove(key, out var old) && old.Repeats > 0)
            Pending.Enqueue($"{now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {area}: (the line below repeated {old.Repeats} more times in 30 s)");
        Recent[key] = (now, 0);
        if (Recent.Count > 500) Recent.Clear();

        Pending.Enqueue($"{now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {area}: {message}");
        Start();
        Wake.Set();
    }

    private static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        new Thread(Writer) { IsBackground = true, Name = "Yesify log", Priority = ThreadPriority.BelowNormal }.Start();
    }

    private static void Writer()
    {
        try { Directory.CreateDirectory(Dir); } catch { return; }
        Prune();
        while (true)
        {
            Wake.WaitOne(1000);
            if (Pending.IsEmpty) continue;
            var sb = new StringBuilder();
            while (Pending.TryDequeue(out var line)) sb.AppendLine(line);
            try { File.AppendAllText(Path.Combine(Dir, $"yesify-{DateTime.Now:yyyy-MM-dd}.log"), sb.ToString()); }
            catch { /* a log is never worth a problem */ }
        }
    }

    /// <summary>Writes what's queued now (on exit, and before a crash ends the app).</summary>
    public static void Flush()
    {
        if (Pending.IsEmpty) return;
        var sb = new StringBuilder();
        while (Pending.TryDequeue(out var line)) sb.AppendLine(line);
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, $"yesify-{DateTime.Now:yyyy-MM-dd}.log"), sb.ToString());
        }
        catch { }
    }

    /// <summary>Today's log with everything so far in it, for opening.</summary>
    public static string CurrentFile()
    {
        Flush();
        var file = Path.Combine(Dir, $"yesify-{DateTime.Now:yyyy-MM-dd}.log");
        Directory.CreateDirectory(Dir);
        if (!File.Exists(file)) File.WriteAllText(file, "Nothing has gone wrong today.\r\n");
        return file;
    }

    private static void Prune()
    {
        try
        {
            foreach (var f in new DirectoryInfo(Dir).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepDays))
                f.Delete();
        }
        catch { }
    }

    // ---------------------------------------------------------------- worker-thread watchdog

    private static readonly ConcurrentDictionary<string, int> Active = new();

    /// <summary>
    /// Marks a kind of work as in progress until disposed, so when the workers back up the log says what
    /// they were busy with ("covers 41, seek 3").
    /// </summary>
    public static IDisposable Busy(string what)
    {
        Active.AddOrUpdate(what, 1, (_, n) => n + 1);
        return new Done(what);
    }

    private sealed class Done(string what) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) Active.AddOrUpdate(what, 0, (_, n) => Math.Max(0, n - 1));
        }
    }

    private static string InProgress()
    {
        var parts = Active.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}").ToList();
        return parts.Count == 0 ? "nothing of ours" : string.Join(", ", parts);
    }

    private static int _watching;

    /// <summary>
    /// Every 15 s, notes when the app's shared worker threads are backing up (work waiting, many threads):
    /// what makes covers and songs stall together. Runs on its own thread, so it still reports when the
    /// shared workers are all stuck.
    /// </summary>
    public static void WatchThreads()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 1) return;
        new Thread(() =>
        {
            var backedUp = false;
            while (true)
            {
                Thread.Sleep(15000);
                var pending = ThreadPool.PendingWorkItemCount;
                var threads = ThreadPool.ThreadCount;
                var now = pending > 20 || threads > 48;
                if (now) Warn("threads", $"workers backing up: {threads} threads, {pending} jobs waiting; in progress: {InProgress()}");
                else if (backedUp) Info("threads", $"workers back to normal: {threads} threads, {pending} jobs waiting");
                backedUp = now;
            }
        }) { IsBackground = true, Name = "Yesify thread watch", Priority = ThreadPriority.BelowNormal }.Start();
    }
}
