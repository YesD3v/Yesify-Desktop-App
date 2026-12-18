// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using NAudio.Wave;

namespace Yesify.Services;

/// <summary>
/// Speed, pitch and 8D (Settings, Audio). Like <see cref="Equalizer"/>: the settings are set here, and the
/// player's audio follows them at once. With nothing changed the audio passes through untouched.
/// </summary>
public static class AudioEffects
{
    public const double MinSpeed = 0.5, MaxSpeed = 2, MaxSemitones = 12;

    private static double _speed = 1, _semitones, _turnSeconds = 10, _reverb, _target = -14;
    private static volatile bool _orbit, _follows, _level;
    private static volatile string _room = "hall";

    /// <summary>1 is as recorded; the pitch stays where it is (but see <see cref="PitchFollows"/>).</summary>
    public static double Speed { get => Volatile.Read(ref _speed); set => Volatile.Write(ref _speed, Math.Clamp(value, MinSpeed, MaxSpeed)); }

    /// <summary>Higher or lower, in semitones; the speed stays where it is.</summary>
    public static double Semitones { get => Volatile.Read(ref _semitones); set => Volatile.Write(ref _semitones, Math.Clamp(value, -MaxSemitones, MaxSemitones)); }

    /// <summary>The pitch goes along with the speed, like a record: slower is deeper too.</summary>
    public static bool PitchFollows { get => _follows; set => _follows = value; }

    /// <summary>How far the pitch moves in all, as a factor.</summary>
    public static double PitchFactor => Math.Pow(2, Semitones / 12) * (PitchFollows ? Speed : 1);

    /// <summary>How much of a room is heard round the music, 0 to 1; and which room: "room", "hall" or "space".</summary>
    public static double Reverb { get => Volatile.Read(ref _reverb); set => Volatile.Write(ref _reverb, Math.Clamp(value, 0, 1)); }
    public static string Room { get => _room; set => _room = value; }

    /// <summary>Every song at the same loudness, and at which (in LUFS).</summary>
    public static bool Level { get => _level; set => _level = value; }
    public static double LevelTarget { get => Volatile.Read(ref _target); set => Volatile.Write(ref _target, Math.Clamp(value, -30, -6)); }

    /// <summary>Whether anything here could push the sound over the top, so it has to be held (<see cref="LimiterProvider"/>).</summary>
    public static bool MayPeak => Level || Reverb > 0 || Orbit || Equalizer.IsOn;

    /// <summary>8D: the music slowly circles your head (headphones).</summary>
    public static bool Orbit { get => _orbit; set => _orbit = value; }

    /// <summary>Seconds for one turn round your head.</summary>
    public static double TurnSeconds { get => Volatile.Read(ref _turnSeconds); set => Volatile.Write(ref _turnSeconds, Math.Clamp(value, 3, 30)); }
}

