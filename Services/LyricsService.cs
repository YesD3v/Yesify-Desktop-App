// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yesify.Models;

namespace Yesify.Services;

/// <summary>
/// Synced lyrics, matched to the exact length of the audio being played (a different version, like a
/// radio edit or a video with an intro, has different timing):
/// <list type="number">
/// <item>NetEase Cloud Music's public lyrics, which time every word ("yrc"), for a perfect word-by-word sweep;</item>
/// <item>LRCLIB (https://lrclib.net), a free open database, timed per line (word timing is then estimated);</item>
/// <item>unsynced lyrics as a last resort.</item>
/// </list>
/// </summary>
public sealed partial class LyricsService
{
    /// <summary>How far a lyrics version's length may be from the audio's and still line up.</summary>
    private static readonly TimeSpan LengthTolerance = TimeSpan.FromSeconds(3);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public LyricsService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Yesify/1.0");
    }

    /// <param name="audioDuration">Length of the actual audio file; lyrics must match it to be in sync.</param>
    public async Task<List<LyricLine>> GetAsync(Track track, TimeSpan audioDuration, CancellationToken ct)
    {
        var duration = audioDuration > TimeSpan.Zero ? audioDuration : track.Duration;

        // Ask both at once; either may be down or have nothing.
        var netEaseTask = Quietly(() => GetNetEaseAsync(track, duration, ct), (null, null, TimeSpan.MaxValue));
        var lrclibTask = Quietly(() => GetLrclibAsync(track, duration, ct), []);
        await Task.WhenAll(netEaseTask, lrclibTask);
        ct.ThrowIfCancellationRequested();
        var (words, lines, lengthDiff) = netEaseTask.Result;
        var lrclib = lrclibTask.Result;
        var lrclibSynced = lrclib.Any(l => l.Time != null);

        // Word timing is unforgiving: only use it when NetEase's version is the same length as our audio
        // (within 1 s).
        if (words is { Count: > 0 } && lengthDiff <= TimeSpan.FromSeconds(1)) return Clean(words);

        if (lrclibSynced) return Clean(lrclib);
        if (lines is { Count: > 0 }) return Clean(lines); // line-timed beats unsynced
        return Clean(lrclib);
    }

    // ---------------------------------------------------------------- tidying up

    // Lyric sites leave their own notes in the text. None of it is sung, so none of it is shown:
    // a whole line that is a tag ("[Verse 1: Common]", "<Sample: ...>"),
    [GeneratedRegex(@"^\s*[\[<{\u3010].*[\]>}\u3011]\s*$")]
    private static partial Regex TagLine();

    // a section or credit label ("Intro: Chance The Rapper", "(Verse 2: Jamie Foxx)", "Producers:..."),
    [GeneratedRegex(@"^\s*\(?\s*(intro|outro|verse|chorus|pre-?chorus|post-?chorus|hook|bridge|refrain|interlude|skit|break|instrumental|samples?|interpolations?|spoken|producers?|writers?|composers?|lyricists?|arrangers?|engineers?|vocals?|produced by|written by|composed by|arranged by|mixed by|mastered by|recorded by|lyrics by|music by|published by)\b[^:\uFF1A]{0,40}[:\uFF1A].*$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelLine();

    // a bare section name, maybe with who sings it ("Verse 2 (Kanye West)", "Chorus"),
    [GeneratedRegex(@"^\s*([(\uFF08].*[)\uFF09]\s*)?(intro|outro|verse|chorus|pre-?chorus|post-?chorus|hook|bridge|refrain|interlude)\s*\d*\s*(repeats?\s*\d*\s*x?\d*)?\s*([(\uFF08].*[)\uFF09])?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SectionLine();

    // a sampled song credited on its own line ("Expensive Shit（2017）—K$upreme"),
    [GeneratedRegex(@"^.{1,80}[(（]\d{4}[)）]\s*[—–-]\s*.{1,60}$")]
    private static partial Regex SampleCredit();

    // a production note in parentheses ("(M.I.A. Sample)", "(T.I. Adlibs)", "(Repeat 2x)"),
    [GeneratedRegex(@"^\s*[(\uFF08](?=[^)\uFF09]*\b(samples?|adlibs?|ad-libs?|repeats?|\d+x|x\d+|instrumental|interpolations?|skit|spoken|intro|outro|verse|chorus|hook|bridge)\b)[^)\uFF09]*[)\uFF09]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex NoteLine();

    // who sings next, in brackets ("(Kanye West (John Legend):)"),
    [GeneratedRegex(@"^\s*\(.*[:\uFF1A]\s*\)\s*$")]
    private static partial Regex SpeakerLine();

    // initials in front of a line ("K/S:Throw your hands"),
    [GeneratedRegex(@"^\s*[A-Z]{1,2}(/[A-Z]{1,2})*[:\uFF1A]\s*(?=\S)")]
    private static partial Regex SpeakerPrefix();

    // and notes inside a line ("[?]", "[x2]").
    [GeneratedRegex(@"\s*[\[\u3010][^\]\u3011]*[\]\u3011]")]
    private static partial Regex InlineTag();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    private static List<LyricLine> Clean(List<LyricLine> lines)
    {
        var result = new List<LyricLine>(lines.Count);
        foreach (var line in lines)
        {
            if (line.IsBreak)
            {
                result.Add(line);
                continue;
            }
            var text = WebUtility.HtmlDecode(line.Text);
            if (TagLine().IsMatch(text) || LabelLine().IsMatch(text) || SpeakerLine().IsMatch(text) || SectionLine().IsMatch(text) || SampleCredit().IsMatch(text) || NoteLine().IsMatch(text)) continue;

            var tidy = Spaces().Replace(InlineTag().Replace(SpeakerPrefix().Replace(text, ""), "").Replace("()", ""), " ").Trim();
            if (tidy == line.Text)
            {
                result.Add(line);
                continue;
            }
            if (tidy.Length == 0 && line.Text.Trim().Length > 0) continue; // nothing left but notes
            result.Add(line with { Text = tidy, Words = CleanWords(line.Words) });
        }

        for (var i = 0; i < result.Count; i++) result[i] = SplitBackground(result[i]);
        AttachBackgroundLines(result);

        // Unsynced lyrics separate verses with blank lines; removing a header can leave two in a row.
        for (var i = result.Count - 1; i >= 0; i--)
        {
            var blank = result[i] is { IsBreak: false, Time: null } l && l.Text.Length == 0;
            if (blank && (i == 0 || i == result.Count - 1 || result[i - 1] is { Time: null, Text.Length: 0 })) result.RemoveAt(i);
        }
        return result;
    }

    /// <summary>
    /// Words sung in parentheses are a second voice (backing vocals, an ad-lib): they move to their own
    /// smaller line under the main one, keeping their timing so they light up when they're sung. A line
    /// that's all in parentheses stays as it is (there's no main voice to put it under).
    /// </summary>
    private static LyricLine SplitBackground(LyricLine line)
    {
        if (line.IsBreak || !line.Words.Any(w => w.Text.IndexOfAny(Opening) >= 0)) return line;
        var main = new List<LyricWord>();
        var background = new List<LyricWord>();
        var depth = 0;
        bool? startsInside = null; // whether the line starts with the second voice
        foreach (var w in line.Words)
        {
            var opens = w.Text.Count(c => Opening.Contains(c));
            var closes = w.Text.Count(c => Closing.Contains(c));
            var inside = depth > 0 || opens > 0;
            depth = Math.Max(0, depth + opens - closes);
            var text = new string(w.Text.Where(c => !Opening.Contains(c) && !Closing.Contains(c)).ToArray());
            if (text.Trim().Length == 0) continue;
            startsInside ??= inside;
            (inside ? background : main).Add(w with { Text = text, IsBackground = inside });
        }
        if (background.Count == 0) return line with { Words = main }; // only empty parentheses ("（）")
        // All of it in parentheses: kept whole for now; AttachBackgroundLines puts it with a neighbor.
        if (main.Count == 0) return line with { Words = [], BackgroundWords = background };
        return line with { Words = main, BackgroundWords = background, BackgroundFirst = startsInside == true };
    }

    // NetEase writes full-width parentheses.
    private static readonly char[] Opening = ['(', '（'];
    private static readonly char[] Closing = [')', '）'];

    /// <summary>
    /// A line that's all second voice ("(Something like my Jesus piece)") goes under the line before it,
    /// the echo it usually is; at the start of a verse (nothing sung just before) it goes above the line
    /// after it. Only when both already have a second voice does it stay a line of its own (in the
    /// second voice's softer style).
    /// </summary>
    private static void AttachBackgroundLines(List<LyricLine> lines)
    {
        static bool Sung(LyricLine? l) => l is { IsBreak: false, Words.Count: > 0 };
        for (var i = 0; i < lines.Count; i++)
        {
            var cur = lines[i];
            if (cur.IsBreak || cur.Words.Count > 0 || cur.BackgroundWords.Count == 0) continue;
            var prev = i > 0 ? lines[i - 1] : null;
            var next = i + 1 < lines.Count ? lines[i + 1] : null;
            if (Sung(prev) && prev!.BackgroundWords.Count == 0)
            {
                lines[i - 1] = prev with { BackgroundWords = cur.BackgroundWords, BackgroundFirst = false, End = Later(prev.End, cur.End) };
                lines.RemoveAt(i--);
            }
            else if (Sung(next) && next!.BackgroundWords.Count == 0)
            {
                lines[i + 1] = next with { Time = cur.Time, BackgroundWords = cur.BackgroundWords, BackgroundFirst = true };
                lines.RemoveAt(i--);
            }
            else lines[i] = cur with { Words = cur.BackgroundWords, BackgroundWords = [] };
        }

        static TimeSpan? Later(TimeSpan? a, TimeSpan? b) => a == null ? b : b == null ? a : a > b ? a : b;
    }

    /// <summary>The same tidying for a line's words, which keep their timing.</summary>
    private static List<LyricWord> CleanWords(IReadOnlyList<LyricWord> words)
    {
        var result = new List<LyricWord>(words.Count);
        var depth = 0; // inside [ ... ], which can span several words
        var kept = new System.Text.StringBuilder();
        foreach (var w in words)
        {
            kept.Clear();
            foreach (var ch in WebUtility.HtmlDecode(w.Text))
            {
                if (ch is '[' or '\u3010') depth++;
                else if (ch is ']' or '\u3011') depth = Math.Max(0, depth - 1);
                else if (depth == 0) kept.Append(ch);
            }
            var text = kept.ToString();
            if (result.Count == 0) text = SpeakerPrefix().Replace(text, "");
            if (text.Trim().Length == 0 || text.Trim() == "()") continue; // only notes (lone parentheses stay: they mark a second voice)
            result.Add(w with { Text = text });
        }
        return result;
    }

    private static async Task<T> Quietly<T>(Func<Task<T>> work, T fallback)
    {
        try { return await work(); }
        catch (OperationCanceledException) { throw; }
        catch { return fallback; }
    }

    // ---------------------------------------------------------------- LRCLIB

    private async Task<List<LyricLine>> GetLrclibAsync(Track track, TimeSpan duration, CancellationToken ct)
    {
        var artist = track.PrimaryArtist;
        var url = "https://lrclib.net/api/get" +
                  $"?track_name={Uri.EscapeDataString(track.Title)}" +
                  $"&artist_name={Uri.EscapeDataString(artist)}" +
                  (track.Album is { Length: > 0 } and not "YouTube" ? $"&album_name={Uri.EscapeDataString(track.Album)}" : "") +
                  (duration > TimeSpan.Zero ? $"&duration={(int)Math.Round(duration.TotalSeconds)}" : "");

        JsonNode? hit = null;
        using (var resp = await _http.GetAsync(url, ct))
        {
            if (resp.IsSuccessStatusCode)
                hit = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            else if (resp.StatusCode != HttpStatusCode.NotFound)
                resp.EnsureSuccessStatusCode();
        }

        // Exact lookup failed: search, but only accept versions as long as the audio (else they'd drift).
        if (hit == null || ((string?)hit["syncedLyrics"] == null && (string?)hit["plainLyrics"] == null))
        {
            var search = $"https://lrclib.net/api/search?q={Uri.EscapeDataString($"{artist} {CleanTitle(track.Title)}")}";
            var results = (JsonNode.Parse(await _http.GetStringAsync(search, ct))?.AsArray() ?? []).OfType<JsonNode>().ToList();
            bool Fits(JsonNode r) => duration <= TimeSpan.Zero ||
                                     (double?)r["duration"] is { } d && Math.Abs(d - duration.TotalSeconds) <= LengthTolerance.TotalSeconds;
            hit = results.FirstOrDefault(r => (string?)r["syncedLyrics"] != null && Fits(r))
                  ?? results.FirstOrDefault(r => (string?)r["plainLyrics"] != null); // unsynced can't drift
            if (hit != null && !Fits(hit)) hit = new JsonObject { ["plainLyrics"] = (string?)hit["plainLyrics"] };
        }

        if (hit == null) return [];
        if ((string?)hit["syncedLyrics"] is { Length: > 0 } synced) return ParseLrc(synced);
        if ((string?)hit["plainLyrics"] is { Length: > 0 } plain)
            return plain.Split('\n').Select(l => Plain(l.TrimEnd('\r'))).ToList();
        return [];
    }

    // ---------------------------------------------------------------- NetEase (word-timed)

    /// <returns>Word-timed lines if NetEase has them, and/or its line-timed lyrics, for a version matching the audio.</returns>
    private async Task<(List<LyricLine>? Words, List<LyricLine>? Lines, TimeSpan LengthDiff)> GetNetEaseAsync(Track track, TimeSpan duration, CancellationToken ct)
    {
        var title = CleanTitle(track.Title);
        using var search = new HttpRequestMessage(HttpMethod.Post, "https://music.163.com/api/cloudsearch/pc")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["s"] = $"{track.PrimaryArtist} {title}", ["type"] = "1", ["limit"] = "10", ["offset"] = "0",
            }),
        };
        search.Headers.Referrer = new Uri("https://music.163.com");
        using var resp = await _http.SendAsync(search, ct);
        resp.EnsureSuccessStatusCode();
        var songs = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?["result"]?["songs"]?.AsArray();
        if (songs == null) return (null, null, TimeSpan.MaxValue);

        // Same title, same artist, and (crucially) the same length as the audio we're playing.
        var want = Normalize(title);
        var artists = track.Artist.Split(',').Select(a => Normalize(a)).Where(a => a.Length > 0).ToList();
        var match = songs.OfType<JsonNode>()
            .Select(s => (Song: s, Name: Normalize(CleanTitle((string?)s["name"] ?? "")), Ms: (double?)s["dt"] ?? 0,
                          Artists: (s["ar"]?.AsArray() ?? []).Select(a => Normalize((string?)a?["name"] ?? "")).ToList()))
            .Where(x => x.Name == want && x.Artists.Any(a => artists.Any(w => a.Contains(w) || w.Contains(a))))
            .Where(x => duration <= TimeSpan.Zero || Math.Abs(x.Ms - duration.TotalMilliseconds) <= LengthTolerance.TotalMilliseconds)
            .OrderBy(x => Math.Abs(x.Ms - duration.TotalMilliseconds))
            .FirstOrDefault();
        if (match.Song == null) return (null, null, TimeSpan.MaxValue);

        var id = (long?)match.Song["id"];
        using var lyricReq = new HttpRequestMessage(HttpMethod.Get,
            $"https://music.163.com/api/song/lyric/v1?id={id}&cp=false&tv=0&lv=0&rv=0&kv=0&yv=0&ytv=0&yrv=0");
        lyricReq.Headers.Referrer = new Uri("https://music.163.com");
        using var lyricResp = await _http.SendAsync(lyricReq, ct);
        lyricResp.EnsureSuccessStatusCode();
        var lyric = JsonNode.Parse(await lyricResp.Content.ReadAsStringAsync(ct));

        var lrc = (string?)lyric?["lrc"]?["lyric"];
        var words = (string?)lyric?["yrc"]?["lyric"] is { Length: > 0 } yrc ? ParseYrc(yrc, lrc) : null;
        var lines = lrc is { Length: > 0 } ? ParseLrc(StripCredits(lrc)) : null;
        var diff = duration > TimeSpan.Zero ? TimeSpan.FromMilliseconds(Math.Abs(match.Ms - duration.TotalMilliseconds)) : TimeSpan.Zero;
        return (words, lines, diff);
    }

    private static string StripCredits(string lrc) =>
        string.Join('\n', lrc.Split('\n').Where(l => !CreditLine().IsMatch(LrcLine().Match(l.Trim()) is { Success: true } m ? m.Groups[3].Value : "")));

    // Credit lines NetEase adds ("作词 : ...", "Producer: ...").
    [GeneratedRegex(@"^\s*(作词|作曲|编曲|制作人|制作|混音|母带|和声|吉他|贝斯|鼓|弦乐|录音|监制|出品|Lyricist|Composer|Producer|Arranger|Written by|Lyrics by|Music by)\s*[:：]", RegexOptions.IgnoreCase)]
    private static partial Regex CreditLine();

    // "[lineStartMs,lineDurMs](wordStartMs,wordDurMs,0)word (…)word…"
    [GeneratedRegex(@"^\[(\d+),(\d+)\](.*)$")]
    private static partial Regex YrcLine();

    [GeneratedRegex(@"\((\d+),(\d+),-?\d+\)")]
    private static partial Regex YrcWord();

    /// <param name="lrc">NetEase's line-timed text for the same song; used to restore spaces the word data drops.</param>
    private static List<LyricLine> ParseYrc(string yrc, string? lrc)
    {
        var reference = lrc == null ? [] : ParseLrc(lrc).Where(l => l.Time != null && !l.IsBreak).ToList();
        var timed = new List<(TimeSpan Start, TimeSpan End, string Text, List<LyricWord> Words)>();
        foreach (var raw in yrc.Split('\n'))
        {
            var m = YrcLine().Match(raw.Trim());
            if (!m.Success) continue; // JSON metadata lines
            var lineStart = TimeSpan.FromMilliseconds(long.Parse(m.Groups[1].Value));
            var lineEnd = lineStart + TimeSpan.FromMilliseconds(long.Parse(m.Groups[2].Value));
            var body = m.Groups[3].Value;

            var words = new List<LyricWord>();
            var stamps = YrcWord().Matches(body);
            for (var i = 0; i < stamps.Count; i++)
            {
                var from = stamps[i].Index + stamps[i].Length;
                var to = i + 1 < stamps.Count ? stamps[i + 1].Index : body.Length;
                var text = body[from..to];
                if (text.Length == 0) continue;
                var start = TimeSpan.FromMilliseconds(long.Parse(stamps[i].Groups[1].Value));
                words.Add(new LyricWord(text, start, start + TimeSpan.FromMilliseconds(long.Parse(stamps[i].Groups[2].Value))));
            }
            var same = reference.FirstOrDefault(r => Math.Abs((r.Time!.Value - lineStart).TotalMilliseconds) < 1500);
            if (same != null) words = RestoreSpaces(words, same.Text);
            words = CloseHeldPunctuation(words);
            var lineText = string.Concat(words.Select(w => w.Text)).Trim();
            if (lineText.Length == 0 || CreditLine().IsMatch(lineText)) continue;
            timed.Add((lineStart, lineEnd, lineText, words));
        }
        timed.Sort((a, b) => a.Start.CompareTo(b.Start));

        var lines = new List<LyricLine>();
        if (timed.Count > 0 && timed[0].Start > TimeSpan.FromSeconds(4))
            lines.Add(new LyricLine(TimeSpan.Zero, "") { IsBreak = true, End = timed[0].Start }); // intro
        for (var i = 0; i < timed.Count; i++)
        {
            var (start, end, text, words) = timed[i];
            lines.Add(new LyricLine(start, text) { End = end, Words = words, IsWordTimed = true });
            // A long gap before the next line is an instrumental break.
            if (i + 1 < timed.Count && timed[i + 1].Start - end > TimeSpan.FromSeconds(5))
                lines.Add(new LyricLine(end + TimeSpan.FromMilliseconds(500), "") { IsBreak = true, End = timed[i + 1].Start });
        }
        return lines;
    }

    /// <summary>
    /// The word data sometimes holds a punctuation mark for seconds ("All day" + "," for 4.4 s + "n!gga"),
    /// which pushed the rest of the line late and kept the light waiting on a comma. Punctuation isn't
    /// sung: it gets no time, and the words after it in the line move back by what it held.
    /// </summary>
    private static List<LyricWord> CloseHeldPunctuation(List<LyricWord> words)
    {
        var shift = TimeSpan.Zero;
        var result = new List<LyricWord>(words.Count);
        foreach (var w in words)
        {
            var moved = shift > TimeSpan.Zero ? w with { Start = w.Start - shift, End = w.End - shift } : w;
            var held = moved.End - moved.Start;
            if (!moved.Text.Any(char.IsLetterOrDigit) && held > TimeSpan.FromMilliseconds(300))
            {
                shift += held;
                moved = moved with { End = moved.Start };
            }
            result.Add(moved);
        }
        return result;
    }

    /// <summary>
    /// The word data sometimes glues words together ("how" + "to " → "howto") but also legitimately splits
    /// words into syllables. Walk the properly spaced line text alongside the words and take its spacing.
    /// If they don't line up, keep the words as they were.
    /// </summary>
    private static List<LyricWord> RestoreSpaces(List<LyricWord> words, string text)
    {
        var result = new List<LyricWord>(words.Count);
        var p = 0;
        foreach (var w in words)
        {
            var core = w.Text.Trim();
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (string.Compare(text, p, core, 0, core.Length, StringComparison.OrdinalIgnoreCase) != 0) return words;
            p += core.Length;
            var spaced = p < text.Length && char.IsWhiteSpace(text[p]);
            result.Add(w with { Text = spaced ? core + " " : core });
        }
        return result;
    }

    // "Song (feat. X) - Remastered 2011" -> "Song"
    private static string CleanTitle(string title)
    {
        var t = title;
        var dash = t.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0) t = t[..dash];
        var paren = t.IndexOfAny(['(', '[']);
        if (paren > 0) t = t[..paren];
        return t.Trim();
    }

    private static string Normalize(string s) =>
        new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    // ---------------------------------------------------------------- LRC
    [GeneratedRegex(@"^\[(\d+):(\d+(?:\.\d+)?)\](.*)$")]
    private static partial Regex LrcLine();

    // Enhanced LRC word stamps: "<00:12.34>word"
    [GeneratedRegex(@"<(\d+):(\d+(?:\.\d+)?)>")]
    private static partial Regex WordStamp();

    private static TimeSpan Stamp(string min, string sec) =>
        TimeSpan.FromMinutes(int.Parse(min)) + TimeSpan.FromSeconds(double.Parse(sec, CultureInfo.InvariantCulture));

    private static List<LyricLine> ParseLrc(string lrc)
    {
        // First pass: line times, text, and any per-word stamps.
        var raw = new List<(TimeSpan Time, string Text, List<(TimeSpan Start, string Word)>? Stamped)>();
        foreach (var line in lrc.Split('\n'))
        {
            var m = LrcLine().Match(line.Trim());
            if (!m.Success) continue;
            var time = Stamp(m.Groups[1].Value, m.Groups[2].Value);
            var body = m.Groups[3].Value;

            List<(TimeSpan, string)>? stamped = null;
            var stamps = WordStamp().Matches(body);
            if (stamps.Count > 0)
            {
                stamped = [];
                for (var i = 0; i < stamps.Count; i++)
                {
                    var start = stamps[i].Index + stamps[i].Length;
                    var end = i + 1 < stamps.Count ? stamps[i + 1].Index : body.Length;
                    var word = body[start..end];
                    if (word.Trim().Length > 0) stamped.Add((Stamp(stamps[i].Groups[1].Value, stamps[i].Groups[2].Value), word));
                }
                body = WordStamp().Replace(body, "");
            }
            raw.Add((time, body.Trim(), stamped));
        }

        // Second pass: end times, words, and instrumental breaks.
        var lines = new List<LyricLine>();
        if (raw.Count > 0 && raw[0].Time > TimeSpan.FromSeconds(4))
            lines.Add(new LyricLine(TimeSpan.Zero, "") { IsBreak = true, End = raw[0].Time }); // intro

        for (var i = 0; i < raw.Count; i++)
        {
            var (time, text, stamped) = raw[i];
            var next = i + 1 < raw.Count ? raw[i + 1].Time : time + TimeSpan.FromSeconds(6);
            // Empty lines and lines that are only music symbols ("♪") mark instrumental breaks.
            if (text.All(ch => char.IsWhiteSpace(ch) || "♪♫♬♩🎵🎶".Contains(ch)))
            {
                lines.Add(new LyricLine(time, "") { IsBreak = true, End = next });
                continue;
            }
            lines.Add(new LyricLine(time, text) { End = next, Words = stamped != null ? FromStamps(stamped, next) : Spread(text, time, next), IsWordTimed = stamped != null });
        }
        return lines;
    }

    private static List<LyricWord> FromStamps(List<(TimeSpan Start, string Word)> stamped, TimeSpan lineEnd)
    {
        var words = new List<LyricWord>();
        for (var i = 0; i < stamped.Count; i++)
        {
            var end = i + 1 < stamped.Count ? stamped[i + 1].Start : lineEnd;
            words.Add(new LyricWord(stamped[i].Word.TrimStart() + (stamped[i].Word.EndsWith(' ') ? "" : " "), stamped[i].Start, end));
        }
        return words;
    }

    /// <summary>
    /// Without per-word timing, estimate it: a line is sung over roughly its length (~75 ms per character),
    /// never past the next line, and each word gets a share proportional to its length.
    /// </summary>
    private static List<LyricWord> Spread(string text, TimeSpan start, TimeSpan next)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var chars = parts.Sum(p => p.Length + 1);
        var gap = (next - start).TotalSeconds;
        var sung = Math.Min(gap * 0.95, Math.Max(1.2, chars * 0.075 + 0.4));
        var words = new List<LyricWord>();
        var t = start;
        foreach (var p in parts)
        {
            var d = TimeSpan.FromSeconds(sung * (p.Length + 1) / chars);
            words.Add(new LyricWord(p + " ", t, t + d));
            t += d;
        }
        return words;
    }

    /// <summary>Unsynced lyrics: words without timing (never animated).</summary>
    public static LyricLine Plain(string text) =>
        new(null, text) { Words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new LyricWord(w + " ", TimeSpan.Zero, TimeSpan.Zero)).ToList() };
}