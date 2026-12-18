// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using NAudio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Yesify.Services;

/// <summary>Plays local audio files through Windows Media Foundation + WaveOut.</summary>
public sealed class AudioPlayer : IDisposable
{
    private WaveOutEvent? _output;
    private PreciseSeekReader? _reader;
    private VolumeSampleProvider? _volumeProvider;
    private SpectrumTap? _tap;
    private SpeedPitchProvider? _stretch;
    private LevelProvider? _level;
    private LimiterProvider? _limiter;
    private float _volume = 0.8f;
    private double? _lufs;
    private string? _device;

    /// <summary>Raised on the UI thread when a track plays to the end.</summary>
    public event EventHandler? TrackEnded;

    /// <summary>Raised on the UI thread when decoding or the audio device fails mid-track.</summary>
    public event EventHandler<Exception>? PlaybackFailed;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;
    public bool HasTrack => _reader != null;
    public TimeSpan Position => _reader?.CurrentTime ?? TimeSpan.Zero;
    public TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;

    // The decoder runs ahead of the speakers by however much audio is queued in the output, and moves in
    // ~100 ms chunks. For lyrics we want what's audible right now, advancing every frame. The output knows
    // exactly how many samples it has played; together with how many we've handed it, that gives the
    // amount still in flight, measured rather than guessed. Past the output, Windows' mixer and the device
    // add a small fixed delay.
    private static readonly TimeSpan DeviceDelay = TimeSpan.FromMilliseconds(30);
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private TimeSpan _clockBase;
    private double _clockSpeed = 1;
    private OutputCounter? _counter;

    /// <summary>Stream position of the sound coming out of the speakers right now.</summary>
    private TimeSpan AudiblePosition
    {
        get
        {
            if (_reader == null || _output == null || _counter == null) return Position;
            var (handedFrames, streamTimeAfter) = _counter.Snapshot();
            long playedFrames;
            try { playedFrames = _output.GetPosition() / _output.OutputWaveFormat.BlockAlign; }
            catch { return Position; } // output not started yet
            var inFlight = Math.Max(0, handedFrames - playedFrames) / (double)_counter.WaveFormat.SampleRate;
            var audible = streamTimeAfter - (TimeSpan.FromSeconds(inFlight) + DeviceDelay) * AudioEffects.Speed;
            return audible < TimeSpan.Zero ? TimeSpan.Zero : audible;
        }
    }

    /// <summary>Continuously advancing audible position (for lyric animation).</summary>
    public TimeSpan SmoothPosition
    {
        get
        {
            if (_reader == null) return TimeSpan.Zero;
            var raw = AudiblePosition;
            if (!IsPlaying || _reader.IsSeeking)
            {
                // Paused, or silence while a seek is prepared: hold still at the target.
                _clock.Reset();
                return raw;
            }
            if (!_clock.IsRunning)
            {
                _clockBase = raw;
                _clock.Restart();
            }

            // At another speed the song moves on faster or slower than the clock.
            var speed = AudioEffects.Speed;
            if (speed != _clockSpeed)
            {
                _clockSpeed = speed;
                _clockBase = raw;
                _clock.Restart();
            }
            var predicted = _clockBase + _clock.Elapsed * speed;
            var drift = (raw - predicted).TotalMilliseconds;
            if (Math.Abs(drift) > 400)
            {
                // Seek or hiccup: jump.
                _clockBase = raw;
                _clock.Restart();
                return raw;
            }
            // Otherwise follow the measured position closely, smoothing out its small steps.
            _clockBase += TimeSpan.FromMilliseconds(drift * 0.15);
            return predicted;
        }
    }

    /// <summary>
    /// Last stage before the output: counts the frames handed over and records the stream position right
    /// after each hand-over, as one consistent pair (the output reads on its own thread).
    /// </summary>
    private sealed class OutputCounter(ISampleProvider source, Func<TimeSpan> streamPosition) : ISampleProvider
    {
        private readonly object _gate = new();
        private long _frames;
        private TimeSpan _after;

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            AudioGuard.OnAudioThread();
            var n = source.Read(buffer, offset, count);
            lock (_gate)
            {
                _frames += n / WaveFormat.Channels;
                _after = streamPosition();
            }
            return n;
        }