/// <summary>
/// Changes speed and pitch apart from each other. The sound is cut into short overlapping pieces that are
/// laid out closer together or further apart (WSOLA: each piece is taken from where it best continues the
/// last one, so there are no clicks or echoes), then resampled for the pitch.
/// </summary>
public sealed class SpeedPitchProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _ch, _rate;
    private readonly int _overlap, _seek, _sequence; // in frames

    // Music waiting to be cut up (interleaved), and stretched music waiting to be resampled.
    private float[] _in = [];
    private int _inStart, _inEnd; // in frames
    private float[] _mid = [];
    private int _midStart, _midEnd;
    private readonly float[] _tail; // the end of the last piece, faded into the next
    private bool _hasTail, _ended, _active;
    private double _skip;     // how far the next piece starts, with the fraction carried on
    private double _readAt;   // position between frames while resampling
    private volatile bool _reset;

    public SpeedPitchProvider(ISampleProvider source)
    {
        _source = source;
        _ch = source.WaveFormat.Channels;
        _rate = source.WaveFormat.SampleRate;
        _overlap = _rate * 10 / 1000;
        _seek = _rate * 16 / 1000;
        _sequence = _rate * 60 / 1000;
        _tail = new float[_overlap * _ch];
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    private long _heldFrames;

    /// <summary>How much of the song has been read but not handed on yet (so positions stay exact).</summary>
    public TimeSpan Held => TimeSpan.FromSeconds(Interlocked.Read(ref _heldFrames) / (double)_rate);

    /// <summary>After a jump in the song: what's still in here is from the old spot.</summary>
    public void Reset() => _reset = true;

    public int Read(float[] buffer, int offset, int count)
    {
        if (_reset)
        {
            _reset = false;
            Clear();
        }
        var speed = AudioEffects.Speed;
        var pitch = AudioEffects.PitchFactor;
        var wanted = Math.Abs(speed - 1) > 0.001 || Math.Abs(pitch - 1) > 0.001;
        if (!wanted && !_active) return _source.Read(buffer, offset, count);
        if (wanted) _active = true;
        else if (_inEnd - _inStart == 0 && _midEnd - _midStart <= 1)
        {
            Clear();
            return _source.Read(buffer, offset, count);
        }

        var frames = count / _ch;
        var done = 0;
        while (done < frames)
        {
            done += Resample(buffer, offset + done * _ch, frames - done, pitch);
            if (done >= frames) break;
            if (!wanted && _inEnd > _inStart)
            {
                // Back to normal: what's left goes out as it is, then the sound passes straight through.
                Drain();
                continue;
            }
            if (!wanted) break;
            if (!Stretch(speed / pitch)) break;
        }
        Interlocked.Exchange(ref _heldFrames, _inEnd - _inStart + (long)((_midEnd - _midStart) * speed / pitch));
        if (!wanted && done < frames)
        {
            // Emptied: the rest of this block comes straight from the song, so there's no gap.
            Clear();
            done += _source.Read(buffer, offset + done * _ch, (frames - done) * _ch) / _ch;
        }
        return done * _ch;
    }

    private void Clear()
    {
        _inStart = _inEnd = _midStart = _midEnd = 0;
        _hasTail = _ended = _active = false;
        _skip = _readAt = 0;
        Interlocked.Exchange(ref _heldFrames, 0);
    }

    /// <summary>Makes one more piece of stretched music. False at the end of the song.</summary>
    private bool Stretch(double tempo)
    {
        var hop = _sequence - _overlap; // what each piece adds
        var need = _seek + _sequence + _overlap;
        Fill(Math.Max(need, (int)(hop * tempo) + 1));
        var have = _inEnd - _inStart;
        if (have < need)
        {
            if (have == 0) return false;
            Drain();
            return true;
        }

        var at = _inStart + (_hasTail ? BestStart() : 0);
        Room(ref _mid, ref _midStart, ref _midEnd, _sequence);
        // Fade from the last piece's end into this one's start, then the middle as it is.
        for (var i = 0; i < _overlap; i++)
        {
            var mix = (i + 0.5f) / _overlap;
            for (var c = 0; c < _ch; c++)
            {
                var now = _in[(at + i) * _ch + c];
                _mid[(_midEnd + i) * _ch + c] = _hasTail ? _tail[i * _ch + c] * (1 - mix) + now * mix : now;
            }
        }
        Array.Copy(_in, (at + _overlap) * _ch, _mid, (_midEnd + _overlap) * _ch, (hop - _overlap) * _ch);
        _midEnd += hop;
        Array.Copy(_in, (at + hop) * _ch, _tail, 0, _overlap * _ch);
        _hasTail = true;

        _skip += hop * tempo;
        var whole = (int)_skip;
        _skip -= whole;
        _inStart += Math.Min(whole, _inEnd - _inStart);
        return true;
    }

    /// <summary>The last bit, too short to stretch (or no longer to be stretched): passed on as it is.</summary>
    private void Drain()
    {
        var left = _inEnd - _inStart;
        if (left <= 0) return;
        Room(ref _mid, ref _midStart, ref _midEnd, left);
        Array.Copy(_in, _inStart * _ch, _mid, _midEnd * _ch, left * _ch);
        if (_hasTail)
            for (var i = 0; i < Math.Min(_overlap, left); i++)
            {
                var mix = (i + 0.5f) / _overlap;
                for (var c = 0; c < _ch; c++)
                    _mid[(_midEnd + i) * _ch + c] = _tail[i * _ch + c] * (1 - mix) + _mid[(_midEnd + i) * _ch + c] * mix;
            }
        _midEnd += left;
        _inStart = _inEnd;
        _hasTail = false;
    }

    /// <summary>Where, within the search window, the music best continues the last piece (by correlation).</summary>
    private int BestStart()
    {
        int Coarse(int from, int to, int step, int skip)
        {
            var best = from;
            var bestScore = double.NegativeInfinity;
            for (var s = from; s <= to; s += step)
            {
                double dot = 0, power = 1e-6;
                for (var i = 0; i < _overlap; i += skip)
                {
                    float a = 0, b = 0;
                    for (var c = 0; c < _ch; c++)
                    {
                        a += _tail[i * _ch + c];
                        b += _in[(_inStart + s + i) * _ch + c];
                    }
                    dot += a * b;
                    power += b * b;
                }
                var score = dot / Math.Sqrt(power);
                if (score <= bestScore) continue;
                (best, bestScore) = (s, score);
            }
            return best;
        }
        // A rough look everywhere, then a careful one around the best.
        var near = Coarse(0, _seek, 8, 4);
        return Coarse(Math.Max(0, near - 8), Math.Min(_seek, near + 8), 1, 2);
    }

    private void Fill(int frames)
    {
        while (_inEnd - _inStart < frames && !_ended)
        {
            var want = Math.Max(frames - (_inEnd - _inStart), _rate / 20);
            Room(ref _in, ref _inStart, ref _inEnd, want);
            var n = _source.Read(_in, _inEnd * _ch, want * _ch) / _ch;
            if (n <= 0) _ended = true;
            else _inEnd += n;
        }
    }

    private void Room(ref float[] data, ref int start, ref int end, int more)
    {
        if ((end + more) * _ch <= data.Length) return;
        var have = end - start;
        var to = (have + more) * _ch <= data.Length ? data : new float[(have + more) * _ch * 2];
        Array.Copy(data, start * _ch, to, 0, have * _ch);
        data = to;
        start = 0;
        end = have;
    }

    /// <summary>Plays the stretched music faster or slower, which moves its pitch (a cubic curve between samples).</summary>
    private int Resample(float[] buffer, int offset, int frames, double step)
    {
        var made = 0;
        var plain = Math.Abs(step - 1) < 0.0001 && _readAt == 0;
        if (plain)
        {
            made = Math.Min(frames, _midEnd - _midStart);
            Array.Copy(_mid, _midStart * _ch, buffer, offset, made * _ch);
            _midStart += made;
            return made;
        }
        while (made < frames)
        {
            var i = (int)_readAt;
            var last = _midEnd - _midStart;
            if (i + 2 >= last)
            {
                if (!_ended || _inEnd > _inStart || i >= last) break;
            }
            var t = (float)(_readAt - i);
            for (var c = 0; c < _ch; c++)
            {
                float At(int k) => _mid[(_midStart + Math.Clamp(k, 0, last - 1)) * _ch + c];
                float a = At(i - 1), b = At(i), d = At(i + 1), e = At(i + 2);
                buffer[offset + made * _ch + c] = b + 0.5f * t * (d - a + t * (2 * a - 5 * b + 4 * d - e + t * (3 * (b - d) + e - a)));
            }
            made++;
            _readAt += step;
        }
        // Let go of what's been played, but for the sample before the next one (the curve needs it).
        var used = Math.Min(Math.Max(0, (int)_readAt - 1), _midEnd - _midStart);
        _midStart += used;
        _readAt -= used;
        if (_ended && _inEnd == _inStart && made == 0) _midStart = _midEnd;
        return made;
    }
}

