// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using YoutubeExplode.Videos.Streams;
using Yesify.Models;

namespace Yesify.Services;

/// <summary>What a song plays from: a downloaded file, or the song arriving in memory.</summary>
public sealed record AudioSource(string? Path, SongBuffer? Buffer);

// ---------------------------------------------------------------- starting songs fast
//
// Measured (Dec 2026): finding a song's audio can take seconds when YouTube refuses a few times first.
// YouTube's own iPhone app gets the same file's address in 0.1-0.2 s, but that address only serves the
// first minute of music. So both run at once: the song starts on the first part from the quick address, and
// the rest comes from the usual address (YouTubeService.Lookup.cs) once it's there (the bytes are the same
// file: checked to be identical). Playback reads straight from memory as the bytes come in; the finished
// song only goes to disk if the cache is on.
public sealed partial class YouTubeService
{
    private const string QuickAgent = "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)";
    private const long QuickLimit = 1 << 20;
    private const double QuickSeconds = 45; // the quick address refuses anything past the song's first minute
    private const long StartBytes = 256 * 1024;
    private const double FirstSeconds = 2; // of music: enough to open the song and start
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(6); // on a slow connection
    private static readonly TimeSpan QuickLife = TimeSpan.FromHours(1);

    private sealed record QuickStream(string Url, long Length, string Extension, long Serves, double Seconds);

    // ---------------------------------------------------------------- sound quality

    private AudioQuality _quality = AudioQuality.Normal;

    /// <summary>
    /// Which of YouTube's audio files to play. High is Opus (~150 kbps, WebM), which needs Windows' Opus
    /// decoder (built into Windows 10 and 11); without it, High plays like Normal. Songs already downloaded
    /// play as they are.
    /// </summary>
    public AudioQuality Quality
    {
        get => _quality;
        set
        {
            if (_quality == value) return;
            _quality = value;
            _streams.Clear(); // looked-up addresses were for the other file
            _quick.Clear();
        }
    }

    private AudioQuality Effective => _quality == AudioQuality.High && !OpusDecoder.Value ? AudioQuality.Normal : _quality;

    /// <summary>YouTube's file for each quality: Opus 251 (~150 kbps), AAC 140 (128 kbps), Opus 249 (~50 kbps;
    /// HE-AAC 139 without an Opus decoder).</summary>
    private int Itag => Effective switch
    {
        AudioQuality.High => 251,
        AudioQuality.DataSaver => OpusDecoder.Value ? 249 : 139,
        _ => 140,
    };

    private static string ExtensionOf(IStreamInfo s) => s.Container == Container.Mp4 ? "m4a" : s.Container.Name;

