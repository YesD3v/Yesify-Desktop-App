// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace Yesify.Services;

/// <summary>YouTube turned every visitor away: it's refusing us for now, not this one song.</summary>
public sealed class YouTubeRefusedException(string message) : Exception(message);

// ---------------------------------------------------------------- finding a song's audio
//
// YouTube gives everyone who asks a "visitor" id, and (seen December 2026) refuses the audio of about half of
// them: the addresses look normal, but every one answers 403. A refused visitor stays refused whatever the
// song, and an accepted one stays accepted. YoutubeExplode keeps its first visitor until the app restarts, so
// an unlucky one broke every song (Tyrrrz/YoutubeExplode#987). So the lookup is done here: a visitor is tried
// on the one file that's needed, swapped for a new one when it's refused, and kept while it works. It's also
// quicker (under a second, against 2.5 s and more). YoutubeExplode still does the videos this can't.
public sealed partial class YouTubeService
{
    private const int MaxVisitors = 8; // all of them unlucky: about 1 in 250
    private const string VisitorAgent = "com.google.android.youtube/20.10.38 (Linux; U; ANDROID 11) gzip";
    private const string LookupAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";

    private readonly SemaphoreSlim _visitorGate = new(1, 1);
    private string? _visitor;
    private YoutubeClient _yt = NewClient();

    /// <summary>No cookies: YouTube hands the same visitor back to whoever returns its cookie.</summary>
    private static HttpClient CookielessClient() => Net.Client(100, new SocketsHttpHandler
    {
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    });

    private static YoutubeClient NewClient() => new(CookielessClient());

    private async Task<string> VisitorAsync(CancellationToken ct)
    {
        if (_visitor is { } known) return known;
        await _visitorGate.WaitAsync(ct); // songs looked up together share one
        try
        {
            if (_visitor is { } other) return other;
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com/sw.js_data");
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.TryAddWithoutValidation("User-Agent", VisitorAgent);
            using var resp = await _media.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (text.StartsWith(")]}'")) text = text[4..];
            var id = (string?)JsonNode.Parse(text)?[0]?[2]?[0]?[0]?[13];
            if (string.IsNullOrWhiteSpace(id)) throw new FormatException("YouTube's visitor data looks different");
            return _visitor = id;
        }
        finally { _visitorGate.Release(); }
    }

    /// <summary>Forgets a refused visitor (unless another song already replaced it).</summary>
    private void DropVisitor(string visitor) => Interlocked.CompareExchange(ref _visitor, null, visitor);

    /// <summary>
    /// A video's audio files, at addresses that were just tried. Null if YouTube won't play the video this
    /// way (age-restricted, made for kids...).
    /// </summary>
    private async Task<List<IStreamInfo>?> LookUpDirectAsync(string videoId, CancellationToken ct)
    {
        string? odd = null; // an answer that may be about the video, or only about the visitor
        for (var i = 1; i <= MaxVisitors; i++)
        {
            var visitor = await VisitorAsync(ct);
            var (status, reason, audio) = await AskPlayerAsync(videoId, visitor, ct);

            if (status is "LOGIN_REQUIRED" && reason?.Contains("age", StringComparison.OrdinalIgnoreCase) == true) return null;
            if (status == "OK" && audio.Count == 0) return null;
            if (status == "OK")
            {
                if (await AnswersAsync(PickStream(audio), ct))
                {
                    if (i > 1) Log.Info("youtube", $"{videoId}: visitor {i} was accepted");
                    return audio;
                }
            }
            else if (status is not ("LOGIN_REQUIRED" or "REFUSED"))
            {
                // The same from a second visitor: it's the video.
                if (odd == status) return null;
                odd = status;
            }
            DropVisitor(visitor);
        }
        Log.Warn("youtube", $"{videoId}: YouTube refused {MaxVisitors} visitors in a row");
        throw new YouTubeRefusedException("YouTube refused every visitor");
    }

    private async Task<(string Status, string? Reason, List<IStreamInfo> Audio)> AskPlayerAsync(string videoId, string visitor, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["videoId"] = videoId,
            ["contentCheckOk"] = true,
            ["racyCheckOk"] = true,
            ["context"] = new JsonObject
            {
                ["client"] = new JsonObject
                {
                    ["clientName"] = "VISIONOS", ["clientVersion"] = "1.02",
                    ["deviceMake"] = "Apple", ["deviceModel"] = "RealityDevice17,1",
                    ["osName"] = "visionOS", ["osVersion"] = "26.5.23O471",
                    ["visitorData"] = visitor, ["hl"] = "en", ["gl"] = "US", ["utcOffsetMinutes"] = 0,
                },
            },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/player?prettyPrint=false")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("User-Agent", LookupAgent);
        using var resp = await _media.SendAsync(req, ct);
        if ((int)resp.StatusCode is 403 or 429) return ("REFUSED", null, []);
        resp.EnsureSuccessStatusCode();

        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
        var status = (string?)json?["playabilityStatus"]?["status"] ?? "EMPTY";
        LearnLoudness(videoId, json);
        var audio = new List<IStreamInfo>();
        foreach (var f in json?["streamingData"]?["adaptiveFormats"]?.AsArray() ?? [])
        {
            // Not the loudness-normalized twins, nor dubbed versions.
            if ((string?)f?["url"] is not { } url || (string?)f["mimeType"] is not { } mime || !mime.StartsWith("audio/")) continue;
            if ((bool?)f["isDrc"] == true || (bool?)f["audioTrack"]?["audioIsDefault"] == false) continue;
            if (!long.TryParse((string?)f["contentLength"], out var length) || length <= 0) continue;
            var codec = mime.Split('"') is { Length: > 1 } parts ? parts[1] : "";
            audio.Add(new AudioOnlyStreamInfo(url, new Container(mime[6..].Split(';')[0]), new FileSize(length),
                new Bitrate((long?)f["bitrate"] ?? 0), codec, null, null));
        }
        return (status, (string?)json?["playabilityStatus"]?["reason"], audio);
    }

    /// <summary>YouTube measures every song: kept for playing them all at the same loudness.</summary>
    private static void LearnLoudness(string videoId, JsonNode? json)
    {
        try
        {
            if ((double?)json?["playerConfig"]?["audioConfig"]?["trackAbsoluteLoudnessLkfs"] is { } lufs) Loudness.Learn(videoId, lufs);
            else if ((double?)json?["playerConfig"]?["audioConfig"]?["loudnessDb"] is { } over) Loudness.Learn(videoId, over - 14);
        }
        catch { /* measured here instead, if it's needed */ }
    }

    /// <summary>Whether an address really serves its file. Its end is asked for: refused ones do give the start.</summary>
    private async Task<bool> AnswersAsync(IStreamInfo stream, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, stream.Url);
        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(stream.Size.Bytes - 2, stream.Size.Bytes - 1);
        using var resp = await _media.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        return (int)resp.StatusCode == 206;
    }

    /// <summary>YoutubeExplode's lookup, for what the direct one can't do. It gets a new visitor after a failure.</summary>
    private async Task<List<IStreamInfo>> LookUpWithLibraryAsync(string videoId, CancellationToken ct)
    {
        var client = _yt;
        try
        {
            var manifest = await client.Videos.Streams.GetManifestAsync(videoId, ct);
            return manifest.GetAudioOnlyStreams().ToList<IStreamInfo>();
        }
        catch
        {
            Interlocked.CompareExchange(ref _yt, NewClient(), client); // searches may still be using the old one
            throw;
        }
    }
}