/// <summary>
/// 8D: the music travels in a circle round the listener. Each ear hears it a little earlier or later, louder
/// or softer, and duller while it's behind. The bass stays in the middle, where it's felt rather than placed.
/// </summary>
public sealed class OrbitProvider(ISampleProvider source) : ISampleProvider
{
    private readonly int _rate = source.WaveFormat.SampleRate;
    private readonly float[] _delay = new float[256]; // up to 0.65 ms between the ears
    private int _write;
    private double _angle;
    private float _amount; // 0..1, so switching it on and off glides
    private float _low, _dullLeft, _dullRight;

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var on = AudioEffects.Orbit;
        if (!on && _amount <= 0 || WaveFormat.Channels != 2) return read;

        var step = 2 * Math.PI / (AudioEffects.TurnSeconds * _rate);
        var glide = 1f / (_rate * 0.6f);
        var bass = 1 - (float)Math.Exp(-2 * Math.PI * 140 / _rate);
        for (var i = 0; i + 1 < read; i += 2)
        {
            _amount = Math.Clamp(_amount + (on ? glide : -glide), 0, 1);
            float left = buffer[offset + i], right = buffer[offset + i + 1];
            var mid = (left + right) * 0.5f;
            var side = (left - right) * 0.5f;
            _low += (mid - _low) * bass;
            var moving = mid - _low;

            _delay[_write] = moving;
            var pan = (float)Math.Sin(_angle);    // -1 left, 1 right
            var front = (float)Math.Cos(_angle);  // 1 in front, -1 behind
            _angle += step;
            if (_angle > 2 * Math.PI) _angle -= 2 * Math.PI;

            var late = 0.00062f * _rate * Math.Abs(pan);
            float near = moving, far = Delayed(late);
            var toLeft = pan < 0 ? near : far;
            var toRight = pan < 0 ? far : near;
            var place = (pan * 0.86 + 1) * Math.PI / 4;
            var gainLeft = (float)Math.Cos(place) * 1.36f;
            var gainRight = (float)Math.Sin(place) * 1.36f;

            // Behind the head, highs are shaded.
            var shade = 0.55f + 0.45f * Math.Clamp(front + 0.6f, 0, 1);
            _dullLeft += (toLeft - _dullLeft) * shade;
            _dullRight += (toRight - _dullRight) * shade;

            var outLeft = _low + _dullLeft * gainLeft + side * 0.35f;
            var outRight = _low + _dullRight * gainRight - side * 0.35f;
            buffer[offset + i] = left + (outLeft * 0.92f - left) * _amount;
            buffer[offset + i + 1] = right + (outRight * 0.92f - right) * _amount;
            _write = (_write + 1) & 255;
        }
        return read;
    }

    private float Delayed(float frames)
    {
        var whole = (int)frames;
        var t = frames - whole;
        var a = _delay[(_write - whole) & 255];
        var b = _delay[(_write - whole - 1) & 255];
        return a + (b - a) * t;
    }
}

