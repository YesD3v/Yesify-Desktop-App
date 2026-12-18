// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;

namespace Yesify.Services;

/// <summary>
/// One song's audio file, in memory, filling in as it downloads. Playback starts on the first part while
/// the rest arrives: a reader that gets ahead of the download waits for it. Nothing is written to disk
/// unless the cache keeps the song.
/// </summary>
public sealed class SongBuffer
{
    private readonly byte[] _data;
    private readonly object _gate = new();
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _have;
    private Exception? _error;

    /// <param name="seconds">How long the song is (0 if unknown).</param>
    public SongBuffer(string videoId, long length, string extension, double seconds = 0)
    {
        VideoId = videoId;
        Extension = extension;
        Seconds = seconds > 1 ? seconds : length / 16000.0; // about 128 kbps
        _data = new byte[length];
    }

    public string VideoId { get; }
    public string Extension { get; }
    public long Length => _data.Length;
    public double Seconds { get; }

    /// <summary>Bytes in one second of music.</summary>
    public double PerSecond => Length / Seconds;

    /// <summary>How fast it's arriving, in bytes a second (0 until that's known).</summary>
    public double Speed { get => Volatile.Read(ref _speed); set => Volatile.Write(ref _speed, value); }
    private double _speed;

    /// <summary>It has started: running dry from here on is a pause in the music.</summary>
    public volatile bool Playing;

    /// <summary>
    /// Whether playing from <paramref name="at"/> can go on to the end without catching up with the download:
    /// what's missing arrives (at the speed measured, less a fifth to be safe) before the music gets there.
    /// </summary>
    public bool WillLast(long at)
    {
        var have = Available;
        if (have >= Length) return true;
        return Speed > 0 && (Length - have) / (Speed * 0.8) <= (Length - at) / PerSecond;
    }
    public long Available => Interlocked.Read(ref _have);
    public bool IsComplete => Available == Length;

    /// <summary>Finishes when every byte is in (or the download failed for good).</summary>
    public Task Completion => _done.Task;

    /// <summary>Adds the next bytes, in order.</summary>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        lock (_gate)
        {
            var at = _have;
            var n = (int)Math.Min(bytes.Length, _data.Length - at);
            bytes[..n].CopyTo(_data.AsSpan((int)at));
            Interlocked.Exchange(ref _have, at + n);
            Monitor.PulseAll(_gate);
        }
        if (IsComplete) _done.TrySetResult();
    }

    /// <summary>The bytes so far, to fix up the header before anyone reads it.</summary>
    public Span<byte> Head(int length) => _data.AsSpan(0, (int)Math.Min(length, Available));

    /// <summary>The download gave up: readers waiting for more stop, and the song ends where the data does.</summary>
    public void Fail(Exception error)
    {
        lock (_gate)
        {
            _error ??= error;
            Monitor.PulseAll(_gate);
        }
        _done.TrySetException(error);
        _ = _done.Task.Exception; // it's in the log; not everyone waits for the end
    }

    public bool Failed => _error != null;
    public Exception? Error => _error;

    /// <summary>Writes the finished song to a file (for the cache).</summary>
    public void SaveTo(string path)
    {
        if (!IsComplete) throw new InvalidOperationException("The song hasn't finished downloading.");
        File.WriteAllBytes(path, _data);
    }

    /// <summary>A reader of its own (each decoder gets one); <paramref name="closed"/> stops a wait at once.</summary>
    public Stream OpenRead(CancellationToken closed) => new View(this, closed);

    /// <summary>
    /// Waits until the bytes up to <paramref name="end"/> are in. False if they never will be (the download
    /// failed, or the reader was closed); waits at most <paramref name="limit"/>.
    /// </summary>
    private bool WaitFor(long end, CancellationToken closed, TimeSpan limit)
    {
        var until = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        lock (_gate)
        {
            while (_have < end)
            {
                if (_error != null || closed.IsCancellationRequested) return false;
                var left = until - Environment.TickCount64;
                if (left <= 0) return false;
                Monitor.Wait(_gate, (int)Math.Min(left, 100)); // and look at `closed` now and then
            }
            return true;
        }
    }

    private sealed class View(SongBuffer song, CancellationToken closed) : Stream
    {
        // Media Foundation reads the end of an MP4 when it opens one, looking for an index that YouTube's
        // files don't have (theirs sits at the start). Before the end has arrived, answering those reads with
        // zeros ("no index here") lets the song start at once instead of after the whole download. It only
        // applies while decoding is still far from the end; once it gets there, the real bytes are read.
        private const long EndWindow = 256 * 1024;
        private long _position;
        private long _furthest;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => song.Length;
        public override long Position { get => _position; set => _position = Math.Clamp(value, 0, song.Length); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var length = song.Length;
            if (_position >= length || buffer.Length == 0) return 0;
            var want = (int)Math.Min(buffer.Length, length - _position);

            if (_position + want > song.Available)
            {
                var probe = _position >= song.Available && _position >= length - EndWindow && _furthest < length - 2 * EndWindow;
                if (probe)
                {
                    buffer[..want].Clear();
                    _position += want;
                    return want;
                }
                // (Media Foundation asks for 256 KB at a time and takes anything less for the end of the file, so it
                // can't be handed what's there so far.)
                // Caught up with the download. Once playing, wait for a few seconds of music rather than the next
                // crumb: one short pause instead of many. A long stall, or a failed download: hand over what
                // there is, then end.
                var until = _position + want;
                if (song.Playing && !song.WillLast(_position)) until = Math.Min(length, until + (long)(song.PerSecond * 8));
                if (!song.WaitFor(until, closed, TimeSpan.FromSeconds(60)))
                    want = (int)Math.Max(0, Math.Min(want, song.Available - _position));
                if (want == 0) return 0;
            }

            song._data.AsSpan((int)_position, want).CopyTo(buffer);
            _position += want;
            if (_position < length - EndWindow) _furthest = Math.Max(_furthest, _position);
            return want;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => song.Length + offset,
            };
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
