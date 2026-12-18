// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Yesify.Services;

/// <summary>
/// Two background colors from an album cover (top-left and bottom-right halves), favoring vivid pixels
/// and kept dark enough for white text.
/// </summary>
public static class CoverColors
{
    public static readonly (Color A, Color B) Fallback = (Color.FromRgb(0x26, 0x26, 0x2C), Color.FromRgb(0x14, 0x14, 0x18));

    private static readonly Dictionary<string, (Color, Color)> Cache = new();
    private static readonly Dictionary<string, Backdrop> BackdropCache = new();

    /// <summary>For the glass background: a tiny decode of the artwork (stretched, it reads as a blur) plus vivid colors.</summary>
    /// <param name="Main">The cover's main color (null: black and white, or no cover).</param>
    /// <param name="Grey">The cover's brightness, small and contrast stretched, for the Halftone look's dots.</param>
    public sealed record Backdrop(ImageSource? Image, Color A, Color B, Color C, Color? Main = null, BitmapSource? Grey = null);

    public static async Task<Backdrop> GetBackdropAsync(string? url)
    {
        if (string.IsNullOrEmpty(url)) return new Backdrop(null, Fallback.A, Fallback.B, Fallback.B);
        Task<Backdrop> making;
        lock (BackdropCache)
        {
            if (BackdropCache.TryGetValue(url, out var hit)) return hit;
            // The window, the theme and the visualizer all ask for a new song's: worked out once for all of them.
            if (!BackdropMaking.TryGetValue(url, out making!)) BackdropMaking[url] = making = MakeBackdropAsync(url);
        }
        try { return await making; }
        finally { lock (BackdropCache) BackdropMaking.Remove(url); }
    }

    private static readonly Dictionary<string, Task<Backdrop>> BackdropMaking = new();

    private static async Task<Backdrop> MakeBackdropAsync(string url)
    {
        try
        {
            var bytes = await ReadAsync(url);
            var result = await Task.Run(() =>
            {
                using var busy = Log.Busy("cover colors");
                var (pixels, w, h) = Decode(bytes, 48);
                var (a, b, all) = Average(pixels, w, h);
                return new Backdrop(BlurredImage(bytes, 64), Tune(a, vivid: true), Tune(b, vivid: true), Tune(all, vivid: true),
                                    MainColor(pixels, w, h), GreyImage(bytes, 64));
            });
            lock (BackdropCache)
            {
                if (BackdropCache.Count > 40) BackdropCache.Clear();
                BackdropCache[url] = result;
            }
            return result;
        }
        catch
        {
            return new Backdrop(null, Fallback.A, Fallback.B, Fallback.B);
        }
    }

    public static async Task<(Color A, Color B)> GetAsync(string? url)
    {
        if (string.IsNullOrEmpty(url)) return Fallback;
        lock (Cache)
            if (Cache.TryGetValue(url, out var hit)) return hit;

        try
        {
            var bytes = await ReadAsync(url);
            var colors = await Task.Run(() => Extract(bytes));
            lock (Cache)
            {
                if (Cache.Count > 200) Cache.Clear();
                Cache[url] = colors;
            }
            return colors;
        }
        catch
        {
            return Fallback;
        }
    }

    /// <summary>A cover's bytes: from the web, or a file (mix covers, playlists' own covers).</summary>
    private static Task<byte[]> ReadAsync(string url) => AsyncImage.BytesAsync(url);

    private static (Color, Color) Extract(byte[] bytes)
    {
        var (px, w, h) = Decode(bytes, 24);
        var (a, b, _) = Average(px, w, h);
        return (Tune(a, vivid: false), Tune(b, vivid: false));
    }

    private static BitmapSource DecodeImage(byte[] bytes, int width) => AsyncImage.Decode(new MemoryStream(bytes), width);

