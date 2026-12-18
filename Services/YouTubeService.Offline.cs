// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.IO;
using Yesify.Models;

namespace Yesify.Services;

// Downloading songs to keep (OfflineMusic).
public sealed partial class YouTubeService
{
    public OfflineMusic Offline { get; } = new();

    // Being downloaded to keep: these don't go into the song cache as well.
    private readonly ConcurrentDictionary<string, bool> _keeping = new();

    /// <summary>Whether a song can play without the internet: your own file, a download, or still in the cache.</summary>
    public bool IsHere(Track track)
    {
        if (track.LocalPath is { } own) return File.Exists(own);
        if (Offline.Find(track) != null) return true;
        var id = track.SpotifyId != null ? _matchCache.GetValueOrDefault(track.Key) : track.YouTubeId;
        return id != null && (Offline.FindVideo(id) != null || CachedFile(id) != null);
    }

    /// <summary>The same for many songs: what's on disk is looked at once.</summary>
    public Func<Track, bool> WhatIsHere()
    {
        HashSet<string> cached = [];
        try { cached = Directory.EnumerateFiles(CacheDir).Where(f => !f.EndsWith(".part") && !f.EndsWith(".tmp")).Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(); }
        catch { /* no cache */ }
        return track =>
        {
            if (track.IsLocal || Offline.Has(track)) return IsHere(track);
            var id = track.SpotifyId != null ? _matchCache.GetValueOrDefault(track.Key) : track.YouTubeId;
            return id != null && (cached.Contains(id) || Offline.FindVideo(id) != null);
        };
    }

    /// <summary>Whether a song has been fetched ahead of time.</summary>
    public bool IsInMemory(Track track) =>
        track.YouTubeId is { } id && _buffers.TryGetValue(id, out var song) && song.IsValueCreated && song.Value.IsCompletedSuccessfully && song.Value.Result.IsComplete;

    /// <summary>Whether YouTube answers at all right now.</summary>
    public async Task<bool> IsReachableAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var answer = await _media.GetAsync("https://www.youtube.com/generate_204", System.Net.Http.HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Downloads a song to keep. Reports how far along it is (0..1).</summary>
    public async Task KeepAsync(Track track, Action<double> progress, CancellationToken ct)
    {
        if (Offline.Find(track) != null) return;
        var id = await VideoIdAsync(track, ct);
        if (Offline.FindVideo(id) != null)
        {
            Offline.Add(track, id, "", _ => { }); // the same recording, downloaded for another playlist
            return;
        }
        _keeping[id] = true;
        try
        {
            // The same way it's fetched to play, so a song that's playing (or next) isn't downloaded twice.
            var source = await GetAudioAsync(track, ct);
            if (source.Buffer is { } song)
            {
                while (!song.Completion.IsCompleted)
                {
                    progress(song.Available / (double)song.Length);
                    await Task.WhenAny(song.Completion, Task.Delay(200, ct));
                    ct.ThrowIfCancellationRequested();
                }
                await song.Completion;
                Offline.Add(track, id, song.Extension, song.SaveTo);
            }
            else
            {
                var path = source.Path!;
                Offline.Add(track, id, Path.GetExtension(path).TrimStart('.'), to => File.Copy(path, to, overwrite: true));
            }
            progress(1);
            if (CachedFile(id) is { } cached)
                try { File.Delete(cached); } catch { /* playing: the next trim gets it */ }
        }
        finally
        {
            _keeping.TryRemove(id, out _);
            Release();
        }
    }
}