    /// <summary>Whether Windows can decode Opus (Media Foundation's "Microsoft Opus Audio Decoder MFT").</summary>
    public static readonly Lazy<bool> OpusDecoder = new(() =>
    {
        try
        {
            NAudio.MediaFoundation.MediaFoundationApi.Startup();
            foreach (var t in NAudio.MediaFoundation.MediaFoundationApi.EnumerateTransforms(NAudio.MediaFoundation.MediaFoundationTransformCategories.AudioDecoder))
            {
                var name = new StringBuilder(256);
                try { t.GetString(NAudio.MediaFoundation.MediaFoundationAttributes.MFT_FRIENDLY_NAME_Attribute, name, name.Capacity, out _); }
                catch { continue; }
                if (name.ToString().Contains("Opus", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { /* no Media Foundation details: assume not */ }
        return false;
    });

    private readonly ConcurrentDictionary<string, (Task<QuickStream?> Task, DateTime At)> _quick = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<SongBuffer>>> _buffers = new();
    private readonly HttpClient _media = CreateMediaClient();

    private static HttpClient CreateMediaClient()
    {
        var http = CookielessClient();
        http.Timeout = Timeout.InfiniteTimeSpan;
        return http;
    }

    /// <summary>
    /// What to play for a track: its file if the song is downloaded, otherwise the song in memory, ready as
    /// soon as its first part is in (the rest keeps coming while it plays).
    /// </summary>
    public async Task<AudioSource> GetAudioAsync(Track track, CancellationToken ct)
    {
        if (track.LocalPath is { } own)
            return File.Exists(own) ? new AudioSource(own, null) : throw new FileNotFoundException("The file isn't there any more.", own);
        if (track.SpotifyId != null && string.IsNullOrWhiteSpace(track.Title))
        {
            track.YouTubeId = null;
            throw new InvalidOperationException("this song isn't available on Spotify anymore");
        }

        // Downloaded: plays without the internet (not even to look up which video it is).
        if (Offline.Find(track) is { } kept) return new AudioSource(kept, null);

        var id = await VideoIdAsync(track, ct);
        if (Offline.FindVideo(id) is { } same) return new AudioSource(same, null);
        if (CachedFile(id) is { } cached)
        {
            File.SetLastAccessTimeUtc(cached, DateTime.UtcNow);
            Mp4Fixer.RemoveEditList(cached); // files cached by older versions
            return new AudioSource(cached, null);
        }

        var lazy = _buffers.GetOrAdd(id, key => new Lazy<Task<SongBuffer>>(() =>
        {
            var start = StartBufferAsync(key);
            Observe(start);
            return start;
        }));
        try
        {
            var song = await lazy.Value.WaitAsync(ct);
            if (!song.Failed) return new AudioSource(null, song);
            _buffers.TryRemove(new(id, lazy));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (YouTubeRefusedException)
        {
            _buffers.TryRemove(new(id, lazy)); // another way round would be refused too
            throw;
        }
        catch (Exception e)
        {
            Log.Warn("songs", $"{id}: streaming failed, downloading it whole instead: {Log.Describe(e)}");
            _buffers.TryRemove(new(id, lazy));
        }
        // Not an MP4 (rare: some videos only have WebM audio) or the quick way failed: the old way, a file.
        return new AudioSource(await GetAudioFileAsync(track, ct), null);
    }

    private static string? CachedFile(string id) =>
        Directory.EnumerateFiles(CacheDir, id + ".*").FirstOrDefault(f => !f.EndsWith(".part") && !f.EndsWith(".tmp"));

    /// <summary>Starts a song's download into memory; returns once enough is in to start playing.</summary>
    private async Task<SongBuffer> StartBufferAsync(string id)
    {
        var full = StreamAsync(id); // the slow lookup starts right away, in parallel
        var quick = await QuickAsync(id);
        if (quick != null)
        {
            var song = new SongBuffer(id, quick.Length, quick.Extension, quick.Seconds) { Speed = _lastSpeed };
            var playable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Progress() { if (CanStart(song, clock.Elapsed)) playable.TrySetResult(); }
            _ = Task.Run(async () =>
            {
                try
                {
                    await FetchAsync(quick.Url, song, quick.Serves, QuickAgent, CancellationToken.None, Progress);
                }
                catch (Exception e)
                {
                    Log.Warn("songs", $"{id}: the quick part stopped at {song.Available / 1024} KB: {Log.Describe(e)}");
                    _quick.TryRemove(id, out _); // the rest, or all of it, comes from the usual address
                }
                await FinishAsync(song, id, Progress); // from wherever the quick part stopped
                if (song.IsComplete) playable.TrySetResult();
                else playable.TrySetException(song.Error ?? new InvalidOperationException("the download failed"));
                _ = playable.Task.Exception; // nobody waits any more if it was playing already
            });
            await playable.Task;
            Mp4Fixer.RemoveEditList(song.Head(64 * 1024));
            return song;
        }

        // The usual way, streamed: playable once the first part is in.
        using var timeout = new CancellationTokenSource(DownloadTimeout);
        var stream = await full.WaitAsync(timeout.Token);
        if (stream.Container != Container.Mp4 && !(stream.Container == Container.WebM && OpusDecoder.Value))
            throw new NotSupportedException("Windows can't decode this file");
        var whole = new SongBuffer(id, stream.Size.Bytes, ExtensionOf(stream), stream.Bitrate.BitsPerSecond > 0 ? stream.Size.Bytes * 8.0 / stream.Bitrate.BitsPerSecond : 0) { Speed = _lastSpeed };
        var since = System.Diagnostics.Stopwatch.StartNew();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                await FetchAsync(stream.Url, whole, whole.Length, null, CancellationToken.None, onProgress: () =>
                {
                    if (CanStart(whole, since.Elapsed)) started.TrySetResult();
                });
                Done(whole);
            }
            catch (Exception e)
            {
                Log.Error("songs", $"{id}: download failed at {whole.Available / 1024} of {whole.Length / 1024} KB", e);
                _streams.TryRemove(id, out _);
                whole.Fail(e);
                started.TrySetException(e);
                _buffers.TryRemove(id, out _);
            }
        });
        await started.Task.WaitAsync(timeout.Token);
        Mp4Fixer.RemoveEditList(whole.Head(64 * 1024));
        return whole;
    }

    private double _lastSpeed; // of the last download, for the next song's first moment

    /// <summary>
    /// Whether a song that's still coming in can start: its first seconds are there, and at this speed the rest
    /// arrives before the music needs it. A slow connection builds up a lead first, but not for long.
    /// </summary>
    private static bool CanStart(SongBuffer song, TimeSpan waited)
    {
        if (song.IsComplete) return true;
        var have = song.Available;
        if (have < Math.Max(32 * 1024, song.PerSecond * FirstSeconds)) return false;
        return song.WillLast(0) || waited >= LongestWait && have >= song.PerSecond * 5;
    }

    /// <summary>Fetches the rest of a song that started on the quick address.</summary>
    private async Task FinishAsync(SongBuffer song, string id, Action progress)
    {
        var since = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!song.IsComplete)
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(DownloadTimeout);
                        await StreamAsync(id).WaitAsync(timeout.Token);
                        // The same file at the usual address: same size (YouTube also has louder-normalized
                        // copies of some songs, at the same bitrate but a different size).
                        var same = _audioLists.TryGetValue(id, out var all)
                            ? all.FirstOrDefault(s => ExtensionOf(s) == song.Extension && s.Size.Bytes == song.Length)
                            : null;
                        if (same == null) throw new InvalidOperationException("YouTube doesn't offer the rest of this file");
                        // No time limit: a slow connection is fine, a stall gives up on its own.
                        await FetchAsync(same.Url, song, song.Length, null, CancellationToken.None, progress);
                        break;
                    }
                    catch (Exception e) when (Connection.IsDown(e) && since.Elapsed < TimeSpan.FromMinutes(5))
                    {
                        // The internet dropped: what's there plays on, and the rest comes when it's back.
                        Log.Warn("songs", $"{id}: no connection, waiting for the rest of the song");
                        _streams.TryRemove(id, out _);
                        attempt--;
                        await Task.Delay(3000);
                    }
                    catch (Exception e) when (attempt < 2)
                    {
                        // An expired or failed lookup: again, afresh, after a pause (YouTube's hiccups pass).
                        Log.Warn("songs", $"{id}: the rest of the song failed at {song.Available / 1024} of {song.Length / 1024} KB, try {attempt + 1} of 3: {Log.Describe(e)}");
                        _streams.TryRemove(id, out _);
                        await Task.Delay(attempt == 0 ? 1000 : 3000);
                    }
                }
            Done(song);
        }
        catch (Exception e)
        {
            Log.Error("songs", $"{id}: gave up at {song.Available / 1024} of {song.Length / 1024} KB", e);
            song.Fail(e);
            _buffers.TryRemove(id, out _);
        }
    }

    /// <summary>A song is all in: saved to disk if the cache keeps songs, and let go of when nothing needs it.</summary>
    private void Done(SongBuffer song)
    {
        if (MaxCacheBytes > 0 && !_keeping.ContainsKey(song.VideoId))
        {
            try
            {
                var path = Path.Combine(CacheDir, $"{song.VideoId}.{song.Extension}");
                var part = path + ".part";
                song.SaveTo(part);
                File.Move(part, path, overwrite: true);
                TrimCache(except: song.VideoId);
            }
            catch { /* the copy in memory still plays */ }
        }
        Release();
    }

    /// <summary>
    /// Lets go of finished songs nothing needs any more: with the cache on, they're on disk; with it off,
    /// only the playing and next songs stay in memory. Decoders keep their own song for as long as it plays.
    /// </summary>
    private void Release()
    {
        foreach (var (id, lazy) in _buffers)
        {
            if (!lazy.IsValueCreated || !lazy.Value.IsCompletedSuccessfully) continue;
            var song = lazy.Value.Result;
            if (!song.IsComplete) continue;
            var needed = MaxCacheBytes <= 0 && (id == _current?.YouTubeId || id == _next?.YouTubeId);
            if (!needed) _buffers.TryRemove(new(id, lazy));
        }
    }

    /// <summary>Downloads bytes into the song, from where it stands up to <paramref name="end"/>, in pieces.</summary>
    private async Task FetchAsync(string url, SongBuffer song, long end, string? agent, CancellationToken ct, Action? onProgress = null)
    {
        // Pieces of a few MB: YouTube slows down single requests for whole large files.
        const long Piece = 4L << 20;
        var chunk = new byte[16 * 1024]; // a second of music at a time
        while (song.Available < end)
        {
            var from = song.Available;
            var to = Math.Min(end, from + Piece) - 1;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
            if (agent != null) req.Headers.UserAgent.ParseAdd(agent);
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stall.CancelAfter(TimeSpan.FromSeconds(20));
            using var resp = await _media.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if ((int)resp.StatusCode != 206 && !(from == 0 && resp.IsSuccessStatusCode))
                throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
            await using var body = await resp.Content.ReadAsStreamAsync(stall.Token);
            int n;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (song.Available <= to && (n = await body.ReadAsync(chunk, stall.Token)) > 0)
            {
                song.Append(chunk.AsSpan(0, (int)Math.Min(n, to + 1 - song.Available)));
                stall.CancelAfter(TimeSpan.FromSeconds(20)); // a stall, not a slow connection, gives up
                if (clock.ElapsedMilliseconds >= 60 || song.Available > to)
                    _lastSpeed = song.Speed = (song.Available - from) / Math.Max(0.02, clock.Elapsed.TotalSeconds);
                onProgress?.Invoke();
            }
            if (song.Available == from) throw new HttpRequestException("no data");
        }
    }

    /// <summary>The quick address of a song's audio (the first megabyte only), looked up once an hour.</summary>
    private Task<QuickStream?> QuickAsync(string videoId)
    {
        if (_quick.TryGetValue(videoId, out var hit) && DateTime.UtcNow - hit.At < QuickLife && !hit.Task.IsFaulted)
            return hit.Task;
        var task = LookUpQuickAsync(videoId);
        _quick[videoId] = (task, DateTime.UtcNow);
        if (_quick.Count > 300)
            foreach (var old in _quick.Where(kv => DateTime.UtcNow - kv.Value.At > QuickLife).Select(kv => kv.Key).ToList())
                _quick.TryRemove(old, out _);
        return task;
    }

    private async Task<QuickStream?> LookUpQuickAsync(string videoId)
    {
        try
        {
            var body = "{\"videoId\":\"" + videoId + "\",\"contentCheckOk\":true,\"racyCheckOk\":true,\"context\":{\"client\":{" +
                       "\"clientName\":\"IOS\",\"clientVersion\":\"20.10.4\",\"deviceMake\":\"Apple\",\"deviceModel\":\"iPhone16,2\"," +
                       "\"osName\":\"iPhone\",\"osVersion\":\"18.3.2.22D82\",\"hl\":\"en\",\"gl\":\"US\"}}}";
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/player?prettyPrint=false")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.UserAgent.ParseAdd(QuickAgent);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var resp = await _media.SendAsync(req, timeout.Token);
            var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(timeout.Token));
            if ((string?)json?["playabilityStatus"]?["status"] is var status && status != "OK")
            {
                Log.Warn("youtube", $"quick lookup {videoId}: {(int)resp.StatusCode}, {status ?? "no answer"} {(string?)json?["playabilityStatus"]?["reason"]}");
                return null;
            }
            LearnLoudness(videoId, json);
            // The file for the chosen quality (AAC 140 if it's missing), not its loudness-normalized twin.
            var formats = (json["streamingData"]?["adaptiveFormats"]?.AsArray() ?? [])
                .Where(f => (string?)f?["url"] != null && (bool?)f!["isDrc"] != true).ToList();
            var format = formats.FirstOrDefault(f => (int?)f!["itag"] == Itag) ?? formats.FirstOrDefault(f => (int?)f!["itag"] == 140);
            if (format == null || !long.TryParse((string?)format["contentLength"], out var length) || length <= 0) return null;
            var extension = ((string?)format["mimeType"])?.StartsWith("audio/webm") == true ? "webm" : "m4a";
            var seconds = double.TryParse((string?)format["approxDurationMs"], out var ms) && ms > 0 ? ms / 1000 : 0;
            var serves = seconds <= 0 ? StartBytes : (long)Math.Min(length, length * QuickSeconds / seconds);
            return new QuickStream((string)format["url"]!, length, extension, Math.Min(serves, QuickLimit), seconds);
        }
        catch (Exception e)
        {
            Log.Warn("youtube", $"quick lookup {videoId} failed: {Log.Describe(e)}");
            return null;
        }
    }
}

public enum AudioQuality { High, Normal, DataSaver }