    /// <summary>
    /// The backdrop picture, blurred here once (a tiny image, so it's instant). It used to be blurred live by
    /// two full-window blur effects, redrawn on every frame of each 800 ms cross-fade between songs.
    /// </summary>
    private static BitmapSource BlurredImage(byte[] bytes, int width)
    {
        var (px, w, h) = Decode(bytes, width);
        // Three box passes each way approximate a Gaussian (sigma about 1.4 px here, ~30 px on screen).
        for (var pass = 0; pass < 3; pass++)
        {
            BoxBlur(px, w, h, horizontal: true);
            BoxBlur(px, w, h, horizontal: false);
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        bmp.Freeze();
        return bmp;
    }

    private static void BoxBlur(byte[] px, int w, int h, bool horizontal)
    {
        const int r = 1;
        int lines = horizontal ? h : w, len = horizontal ? w : h;
        var line = new int[len * 4];
        for (var l = 0; l < lines; l++)
        {
            int Index(int k) => (horizontal ? l * w + k : k * w + l) * 4;
            for (var k = 0; k < len; k++)
                for (var c = 0; c < 4; c++) line[k * 4 + c] = px[Index(k) + c];
            for (var k = 0; k < len; k++)
            {
                for (var c = 0; c < 4; c++)
                {
                    var sum = 0;
                    for (var d = -r; d <= r; d++) sum += line[Math.Clamp(k + d, 0, len - 1) * 4 + c]; // edges clamp
                    px[Index(k) + c] = (byte)(sum / (2 * r + 1));
                }
            }
        }
    }

    /// <summary>
    /// The color a cover is mostly about: the range of hues with the most vivid pixels, averaged. (The plain
    /// average of a red and blue cover would be a purple that isn't in it.) Null when it's black and white.
    /// </summary>
    internal static Color? MainColor(byte[] px, int w, int h)
    {
        const int n = 36; // 10 degrees each
        var bins = new double[n, 4]; // r, g, b, weight
        for (var i = 0; i + 3 < w * h * 4; i += 4)
        {
            double b = px[i], g = px[i + 1], r = px[i + 2];
            var chroma = (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))) / 255;
            if (chroma < 0.12) continue;
            RgbToHsl(r / 255, g / 255, b / 255, out var hue, out _, out _);
            var k = Math.Min(n - 1, (int)(hue * n));
            var weight = chroma * chroma;
            bins[k, 0] += r * weight; bins[k, 1] += g * weight; bins[k, 2] += b * weight; bins[k, 3] += weight;
        }
        double At(int k, int c) => bins[(k + n) % n, c];
        double Around(int k, int c) => At(k - 1, c) + At(k, c) + At(k + 1, c);
        var best = Enumerable.Range(0, n).MaxBy(k => Around(k, 3));
        var total = Around(best, 3);
        if (total / Math.Max(1, w * h) < 0.003) return null;
        return Color.FromRgb((byte)(Around(best, 0) / total), (byte)(Around(best, 1) / total), (byte)(Around(best, 2) / total));
    }

    /// <summary>Spreads brightnesses (0..1) over the whole range, ignoring the few darkest and brightest. False (unchanged) for one flat color.</summary>
    internal static bool StretchContrast(double[] lum)
    {
        var sorted = lum.Order().ToArray();
        double lo = sorted[(int)(sorted.Length * 0.03)], hi = sorted[(int)(sorted.Length * 0.97)];
        if (hi - lo < 0.05) return false;
        for (var i = 0; i < lum.Length; i++) lum[i] = Math.Clamp((lum[i] - lo) / (hi - lo), 0, 1);
        return true;
    }

    private static BitmapSource? GreyImage(byte[] bytes, int width)
    {
        var (px, w, h) = Decode(bytes, width);
        var lum = new double[w * h];
        for (var i = 0; i < lum.Length; i++) lum[i] = (0.114 * px[i * 4] + 0.587 * px[i * 4 + 1] + 0.299 * px[i * 4 + 2]) / 255;
        return StretchContrast(lum) ? Grey(lum, w, h) : null;
    }

    private static BitmapSource Grey(double[] lum, int w, int h)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < lum.Length; i++)
        {
            px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = (byte)(lum[i] * 255);
            px[i * 4 + 3] = 255;
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Stands in for a cover's brightness when there's none: a soft glow in the middle.</summary>
    internal static BitmapSource Glow { get; } = Grey(Enumerable.Range(0, 32 * 32).Select(i =>
    {
        double x = (i % 32 + 0.5) / 16 - 1, y = (i / 32 + 0.5) / 16 - 1;
        return Math.Clamp(0.9 - 0.8 * Math.Sqrt(x * x + y * y), 0, 1);
    }).ToArray(), 32, 32);

    /// <summary>
    /// The Halftone look's wash behind a page: the (blurred) cover in one color, fading out down the page.
    /// </summary>
    /// <param name="light">On paper: the dark parts of the cover are inked, like a print.</param>
    internal static BitmapSource Wash(ImageSource? blurred, Color accent, bool light = false)
    {
        const int n = 64;
        var lum = new double[n * n];
        var picture = false;
        if (blurred is BitmapSource { PixelWidth: > 0 } source)
        {
            var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var from = new byte[w * h * 4];
            bgra.CopyPixels(from, w * 4, 0);
            for (var i = 0; i < lum.Length; i++)
            {
                var k = (i / n * h / n * w + i % n * w / n) * 4;
                lum[i] = (0.114 * from[k] + 0.587 * from[k + 1] + 0.299 * from[k + 2]) / 255;
            }
            picture = StretchContrast(lum);
        }
        for (var i = 0; i < lum.Length; i++)
        {
            // Always some light from the top right, so a black (or no) cover doesn't leave the page black.
            double x = (double)(i % n) / n - 0.72, y = (double)(i / n) / n - 0.12;
            var glow = Math.Clamp(1 - 1.5 * Math.Sqrt(x * x + y * y), 0, 1);
            lum[i] = picture ? 0.75 * lum[i] + 0.25 * glow : 0.8 * glow;
        }
        // An accent is light; darkened as it is, it goes grey. So the wash is the accent's hue, deeper.
        var (hue, sat, _) = ToHsl(accent);
        sat = accent.R == accent.G && accent.G == accent.B ? 0 : Math.Clamp(sat * 0.4, 0, 0.42);
        var px = new byte[n * n * 4];
        for (var i = 0; i < lum.Length; i++)
        {
            var down = (double)(i / n) / (n - 1);
            var fade = 1 - Math.Clamp((down - 0.04) / 0.62, 0, 1);
            fade = fade * fade * (3 - 2 * fade);
            var c = light ? FromHsl(hue, Math.Min(1, sat * 1.7), 0.965 - 0.3 * (picture ? 1 - lum[i] : lum[i])) : FromHsl(hue, sat, 0.05 + 0.33 * lum[i]);
            px[i * 4] = c.B;
            px[i * 4 + 1] = c.G;
            px[i * 4 + 2] = c.R;
            px[i * 4 + 3] = (byte)(fade * 225);
        }
        var bmp = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, px, n * 4);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Hue in degrees, saturation and lightness 0..1.</summary>
    internal static (double H, double S, double L) ToHsl(Color c)
    {
        RgbToHsl(c.R / 255.0, c.G / 255.0, c.B / 255.0, out var h, out var s, out var l);
        return (h * 360, s, l);
    }

    internal static Color FromHsl(double hue, double s, double l)
    {
        HslToRgb(hue / 360, s, l, out var r, out var g, out var b);
        return Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    internal static (byte[] Pixels, int W, int H) Decode(byte[] bytes, int width)
    {
        var bgra = new FormatConvertedBitmap(DecodeImage(bytes, width), PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        return (px, w, h);
    }

    /// <summary>Weighted average color of the top-left half, the bottom-right half, and the whole image.</summary>
    private static (double[] A, double[] B, double[] All) Average(byte[] px, int w, int h)
    {
        double[] a = new double[4], b = new double[4], all = new double[4]; // r, g, b, weight
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = (y * w + x) * 4;
            double bl = px[i], g = px[i + 1], r = px[i + 2];
            var max = Math.Max(r, Math.Max(g, bl));
            var min = Math.Min(r, Math.Min(g, bl));
            // Chroma, not relative saturation: a near-black pixel like (2,5,3) isn't "vivid", it's black.
            var sat = (max - min) / 255;
            var weight = 0.15 + sat * sat; // vivid pixels count more than greys and blacks
            var acc = x * h + y * w < w * h ? a : b; // split along the diagonal
            acc[0] += r * weight; acc[1] += g * weight; acc[2] += bl * weight; acc[3] += weight;
            all[0] += r * weight; all[1] += g * weight; all[2] += bl * weight; all[3] += weight;
        }
        return (a, b, all);
    }

    // Average color, nudged more saturated and clamped to a lightness that keeps white text readable.
    private static Color Tune(double[] acc, bool vivid)
    {
        if (acc[3] <= 0) return Fallback.A;
        double r = acc[0] / acc[3] / 255, g = acc[1] / acc[3] / 255, b = acc[2] / acc[3] / 255;
        RgbToHsl(r, g, b, out var hue, out var s, out var l);
        // How colorful the average really is (0 = neutral black/grey). Near-neutral covers stay neutral
        // and dark instead of having a faint tint amplified into e.g. green.
        var chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        var tint = Math.Clamp((chroma - 0.03) / 0.12, 0, 1);
        s = Math.Min(1, s * (vivid ? 1.65 : 1.25) * tint);
        var lMin = vivid ? 0.10 + 0.16 * tint : 0.08 + 0.08 * tint;
        l = vivid ? Math.Clamp(l, lMin, 0.48) : Math.Clamp(l, lMin, 0.38);
        HslToRgb(hue, s, l, out r, out g, out b);
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    private static void RgbToHsl(double r, double g, double b, out double h, out double s, out double l)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2;
        if (max == min) { h = s = 0; return; }
        var d = max - min;
        s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h /= 6;
    }

    private static void HslToRgb(double h, double s, double l, out double r, out double g, out double b)
    {
        if (s == 0) { r = g = b = l; return; }
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        r = Hue(p, q, h + 1.0 / 3);
        g = Hue(p, q, h);
        b = Hue(p, q, h - 1.0 / 3);
    }

    private static double Hue(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        if (t < 1.0 / 6) return p + (q - p) * 6 * t;
        if (t < 1.0 / 2) return q;
        if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
        return p;
    }
}
