// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.IO;
using NAudio.Wave;

namespace Yesify.Services;

/// <summary>
/// How loud each song is, in LUFS (the measure every streaming service goes by), so they can all be played at
/// the same loudness. YouTube says it for its songs; for anything else the file is measured once, on a thread
/// that gives way to everything. Remembered, so a song is right from its first second the next time.
/// </summary>
public static class Loudness
{
    private const string StoreFile = "loudness.json";
    private const int Keep = 4000;
    private static readonly Lazy<ConcurrentDictionary<string, double>> Store = new(() => new(Storage.Load<Dictionary<string, double>>(StoreFile)));
    private static Timer? _save;

    /// <summary>What a song is remembered by: its video, or its file (and size, in case it's replaced).</summary>
    public static string? KeyOf(Models.Track track)
    {
        if (track.LocalPath is not { } path) return track.YouTubeId;
        try { return $"file:{path.ToLowerInvariant()}|{new FileInfo(path).Length}"; }
        catch { return null; }
    }

    public static double? Of(string? key) => key != null && Store.Value.TryGetValue(key, out var lufs) ? lufs : null;

    public static void Learn(string key, double lufs)
    {
        if (!double.IsFinite(lufs) || lufs is < -60 or > 5) return;
        if (Store.Value.TryGetValue(key, out var had) && Math.Abs(had - lufs) < 0.05) return;
        Store.Value[key] = Math.Round(lufs, 2);
        _save ??= new Timer(_ => Save());
        _save.Change(4000, Timeout.Infinite);
    }

    private static void Save()
    {
        var all = Store.Value.ToArray();
        if (all.Length > Keep)
            foreach (var old in all.Take(all.Length - Keep)) Store.Value.TryRemove(old.Key, out _);
        Storage.SaveInBackground(StoreFile, new Dictionary<string, double>(Store.Value));
    }

    /// <summary>Measures a whole song. Null if it can't be read, or is nothing but silence.</summary>
    public static Task<double?> MeasureAsync(AudioSource source, CancellationToken ct) => Task.Factory.StartNew(() =>
    {
        // The music (and a game) go first.
        Thread.CurrentThread.Priority = ThreadPriority.Lowest;
        try
        {
            if (source.Buffer is { } song)
                while (!song.IsComplete)
                {
                    if (song.Failed || ct.IsCancellationRequested) return (double?)null;
                    Thread.Sleep(250);
                }
            using WaveStream reader = source.Buffer is { } whole ? new StreamMediaFoundationReader(whole.OpenRead(ct)) : new MediaFoundationReader(source.Path!);
            var samples = reader.ToSampleProvider();
            var meter = new LoudnessMeter(samples.WaveFormat.SampleRate, samples.WaveFormat.Channels);
            var buffer = new float[samples.WaveFormat.SampleRate * samples.WaveFormat.Channels / 2];
            int n;
            while ((n = samples.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (ct.IsCancellationRequested) return null;
                meter.Add(buffer.AsSpan(0, n));
                Thread.Yield();
            }
            return meter.Loudness;
        }
        catch (Exception e)
        {
            Log.Info("audio", $"couldn't measure a song's loudness: {Log.Describe(e)}");
            return null;
        }
        finally { Thread.CurrentThread.Priority = ThreadPriority.Normal; }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}

/// <summary>
/// Loudness as ITU-R BS.1770 defines it: the sound is weighed the way ears do (two filters), its power taken in
/// overlapping 0.4 s blocks, and the quiet ones (silence, then anything 10 below the average) left out.
/// </summary>
public sealed class LoudnessMeter
{
    private readonly int _channels, _hop;
    private readonly double _b0, _b1, _b2, _a1, _a2; // the head's shelf
    private readonly double _c1, _c2;                // the low cut
    private readonly double[] _s1, _s2, _h1, _h2;
    private readonly List<double> _hops = []; // power of each 0.1 s, all channels together
    private double _sum;
    private int _in;

    public LoudnessMeter(int rate, int channels)
    {
        _channels = channels;
        _hop = rate / 10;
        (_s1, _s2, _h1, _h2) = (new double[channels], new double[channels], new double[channels], new double[channels]);

        var k = Math.Tan(Math.PI * 1681.974450955533 / rate);
        var q = 0.7071752369554196;
        var high = Math.Pow(10, 3.999843853973347 / 20);
        var band = Math.Pow(high, 0.4996667741545416);
        var a0 = 1 + k / q + k * k;
        _b0 = (high + band * k / q + k * k) / a0;
        _b1 = 2 * (k * k - high) / a0;
        _b2 = (high - band * k / q + k * k) / a0;
        _a1 = 2 * (k * k - 1) / a0;
        _a2 = (1 - k / q + k * k) / a0;

        k = Math.Tan(Math.PI * 38.13547087602444 / rate);
        q = 0.5003270373238773;
        a0 = 1 + k / q + k * k;
        _c1 = 2 * (k * k - 1) / a0;
        _c2 = (1 - k / q + k * k) / a0;
    }

    public void Add(ReadOnlySpan<float> samples)
    {
        for (var i = 0; i + _channels <= samples.Length; i += _channels)
        {
            for (var c = 0; c < _channels; c++)
            {
                double x = samples[i + c];
                var w = x - _a1 * _s1[c] - _a2 * _s2[c];
                var y = _b0 * w + _b1 * _s1[c] + _b2 * _s2[c];
                (_s2[c], _s1[c]) = (_s1[c], w);
                var v = y - _c1 * _h1[c] - _c2 * _h2[c];
                var z = v - 2 * _h1[c] + _h2[c];
                (_h2[c], _h1[c]) = (_h1[c], v);
                _sum += z * z;
            }
            if (++_in < _hop) continue;
            _hops.Add(_sum / _hop);
            (_sum, _in) = (0, 0);
        }
    }

    /// <summary>The loudness of everything so far; null for silence.</summary>
    public double? Loudness
    {
        get
        {
            var blocks = new List<double>(_hops.Count);
            for (var i = 3; i < _hops.Count; i++) blocks.Add((_hops[i] + _hops[i - 1] + _hops[i - 2] + _hops[i - 3]) / 4);
            static double Power(double lufs) => Math.Pow(10, (lufs + 0.691) / 10);
            static double Lufs(double power) => -0.691 + 10 * Math.Log10(power);
            var loud = blocks.Where(p => p > Power(-70)).ToList();
            if (loud.Count == 0) return null;
            var gate = Power(Lufs(loud.Average()) - 10);
            var counted = loud.Where(p => p > gate).ToList();
            return counted.Count == 0 ? null : Lufs(counted.Average());
        }
    }
}