/// <summary>
/// Every song at the same loudness (Settings, Playback): turned up or down by what this one is off by. A song
/// that isn't known yet starts as it is and glides to its place once it has been measured.
/// </summary>
public sealed class LevelProvider(ISampleProvider source) : ISampleProvider
{
    private const double MostUp = 9, MostDown = 24; // dB
    private double _lufs = double.NaN;
    private float _gain = -1;

    public WaveFormat WaveFormat => source.WaveFormat;

    /// <summary>The playing song's loudness; null while it isn't known.</summary>
    public double? Lufs
    {
        get { var v = Volatile.Read(ref _lufs); return double.IsNaN(v) ? null : v; }
        set => Volatile.Write(ref _lufs, value ?? double.NaN);
    }

    /// <summary>What's done to it, in dB.</summary>
    public double Change => AudioEffects.Level && Lufs is { } lufs ? Math.Clamp(AudioEffects.LevelTarget - lufs, -MostDown, MostUp) : 0;

    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var to = (float)Math.Pow(10, Change / 20);
        if (_gain < 0) _gain = to; // the first moment: start right there
        if (_gain == to)
        {
            if (to != 1) for (var i = 0; i < read; i++) buffer[offset + i] *= to;
            return read;
        }
        var channels = WaveFormat.Channels;
        var ease = 1 - (float)Math.Exp(-1.0 / (WaveFormat.SampleRate * 0.5));
        for (var i = 0; i + channels <= read; i += channels)
        {
            _gain += (to - _gain) * ease;
            for (var c = 0; c < channels; c++) buffer[offset + i + c] *= _gain;
        }
        if (Math.Abs(_gain - to) < 0.0005f) _gain = to;
        return read;
    }
}

/// <summary>
/// A room round the music: its sound goes round eight loops of different lengths that feed each other (a feedback
/// delay network), growing duller and quieter each time, the way echoes do between walls.
/// </summary>
public sealed class ReverbProvider : ISampleProvider
{
    private static readonly double[] LoopMs = [37.3, 41.9, 46.7, 53.1, 59.9, 67.3, 74.1, 82.7];
    private static readonly double[] SmearMs = [4.7, 7.9, 5.3, 8.9]; // two for each ear, so single echoes don't stand out
    private const double Longest = 1.6; // of the sizes below

