// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Yesify.Services;

/// <summary>
/// YouTube's fragmented MP4 audio sometimes carries an edit list (moov/trak/edts) that trims ~36 ms of
/// encoder priming. Windows Media Foundation mishandles edit lists in fragmented files and decodes
/// zero samples, so the song "ends" instantly. Renaming the box to "free" (same size, nothing moves)
/// makes every file decode; the only cost is those 36 ms of silence.
/// </summary>
public static class Mp4Fixer
{
    public static void RemoveEditList(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            // The moov box sits in the first few KB of these files.
            var head = new byte[(int)Math.Min(fs.Length, 64 * 1024)];
            fs.ReadExactly(head);
            if (EditList(head) is not { } at) return;
            fs.Position = at + 4;
            fs.Write("free"u8);
        }
        catch
        {
            // Not an MP4 (e.g. WebM fallback) or the file is in use: leave it alone.
        }
    }

    /// <summary>The same, on the start of a song still in memory (before anything decodes it).</summary>
    public static void RemoveEditList(Span<byte> head)
    {
        try
        {
            var copy = head[..Math.Min(head.Length, 64 * 1024)].ToArray();
            if (EditList(copy) is { } at) "free"u8.CopyTo(head[(at + 4)..]);
        }
        catch { /* not an MP4 */ }
    }

    /// <summary>Where moov/trak/edts starts, if there is one.</summary>
    private static int? EditList(byte[] head)
    {
        var moov = Find(head, 0, head.Length, "moov");
        if (moov < 0) return null;
        var trak = Find(head, moov + 8, End(head, moov), "trak");
        if (trak < 0) return null;
        var edts = Find(head, trak + 8, End(head, trak), "edts");
        return edts < 0 ? null : edts;
    }

    private static int End(byte[] d, int box) =>
        (int)Math.Min(d.Length, box + BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(box)));

    private static int Find(byte[] d, int start, int end, string type)
    {
        for (var i = start; i + 8 <= end;)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(i));
            if (size < 8) return -1;
            if (Encoding.ASCII.GetString(d, i + 4, 4) == type) return i;
            i += (int)Math.Min(size, int.MaxValue - i);
        }
        return -1;
    }
}
