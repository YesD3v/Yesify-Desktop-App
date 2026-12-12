// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using NAudio.Dsp;
using NAudio.Wave;

namespace Yesify.Services;

/// <summary>
/// Yesify's equalizer: five bands (the same as on Android), presets or your own curve. The player's audio
/// passes through <see cref="EqualizerProvider"/>, which follows every change at once. Off, the audio
/// passes through untouched.
/// </summary>
public static class Equalizer
{
    /// <summary>The five bands, in Hz: a low shelf, three peaks and a high shelf.</summary>
    public static readonly int[] Bands = [60, 230, 910, 3600, 14000];
    public const double MaxDb = 12;

    /// <summary>Name → gain of each band, in dB (as on Android).</summary>
    public static readonly (string Name, double[] Gains)[] Presets =
    [
        ("Flat", [0, 0, 0, 0, 0]),
        ("Bass boost", [6, 4, 0, 0, 0]),
        ("Treble boost", [0, 0, 0, 3, 6]),
        ("Vocal", [-2, 0, 4, 3, 0]),
        ("Rock", [5, 2, -2, 2, 5]),
        ("Pop", [-1, 2, 4, 2, -1]),
        ("Electronic", [5, 3, 0, 2, 4]),
        ("Acoustic", [3, 1, 1, 2, 3]),
        ("Late night", [-3, 0, 2, 1, -3]),
    ];

    private static volatile bool _enabled;
    private static volatile double[] _gains = new double[5];
    private static int _version;

    public static bool Enabled => _enabled;
    public static double[] Gains => (double[])_gains.Clone();

    /// <summary>Changes the sound now: on or off, and the five gains.</summary>
    public static void Set(bool enabled, IReadOnlyList<double> gains)
    {
        var g = new double[5];
        for (var i = 0; i < 5; i++) g[i] = i < gains.Count ? Math.Clamp(gains[i], -MaxDb, MaxDb) : 0;
        _gains = g;
        _enabled = enabled && g.Any(x => Math.Abs(x) > 0.01);
        Interlocked.Increment(ref _version);
    }

    /// <summary>The preset these gains are, or "Custom".</summary>
    public static string PresetOf(IReadOnlyList<double> gains) =>
        Presets.FirstOrDefault(p => p.Gains.Select((g, i) => Math.Abs(g - gains[i]) < 0.26).All(x => x)).Name ?? "Custom";

    internal static int Version => Volatile.Read(ref _version);
    internal static bool IsOn => _enabled;
    internal static double[] Current => _gains;
}

/// <summary>The equalizer on the player's audio: one set of filters per channel, rebuilt when the settings change.</summary>
public sealed class EqualizerProvider(ISampleProvider source) : ISampleProvider
{
    private BiQuadFilter[][]? _filters; // [channel][band]
    private float _preamp = 1;
    private int _version = -1;

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        if (Equalizer.Version != _version) Rebuild();
        if (_filters == null || read == 0) return read;

        var channels = WaveFormat.Channels;
        for (var i = 0; i < read; i++)
        {
            var bands = _filters[i % channels];
            var s = buffer[offset + i];
            for (var b = 0; b < bands.Length; b++) s = bands[b].Transform(s);
            s *= _preamp;
            // keep boosted peaks from clipping harshly
            buffer[offset + i] = s > 1f ? Soft(s) : s < -1f ? -Soft(-s) : s;
        }
        return read;
    }

    /// <summary>Above full scale, bends smoothly toward 1 instead of cutting off.</summary>
    private static float Soft(float x) => (float)(1 + Math.Tanh(x - 1) * 0.1);

    private void Rebuild()
    {
        _version = Equalizer.Version;
        if (!Equalizer.IsOn) { _filters = null; return; }
        var gains = Equalizer.Current;
        var rate = WaveFormat.SampleRate;
        var channels = WaveFormat.Channels;
        _filters = new BiQuadFilter[channels][];
        for (var c = 0; c < channels; c++)
        {
            _filters[c] = new BiQuadFilter[5];
            for (var b = 0; b < 5; b++)
            {
                var hz = Math.Min(Equalizer.Bands[b], rate * 0.45);
                var db = (float)gains[b];
                _filters[c][b] = b switch
                {
                    0 => BiQuadFilter.LowShelf(rate, (float)hz, 0.8f, db),
                    4 => BiQuadFilter.HighShelf(rate, (float)hz, 0.8f, db),
                    _ => BiQuadFilter.PeakingEQ(rate, (float)hz, 1.0f, db),
                };
            }
        }
        // Headroom for boosts, so a bass boost doesn't distort: lower everything by most of the biggest boost.
        var boost = Math.Max(0, gains.Max());
        _preamp = (float)Math.Pow(10, -boost * 0.5 / 20);
    }
}