    private readonly ISampleProvider _source;
    private readonly int _rate;
    private float[][]? _loops, _smears;
    private float[] _waitL = [], _waitR = [];
    private readonly float[] _dull = new float[8], _out = new float[8];
    private int _at;
    private double _sway;
    private float _wet, _lowL, _lowR;
    private bool _ringing;

    private string? _room;
    private int _wait;
    private readonly int[] _length = new int[8], _smear = new int[4];
    private readonly float[] _decay = new float[8];
    private float _soft;

    public ReverbProvider(ISampleProvider source)
    {
        _source = source;
        _rate = source.WaveFormat.SampleRate;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    private void Build(string room)
    {
        _room = room;
        // size, seconds until the echoes are gone, how dull the walls are, and until the first echo
        var (size, seconds, dull, first) = room switch
        {
            "room" => (0.55, 0.9, 0.42, 0.006),
            "space" => (Longest, 6.0, 0.62, 0.032),
            _ => (1.0, 2.6, 0.52, 0.018),
        };
        if (_loops == null)
        {
            _loops = LoopMs.Select(ms => new float[Power((int)(ms * Longest * _rate / 1000) + 64)]).ToArray();
            _smears = SmearMs.Select(ms => new float[Power((int)(ms * _rate / 1000) + 8)]).ToArray();
            _waitL = new float[Power(_rate / 20)];
            _waitR = new float[_waitL.Length];
        }
        _wait = (int)(first * _rate);
        for (var i = 0; i < 8; i++)
        {
            _length[i] = (int)(LoopMs[i] * size * _rate / 1000) | 1;
            _decay[i] = (float)Math.Pow(10, -3.0 * _length[i] / _rate / seconds);
        }
        for (var i = 0; i < 4; i++) _smear[i] = (int)(SmearMs[i] * _rate / 1000) | 1;
        _soft = (float)(1 - dull);
    }

    private static int Power(int n) => (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)n);

    public int Read(float[] buffer, int offset, int count)
    {
        var read = _source.Read(buffer, offset, count);
        var to = (float)AudioEffects.Reverb;
        if (to <= 0 && !_ringing || WaveFormat.Channels != 2) return read;
        var room = AudioEffects.Room;
        if (_room != room) Build(room);
        _ringing = true;

        var ease = 1 - (float)Math.Exp(-1.0 / (_rate * 0.12));
        var cut = 1 - (float)Math.Exp(-2 * Math.PI * 130 / _rate); // the bass stays out of it, or it all turns to mud
        var loops = _loops!;
        var step = 2 * Math.PI * 0.7 / _rate;
        var mask = _waitL.Length - 1;
        for (var i = 0; i + 1 < read; i += 2)
        {
            _wet += (to - _wet) * ease;
            float left = buffer[offset + i], right = buffer[offset + i + 1];
            _lowL += (left - _lowL) * cut;
            _lowR += (right - _lowR) * cut;
            _waitL[_at & mask] = left - _lowL;
            _waitR[_at & mask] = right - _lowR;
            var a = Smear(1, Smear(0, _waitL[(_at - _wait) & mask]));
            var b = Smear(3, Smear(2, _waitR[(_at - _wait) & mask]));

            // Two of the loops sway by a hair, so the echoes never ring at one note.
            _sway += step;
            var sway = (float)(Math.Sin(_sway) * 6 + 7);
            float sum = 0;
            for (var k = 0; k < 8; k++)
            {
                var loop = loops[k];
                var m = loop.Length - 1;
                float heard;
                if (k is 2 or 5)
                {
                    var back = _length[k] + (k == 2 ? sway : 14 - sway);
                    var whole = (int)back;
                    var t = back - whole;
                    heard = loop[(_at - whole) & m] * (1 - t) + loop[(_at - whole - 1) & m] * t;
                }
                else heard = loop[(_at - _length[k]) & m];
                _dull[k] += (heard - _dull[k]) * _soft;
                sum += _out[k] = _dull[k] * _decay[k];
            }
            sum *= 0.25f;
            for (var k = 0; k < 8; k++) loops[k][_at & (loops[k].Length - 1)] = (k % 2 == 0 ? a : b) * 0.5f + _out[k] - sum;

            var wetL = (_out[0] - _out[2] + _out[4] - _out[6]) * 0.9f + _out[1] * 0.25f;
            var wetR = (_out[1] - _out[3] + _out[5] - _out[7]) * 0.9f + _out[0] * 0.25f;
            var dry = 1 - _wet * 0.35f;
            buffer[offset + i] = left * dry + wetL * _wet * 1.5f;
            buffer[offset + i + 1] = right * dry + wetR * _wet * 1.5f;
            _at++;
        }
        if (_sway > 2 * Math.PI) _sway -= 2 * Math.PI;
        if (to <= 0 && _wet < 0.0005f)
        {
            // Switched off and faded out: the loops are emptied, and the sound passes by untouched again.
            foreach (var loop in loops) Array.Clear(loop);
            foreach (var s in _smears!) Array.Clear(s);
            Array.Clear(_waitL);
            Array.Clear(_waitR);
            Array.Clear(_dull);
            _wet = 0;
            _ringing = false;
        }
        return read;
    }