        public (long Frames, TimeSpan StreamTimeAfter) Snapshot()
        {
            lock (_gate) return (_frames, _after);
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_volumeProvider != null) _volumeProvider.Volume = Curve(_volume);
        }
    }

    // Perceptual volume curve so the slider feels linear.
    private static float Curve(float v) => v * v;

    /// <summary>
    /// Opens a file for <see cref="Play"/> on a background thread: Media Foundation takes up to ~160 ms to
    /// open one (the first is slowest), which used to freeze the window on every skip.
    /// </summary>
    public static Task<PreciseSeekReader> OpenAsync(string path) =>
        // Media Foundation decodes; PreciseSeekReader makes seeking exact (see there).
        Task.Run(() => { using var busy = Log.Busy("song open"); return new PreciseSeekReader(_ => new MediaFoundationReader(path)); });

    /// <summary>The same for a song that may still be downloading: it starts on what's there.</summary>
    /// <param name="skipped">Cancelled when the song is skipped before it opened: its waits end at once.</param>
    public static Task<PreciseSeekReader> OpenAsync(AudioSource source, CancellationToken skipped = default)
    {
        if (source.Buffer is not { } song) return OpenAsync(source.Path!);
        var closing = new CancellationTokenSource();
        var registration = skipped.Register(() => { try { closing.Cancel(); } catch (ObjectDisposedException) { } });
        // On a thread of its own, not one of the shared workers: opening reads the song's start, and while
        // a download is stuck those reads wait. On shared workers, a few skips during a YouTube hiccup used
        // to tie them all up, and covers stopped loading too.
        return Task.Factory.StartNew(() =>
        {
            using var busy = Log.Busy("song open");
            try
            {
                var reader = new PreciseSeekReader(token => new StreamMediaFoundationReader(song.OpenRead(token)), closing);
                song.Playing = true;
                return reader;
            }
            finally
            {
                registration.Dispose();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Plays a file opened with <see cref="OpenAsync"/>; the player owns it from here.</summary>
    /// <param name="lufs">How loud the song is, if that's known (see <see cref="Loudness"/>).</param>
    public void Play(PreciseSeekReader opened, double? lufs = null)
    {
        Stop();
        _reader = opened;
        _lufs = lufs;
        StartOutput();
    }

    /// <summary>The playing song's loudness, once it has been measured.</summary>
    public double? Lufs
    {
        get => _lufs;
        set
        {
            _lufs = value;
            if (_level != null) _level.Lufs = value;
        }
    }

    /// <summary>Which speakers or headphones to play on (<see cref="AudioOutput.Id"/>); null follows Windows.</summary>
    public string? Device
    {
        get => _device;
        set
        {
            if (_device == value) return;
            _device = value;
            MoveOutput();
        }
    }

    /// <summary>Carries the music over to where it should play now.</summary>
    public void MoveOutput()
    {
        if (_reader == null || _output == null) return;
        if (IsPlaying) TryReopen();
        else DropOutput(); // paused: opened in its new place when the music goes on
    }

    /// <summary>Asked when the speakers disappear in the middle of a song: true waits paused instead of going on elsewhere.</summary>
    public Func<bool>? WaitWhenLost { get; set; }

    /// <summary>The speakers disappeared, and the song waits (raised on the UI thread).</summary>
    public event Action? WaitingForOutput;

    /// <summary>What's being done to the sound, for the curious (Stats).</summary>
    public (int Rate, int Channels, double LevelDb, double LimitDb, double AheadMs)? Inside
    {
        get
        {
            if (_reader is not { } reader || _level is not { } level || _limiter is not { } limiter) return null;
            return (reader.WaveFormat.SampleRate, reader.WaveFormat.Channels, level.Change, limiter.TakeReduction(), Math.Max(0, (Position - AudiblePosition).TotalMilliseconds));
        }
    }

    /// <summary>Opens the audio device and starts playing <see cref="_reader"/> from where it stands.</summary>
    private void StartOutput()
    {
        var reader = _reader!;
        var song = reader.ToSampleProvider();
        if (song.WaveFormat.Channels == 1) song = new MonoToStereoSampleProvider(song); // so 8D and rooms have two sides
        // Settings, Playback: speed and pitch, the same loudness, the equalizer, a room, then 8D; and nothing over the top.
        var stretch = _stretch = new SpeedPitchProvider(song);
        _level = new LevelProvider(stretch) { Lufs = _lufs };
        _limiter = new LimiterProvider(new OrbitProvider(new ReverbProvider(new EqualizerProvider(_level))));
        _tap = new SpectrumTap(_limiter);
        _volumeProvider = new VolumeSampleProvider(_tap) { Volume = Curve(_volume) };
        _counter = new OutputCounter(_volumeProvider, () => reader.CurrentTime - stretch.Held);
        // Created on the UI thread, so PlaybackStopped is marshalled back to it.
        // Four short blocks rather than two long ones: three are always waiting, so a late one isn't heard.
        var number = AudioOutputs.NumberOf(_device);
        try { Open(number); }
        catch (MmException) when (number >= 0)
        {
            Close(_output!); // the one that was picked won't open: Windows' own choice, then
            Open(-1);
        }

        void Open(int device)
        {
            _output = new WaveOutEvent { DeviceNumber = device, DesiredLatency = (int)OutputLatency.TotalMilliseconds, NumberOfBuffers = 4 };
            AudioGuard.Set(true);
            _output.Init(_counter);
            _output.PlaybackStopped += OnPlaybackStopped;
            _output.Play();
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        // Ignore events from outputs we already replaced or stopped on purpose.
        if (!ReferenceEquals(sender, _output)) return;
        if (e.Exception is MmException)
        {
            // The audio device went away mid-song (unplugged, asleep...): the song is fine, so carry on with
            // whichever device Windows uses now. Without one (or if it keeps failing), wait paused.
            // (Headphones that were pulled out: it waits too, rather than go on through the speakers.)
            if (WaitWhenLost?.Invoke() == true)
            {
                DropOutput();
                WaitingForOutput?.Invoke();
            }
            else if (Environment.TickCount64 - _reopenedAt > 2000) TryReopen();
            else DropOutput();
        }
        else if (e.Exception != null) PlaybackFailed?.Invoke(this, e.Exception);
        else TrackEnded?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        try { _output?.Pause(); }
        catch (MmException) { DropOutput(); } // the device is gone: nothing is playing anyway
        AudioGuard.Set(false);
    }

    /// <summary>
    /// Continues a paused song. After a long pause Windows may have dropped the audio device underneath it
    /// (the PC slept, a screen or headset with speakers turned off...), which makes resuming fail: then the
    /// device is opened afresh. False when there's no device to play on; the song stays paused.
    /// </summary>
    public bool Resume()
    {
        if (_reader == null) return false;
        if (_output?.PlaybackState == PlaybackState.Playing) return true;
        if (_output?.PlaybackState == PlaybackState.Paused)
        {
            try
            {
                _output.Play();
                AudioGuard.Set(true);
                return true;
            }
            catch (MmException) { /* reopened below */ }
        }
        return TryReopen();
    }

    private long _reopenedAt = long.MinValue / 2;

    /// <summary>Replaces the output with a fresh one, continuing the same song at the same spot.</summary>
    private bool TryReopen()
    {
        // What the old device had queued was never heard: go on from what was. (A device that's gone can't say
        // how far it got: about its latency, then.)
        var heard = AudiblePosition;
        if (_reader is { } r && r.CurrentTime - heard < TimeSpan.FromMilliseconds(20)) heard = r.CurrentTime - OutputLatency;
        DropOutput();
        _reopenedAt = Environment.TickCount64;
        if (_reader is { IsSeeking: false } reader) reader.CurrentTime = heard > TimeSpan.Zero ? heard : TimeSpan.Zero;
        try
        {
            StartOutput();
            return true;
        }
        catch (MmException)
        {
            DropOutput();
            return false;
        }
    }

    /// <summary>Lets go of the audio device but keeps the song, so <see cref="Resume"/> can continue it.</summary>
    private void DropOutput()
    {
        var output = _output;
        _output = null;
        _volumeProvider = null;
        _counter = null;
        _tap = null;
        _stretch = null;
        _level = null;
        _limiter = null;
        AudioGuard.Set(false);
        if (output == null) return;
        output.PlaybackStopped -= OnPlaybackStopped;
        Task.Run(() => Close(output));
    }

    private static readonly TimeSpan OutputLatency = TimeSpan.FromMilliseconds(240);

    /// <summary>Stops and releases an output, whose device may already be gone.</summary>
    private static void Close(WaveOutEvent output)
    {
        try { output.Stop(); } catch { /* the device is going away anyway */ }
        try { output.Dispose(); } catch { /* same */ }
    }

    public void Seek(TimeSpan position)
    {
        if (_reader == null) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (position > _reader.TotalTime) position = _reader.TotalTime;
        _reader.CurrentTime = position;
        _stretch?.Reset();
    }

    public void Stop()
    {
        var output = _output;
        var reader = _reader;
        _output = null;
        _reader = null;
        _volumeProvider = null;
        _counter = null;
        _tap = null;
        _stretch = null;
        _level = null;
        _limiter = null;
        if (output != null) output.PlaybackStopped -= OnPlaybackStopped;
        if (output == null && reader == null) return;
        // A song still downloading: a decoder waiting for its next bytes lets go now, so the device can stop.
        try { reader?.Closing?.Cancel(); } catch (ObjectDisposedException) { }
        // Stopping the device waits for its playback thread, and the decoder can only go once it's stopped:
        // done off the UI thread so skipping a song never stalls the window.
        Task.Factory.StartNew(() =>
        {
            using var busy = Log.Busy("song close");
            if (output != null) Close(output);
            reader?.Dispose();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// What's coming out of the speakers right now, as <paramref name="bands"/> levels from low to high
    /// (0..1, log-spaced from 40 Hz to 16 kHz), for Home's visualizer. False when nothing is playing.
    /// Measured before the volume, so it shows the music, not the volume knob.
    /// </summary>
    public bool ReadSpectrum(float[] bands)
    {
        if (_tap is not { } tap || _output is not { PlaybackState: PlaybackState.Playing } output) return false;
        long played;
        try { played = output.GetPosition() / output.OutputWaveFormat.BlockAlign; }
        catch { return false; }
        return tap.Read(played, bands);
    }

    /// <summary>
    /// Keeps the last moment of decoded audio (mixed to mono) so the visualizer can look at exactly what the
    /// speakers are playing: the decoder runs ahead of them by the output's buffers.
    /// </summary>
    private sealed class SpectrumTap(ISampleProvider source) : ISampleProvider
    {
        private const int Ring = 1 << 15; // frames; well over the output's 240 ms of buffers
        private const int Fft = 2048, FftBits = 11;
        private readonly float[] _ring = new float[Ring];
        private long _written; // frames written since the song started
        private readonly NAudio.Dsp.Complex[] _fft = new NAudio.Dsp.Complex[Fft];
        private static readonly float[] Window = Enumerable.Range(0, Fft).Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Fft - 1)))).ToArray();

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            var n = source.Read(buffer, offset, count);
            var ch = WaveFormat.Channels;
            var w = Interlocked.Read(ref _written);
            for (var i = 0; i + ch <= n; i += ch)
            {
                float sum = 0;
                for (var c = 0; c < ch; c++) sum += buffer[offset + i + c];
                _ring[(int)(w++ & (Ring - 1))] = sum / ch;
            }
            Interlocked.Exchange(ref _written, w);
            return n;
        }

        /// <summary>The spectrum of the <see cref="Fft"/> frames that end at frame <paramref name="audible"/>.</summary>
        public bool Read(long audible, float[] bands)
        {
            var written = Interlocked.Read(ref _written);
            var end = Math.Min(audible, written);
            if (end < Fft || written - end > Ring - Fft) return false;
            for (var i = 0; i < Fft; i++)
            {
                _fft[i].X = _ring[(int)((end - Fft + i) & (Ring - 1))] * Window[i];
                _fft[i].Y = 0;
            }
            NAudio.Dsp.FastFourierTransform.FFT(true, FftBits, _fft);

            var rate = WaveFormat.SampleRate;
            double lo = 40, hi = Math.Min(16000, rate / 2.0);
            for (var b = 0; b < bands.Length; b++)
            {
                // Each band spans an equal step on a log scale, at least one FFT bin wide.
                var f0 = lo * Math.Pow(hi / lo, b / (double)bands.Length);
                var f1 = lo * Math.Pow(hi / lo, (b + 1) / (double)bands.Length);
                var i0 = Math.Max(1, (int)(f0 * Fft / rate));
                var i1 = Math.Max(i0 + 1, (int)(f1 * Fft / rate));
                double peak = 0;
                for (var i = i0; i < i1 && i < Fft / 2; i++)
                    peak = Math.Max(peak, Math.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y));
                // NAudio's forward FFT divides by N; a full-scale sine peaks near 0.25 after the Hann window.
                var db = 20 * Math.Log10(peak * 4 + 1e-9);
                // Highs carry less energy: tilt so the ring isn't all bass.
                db += 3.0 * b / bands.Length * 4;
                bands[b] = (float)Math.Clamp((db + 62) / 54, 0, 1);
            }
            return true;
        }
    }

    /// <summary>On exit: stop right away, so nothing keeps playing while the app closes.</summary>
    public void Dispose()
    {
        var output = _output;
        var reader = _reader;
        _output = null;
        _reader = null;
        _volumeProvider = null;
        _counter = null;
        if (output != null)
        {
            output.PlaybackStopped -= OnPlaybackStopped;
            Close(output);
        }
        reader?.Dispose();
    }
}