    /// <summary>Spreads each sound out a little without changing its tone (an all-pass filter).</summary>
    private float Smear(int which, float x)
    {
        var line = _smears![which];
        var m = line.Length - 1;
        var old = line[(_at - _smear[which]) & m];
        var y = old - 0.62f * x;
        line[_at & m] = x + 0.62f * y;
        return y;
    }
}

/// <summary>
/// The last stop: keeps the loudest moments under full scale without being heard. It looks 3 ms ahead, so the
/// sound is already turned down by the time a peak comes out, and lets go slowly. With nothing switched on that
/// could get too loud (<see cref="AudioEffects.MayPeak"/>) the sound goes through as it is.
/// </summary>
public sealed class LimiterProvider : ISampleProvider
{
    private const float Ceiling = 0.985f;
    private readonly ISampleProvider _source;
    private readonly int _channels, _ahead;
    private readonly float[] _line;     // the sound, held back
    private readonly float[] _steps;    // the last `_ahead` gains, averaged so the gain ramps instead of jumping
    private readonly long[] _when;      // the lowest gain coming up: those that may still be it, lowest first
    private readonly float[] _lowest;
    private int _first, _count, _at;
    private long _now;
    private float _held = 1;
    private double _sum;
    private readonly float _release;
    private float _most = 1;

    public LimiterProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        _ahead = Math.Max(64, source.WaveFormat.SampleRate * 3 / 1000);
        _line = new float[_ahead * _channels];
        _steps = new float[_ahead];
        Array.Fill(_steps, 1f);
        _sum = _ahead;
        _when = new long[_ahead + 1];
        _lowest = new float[_ahead + 1];
        _release = 1 - (float)Math.Exp(-1.0 / (source.WaveFormat.SampleRate * 0.12));
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    /// <summary>The most it turned anything down since this was last asked, in dB (0: not at all).</summary>
    public double TakeReduction()
    {
        var most = Interlocked.Exchange(ref _most, 1f);
        return most < 1 ? 20 * Math.Log10(most) : 0;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var read = _source.Read(buffer, offset, count);
        var on = AudioEffects.MayPeak;
        var most = 1f;
        for (var i = 0; i + _channels <= read; i += _channels)
        {
            float peak = 0;
            for (var c = 0; c < _channels; c++) peak = Math.Max(peak, Math.Abs(buffer[offset + i + c]));
            var want = on && peak > Ceiling ? Ceiling / peak : 1f;

            // The lowest of the last `_ahead` wants.
            while (_count > 0 && _lowest[(_first + _count - 1) % _lowest.Length] >= want) _count--;
            var slot = (_first + _count++) % _lowest.Length;
            _lowest[slot] = want;
            _when[slot] = _now;
            if (_when[_first] <= _now - _ahead)
            {
                _first = (_first + 1) % _lowest.Length;
                _count--;
            }
            var low = _lowest[_first];
            _held = low < _held ? low : Math.Min(1, _held + (low - _held) * _release + 1e-7f);
            _sum += _held - _steps[_at];
            _steps[_at] = _held;
            var gain = (float)Math.Min(1, _sum / _ahead);
            if (gain > 0.99999f) gain = 1;
            most = Math.Min(most, gain);

            // In with the newest, out with the oldest.
            var next = _at + 1 == _ahead ? 0 : _at + 1;
            for (var c = 0; c < _channels; c++)
            {
                _line[_at * _channels + c] = buffer[offset + i + c];
                buffer[offset + i + c] = _line[next * _channels + c] * gain;
            }
            _at = next;
            _now++;
        }
        if (most < _most) _most = most;
        return read;
    }
}
