// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Yesify.Services;

/// <summary>
/// Draws the covers of Yesify's own mixes: the artist's photo (or a song's cover) as a grid of dots in one
/// color, the Yesify mark in the corner, and the mix's name in big wide letters. Each mix on a page gets its
/// own color, taken from its picture where that has one. The pictures are kept as files next to the cover
/// cache, so they're drawn once and shown everywhere like any other cover.
/// </summary>
public static partial class MixCovers
{
    private const int Version = 5; // goes up when the drawing changes
    private const int Size = 480;
    private const double Sharp = 1.5; // drawn this much finer than Size, so the letters stay crisp at any size
    private const int Dots = 36; // per side

    public static readonly string Dir = Path.Combine(Storage.LocalDir, "mixes");

    // Settings, Covers.
    /// <summary>The picture as dots in one color; off, it's shown in full.</summary>
    public static bool Dotted { get; set; } = true;
    /// <summary>In the background's color: drawn in grey, and colored where it's shown (<see cref="DynamicTint"/>).</summary>
    public static bool Dynamic { get; set; }
    /// <summary>The mix's name on its cover.</summary>
    public static bool Names { get; set; } = true;
    /// <summary>A picture of yours on every mix instead of its own; null for none.</summary>
    public static string? OwnImage { get; set; }
    // Genre cards: dots or a plain color, with the genre's picture and its name or either one.
    public static bool GenreDots { get; set; } = true;
    public static bool GenreIcons { get; set; } = true;
    public static bool GenreNames { get; set; } = true;
    public static bool GenreDynamic { get; set; }

    /// <summary>Everything that changes how a cover comes out, as part of its file's name.</summary>
    private static string StyleKey => $"{Dotted}|{Dynamic}|{Names}" + (OwnImage is { } c && File.Exists(c) ? $"|{c}|{File.GetLastWriteTimeUtc(c).Ticks}" : "");
    private static string GenreKey => $"{GenreDots}|{GenreIcons}|{GenreNames}|{GenreDynamic}" + (L.Code == "en" ? "" : "|" + L.Code);

    private const string DynamicMark = "dyn-"; // how a mix's file that follows the background starts

    /// <summary>Whether the cover at this address follows the background's color.</summary>
    public static bool IsDynamic(string url) =>
        IsOwn(url) ? url.StartsWith(Scheme + "genre", StringComparison.Ordinal) ? GenreDynamic : Dynamic
        : IsDrawn(url) && Path.GetFileName(url).StartsWith(DynamicMark, StringComparison.Ordinal);

    /// <summary>The same mixes' covers again, in the style now picked.</summary>
    public static Task RestyleAsync(IReadOnlyList<HomeItem> items, CancellationToken ct) => FillAsync(items, ct);

    private static bool IsDrawn(string url) => url.StartsWith(Dir, StringComparison.OrdinalIgnoreCase);

    /// <summary>Hues for pictures without a color of their own (and when two would look the same).</summary>
    private static readonly double[] Hues = [198, 52, 232, 342, 152, 28, 276, 8, 96, 310, 176, 72];

    /// <summary>Gives every mix (with a <see cref="HomeItem.CoverText"/>) its cover. A mix without a usable picture gets a soft glow of dots.</summary>
    public static async Task FillAsync(IReadOnlyList<HomeItem> items, CancellationToken ct)
    {
        var mixes = items.Where(i => i.Kind == HomeItemKind.Mix && i.CoverText.Length > 0).ToList();
        if (mixes.Count == 0) return;
        // Each mix's own picture first; songs' covers stand by for when another mix already has that picture
        // (an artist's Daily Mix and Artist Mix), or it's one flat color.
        foreach (var m in mixes)
            if (m.CoverSource == null && m.ImageUrl is { } first && !IsDrawn(first)) m.CoverSource = first;
        var choices = mixes.Select(m => new[] { m.CoverSource }.Concat(m.Tracks?.Select(t => t.ImageUrl) ?? [])
            .OfType<string>().Distinct().Take(5).ToList()).ToList();
        var bytes = new Dictionary<string, byte[]?>();
        var urls = choices.SelectMany(c => c).Distinct().ToList();
        var loaded = await Task.WhenAll(urls.Select(LoadAsync));
        for (var i = 0; i < urls.Count; i++) bytes[urls[i]] = loaded[i];
        ct.ThrowIfCancellationRequested();

        await OnStaThread(() =>
        {
            Directory.CreateDirectory(Dir);
            var used = new List<double>();
            var shown = new HashSet<string>();
            var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < mixes.Count; i++)
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    var picture = new Picture();
                    var source = "";
                    foreach (var url in choices[i].Where(u => !shown.Contains(u)))
                    {
                        var p = Picture.From(bytes[url], Dots);
                        if (!p.HasImage) continue;
                        (picture, source) = (p, url);
                        shown.Add(url);
                        break;
                    }
                    var hue = PickHue(picture, used);
                    var id = $"{Version}|{mixes[i].CoverText}|{source}|{hue:0}|{StyleKey}";
                    var file = Path.Combine(Dir, (Dynamic ? DynamicMark : "") + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(id)))[..20] + ".png");
                    if (!File.Exists(file)) Save(Draw(picture, hue, mixes[i].CoverText), file);
                    made.Add(file);
                    mixes[i].ImageUrl = file;
                }
                catch { /* that mix keeps its picture */ }
            }
            // Covers of mixes from days ago. (Recent ones may still be on a page behind Back.)
            foreach (var old in new DirectoryInfo(Dir).GetFiles("*.png"))
                if (!made.Contains(old.FullName) && old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-3))
                    try { old.Delete(); } catch { /* in use */ }
        });
    }

    /// <summary>The picture's own hue if nothing near it is taken yet, else the next free one. -1 is grey.</summary>
    private static double PickHue(Picture picture, List<double> used)
    {
        bool Free(double hue) => used.All(u => u < 0 || Math.Abs(((hue - u + 540) % 360) - 180) >= 24);
        double pick;
        if (picture.Hue is { } own && Free(own)) pick = own;
        else if (picture.Hue == null && picture.HasImage && !used.Contains(-1)) pick = -1; // one black and white cover per page
        else pick = Hues.Where(Free).Select(h => (double?)h).FirstOrDefault() ?? Hues[used.Count % Hues.Length];
        used.Add(pick);
        return pick;
    }

    // ---------------------------------------------------------------- YouTube's charts and playlists

    private const string Scheme = "yesify-cover:";
    private static readonly SemaphoreSlim Gate = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 4)); // a page of playlists asks for dozens at once
    private static readonly Lazy<YouTubeMusicService> Music = new();

    /// <summary>
    /// An address for a cover Yesify draws itself, usable anywhere a cover's web address is (it's drawn when
    /// it's first shown). A chart shows one of its top songs, redrawn every day; a playlist gets a pattern of
    /// its own.
    /// </summary>
    public static string UrlFor(bool chart, string id, string title) => $"{Scheme}{(chart ? "chart" : "list")}|{id}|{title.Replace('|', ' ')}";

    public static bool IsOwn(string url) => url.StartsWith(Scheme, StringComparison.Ordinal);

    /// <summary>The cover's file, drawn now if it hasn't been yet.</summary>
    public static async Task<string> FileAsync(string url)
    {
        if (url[Scheme.Length..].Split('|', 3) is not [var kind, var id, var title]) throw new ArgumentException("Not a cover address");
        var chart = kind == "chart";
        var name = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{Version}|{url}|{(chart ? DateTime.Now.ToString("yyyyMMdd") : "")}|{(kind == "genre" ? GenreKey : StyleKey)}")))[..20];
        var file = Path.Combine(Dir, name + ".png");
        if (!File.Exists(file))
        {
            // Once, however many tiles ask for it at the same time.
            var making = Making.GetOrAdd(file, _ => new Lazy<Task>(() => MakeAsync(kind, id, title, file)));
            try { await making.Value; }
            finally { Making.TryRemove(file, out _); }
        }
        return file;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task>> Making = new();

    private static async Task MakeAsync(string kind, string id, string title, string file)
    {
        await Gate.WaitAsync();
        try
        {
            if (File.Exists(file)) return;
            Func<BitmapSource> draw;
            if (kind == "genre") draw = () => DrawGenre(title);
            else
            {
                var chart = kind == "chart";
                var seed = SHA1.HashData(Encoding.UTF8.GetBytes(id));
                var picture = chart && await ChartPictureAsync(id, seed[0] % 3) is { HasImage: true } art ? art : Picture.Pattern(chart ? Picture.Bars : seed[1] % 6, seed);
                var hue = (seed[2] * 256 + seed[3]) % 360;
                draw = () => Draw(picture, hue, CoverLines(title, chart));
            }
            await OnStaThread(() =>
            {
                Directory.CreateDirectory(Dir);
                Save(draw(), file);
            });
        }
        finally { Gate.Release(); }
    }

    private static async Task<Picture?> ChartPictureAsync(string id, int rank)
    {
        try
        {
            var songs = (await Music.Value.PlaylistAsync(id, CancellationToken.None, max: 1)).Songs;
            var url = songs.Skip(rank).Concat(songs).Select(t => t.ImageUrl).FirstOrDefault(u => u != null);
            return Picture.From(await LoadAsync(url), Dots);
        }
        catch { return null; }
    }

    /// <summary>A playlist's title as the letters on its cover: on as many lines as makes them biggest.</summary>
    private static string CoverLines(string title, bool chart)
    {
        title = title.ToUpperInvariant().Replace('\n', ' ');
        if (chart) title = title.Replace("LIVE PERFORMANCES", "LIVE").Replace("MUSIC VIDEOS", "VIDEOS").Replace(" - ", " ");
        return BreakLines(title, 4, lines => Math.Min(Math.Min(128, 760.0 / lines.Max(l => l.Length)), 420.0 / lines.Count));
    }

    /// <summary>Breaks a title's first seven words into lines, whichever way lets the letters be biggest.</summary>
    private static string BreakLines(string title, int most, Func<List<string>, double> sizeOf)
    {
        // "&" stays with the word after it, rather than on a line of its own.
        var words = title.Replace("& ", "&\u00A0").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(7).ToList();
        if (words.Count == 0) return title;
        var best = string.Join(' ', words);
        double bestSize = 0;
        for (var breaks = 0; breaks < 1 << (words.Count - 1); breaks++)
        {
            var lines = new List<string> { words[0] };
            for (var i = 1; i < words.Count; i++)
            {
                if ((breaks >> (i - 1) & 1) == 1) lines.Add(words[i]);
                else lines[^1] += " " + words[i];
            }
            if (lines.Count > most) continue;
            var size = sizeOf(lines);
            if (size <= bestSize + 0.5) continue;
            (best, bestSize) = (string.Join('\n', lines), size);
        }
        return best;
    }

    // ---------------------------------------------------------------- drawing

    private static BitmapSource Draw(Picture picture, double hue, string text)
    {
        void Over(DrawingContext dc)
        {
            DrawMark(dc);
            if (Names) DrawText(dc, text);
        }
        if (OwnImage is { } own && File.Exists(own) && Picture.From(File.ReadAllBytes(own), Dots) is { HasImage: true } mine) picture = mine;
        if (Dynamic) hue = -1;
        var photo = Dotted ? null : Photo(picture.Bytes, grey: Dynamic); // (without a picture, a pattern of dots)
        if (photo != null)
            return Render(Size, Size, dc =>
            {
                dc.DrawImage(photo, new Rect(0, 0, Size, Size));
                // Enough shade for the white mark and letters on a bright picture.
                dc.DrawRectangle(Shade(0x66, 0x00, 0, 0.3), null, new Rect(0, 0, Size, Size));
                if (Names) dc.DrawRectangle(Shade(0x00, 0xC8, 0.42, 1), null, new Rect(0, 0, Size, Size));
                Over(dc);
            });
        return Paint(picture.At, Dots, Dots, Size, Size, hue,
            dim: (_, v) => Names ? 1 - 0.62 * Math.Clamp((v - 0.6) / 0.25, 0, 1) : 1, // the dots step back behind the letters
            shade: (_, v) => Names ? 0.55 * Math.Clamp((v - 0.5) / 0.5, 0, 1) : 0,    // and there's a little more depth under them
            Over);
    }

    private static Brush Shade(byte from, byte to, double start, double end) => new LinearGradientBrush(
        [new GradientStop(Color.FromArgb(from, 0, 0, 0), start), new GradientStop(Color.FromArgb(to, 0, 0, 0), end)], new Point(0, 0), new Point(0, 1));

    /// <summary>The square out of a picture, in its own colors or in black and white.</summary>
    private static BitmapSource? Photo(byte[]? bytes, bool grey)
    {
        if (bytes == null) return null;
        try
        {
            BitmapSource image = AsyncImage.Decode(new MemoryStream(bytes), (int)(Size * Sharp * 1.2));
            int w = image.PixelWidth, h = image.PixelHeight, side = Math.Min(w, h);
            image = new CroppedBitmap(image, new Int32Rect((w - side) / 2, (h - side) / 4, side, side));
            if (grey) image = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    /// <summary>A drawing as a picture, finer than its size by <see cref="Sharp"/>.</summary>
    private static BitmapSource Render(int width, int height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen()) draw(dc);
        var bmp = new RenderTargetBitmap((int)(width * Sharp), (int)(height * Sharp), 96 * Sharp, 96 * Sharp, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// A picture made of dots in one color (<paramref name="hue"/>; below 0 is grey), as bright and big as
    /// <paramref name="light"/> says, with <paramref name="over"/> drawn on top. <paramref name="dim"/> fades the
    /// dots and <paramref name="shade"/> darkens everything, by where (0..1 across, 0..1 down).
    /// </summary>
    private static BitmapSource Paint(Func<int, int, double> light, int columns, int rows, int width, int height, double hue,
                                      Func<double, double, double> dim, Func<double, double, double> shade, Action<DrawingContext> over)
        => Render(width, height, dc =>
        {
            dc.DrawImage(DrawDots(light, columns, rows, (int)(width * Sharp), (int)(height * Sharp), hue, dim, shade), new Rect(0, 0, width, height));
            over(dc);
        });

    /// <summary>
    /// The background and its dots, pixel by pixel: many times faster than having WPF draw 1,296 circles,
    /// which matters on a page that shows sixty of these.
    /// </summary>
    private static BitmapSource DrawDots(Func<int, int, double> light, int columns, int rows, int width, int height, double hue,
                                         Func<double, double, double> dim, Func<double, double, double> shade)
    {
        var grey = hue < 0;
        Color Tone(double s, double l) => CoverColors.FromHsl(grey ? 0 : hue, grey ? 0 : s, l);

        var cell = (double)width / columns;
        var cells = new (double Radius, double Alpha, double Shade, Color Color)[columns * rows];
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < columns; x++)
        {
            var lum = light(x, y);
            double u = (x + 0.5) / columns, v = (y + 0.5) / rows;
            cells[y * columns + x] = (cell * 0.5 * (0.30 + 0.64 * Math.Sqrt(lum)), dim(u, v) * (0.45 + 0.55 * lum), shade(u, v),
                                      Tone(0.62 + 0.2 * lum, (grey ? 0.28 : 0.30) + (grey ? 0.42 : 0.35) * lum));
        }
        Color top = Tone(0.72, grey ? 0.16 : 0.22), bottom = Tone(0.78, grey ? 0.07 : 0.12), deep = Tone(0.8, 0.06);
        var px = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var back = Theme.Mix(top, bottom, (y + 0.5) / height);
            var row = Math.Min(rows - 1, (int)(y / cell));
            var dy = y + 0.5 - (row + 0.5) * cell;
            for (var x = 0; x < width; x++)
            {
                var column = Math.Min(columns - 1, (int)(x / cell));
                var dx = x + 0.5 - (column + 0.5) * cell;
                var (radius, alpha, dark, color) = cells[row * columns + column];
                var on = alpha * Math.Clamp(radius - Math.Sqrt(dx * dx + dy * dy) + 0.5, 0, 1);
                var i = (y * width + x) * 4;
                px[i] = Blend(back.B, color.B, deep.B);
                px[i + 1] = Blend(back.G, color.G, deep.G);
                px[i + 2] = Blend(back.R, color.R, deep.R);
                px[i + 3] = 255;

                byte Blend(byte under, byte dot, byte depth)
                {
                    var v = under + (dot - under) * on;
                    return (byte)(v + (depth - v) * dark);
                }
            }
        }
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, px, width * 4);
        bmp.Freeze();
        return bmp;
    }

    private static void DrawMark(DrawingContext dc)
    {
        var mark = YesifyMark.Geometry;
        var scale = 58 / mark.Bounds.Width;
        dc.PushTransform(new TranslateTransform(31, 31));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(Brushes.White, null, mark);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>
    /// "MIX|1": one line, the parts at the left and right edges. "KANYE\nWEST": lines from the left, all the
    /// same size, as big as fits.
    /// </summary>
    private static void DrawText(DrawingContext dc, string text)
    {
        const double left = 33, right = Size - 33, bottom = Size - 35, stretch = 1.3;
        var lines = text.Split('\n');
        // At 100 px: how wide the widest line comes out, wide letters included.
        var widest = lines.Max(l => Letters(l.Replace('|', ' '), 100, stretch).Bounds.Width);
        var size = Math.Min(lines.Length > 2 ? 78 : lines.Length > 1 ? 96 : 115, 100 * (right - left) / Math.Max(1, widest));
        var cap = Letters("H", size, stretch).Bounds.Height;
        var y = bottom;
        foreach (var line in lines.Reverse())
        {
            var parts = line.Split('|');
            for (var i = 0; i < parts.Length; i++)
            {
                var g = Letters(parts[i], size, stretch);
                var b = g.Bounds;
                var x = i == 0 ? left - b.Left : right - b.Right;
                dc.PushTransform(new TranslateTransform(x, y));
                dc.DrawGeometry(Brushes.White, null, g);
                dc.Pop();
            }
            y -= cap * 1.24;
        }
    }

    /// <summary>Text as a shape with its baseline at 0, widened.</summary>
    private static Geometry Letters(string text, double size, double stretch)
    {
        var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size, Brushes.White, 1.0);
        var g = f.BuildGeometry(new Point(0, -f.Baseline));
        var group = new GeometryGroup { FillRule = FillRule.Nonzero, Transform = new ScaleTransform(stretch, 1) };
        group.Children.Add(g);
        return group;
    }

    private static void Save(BitmapSource image, string file)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        var tmp = $"{file}.{Environment.CurrentManagedThreadId}.tmp";
        using (var s = File.Create(tmp)) png.Save(s);
        File.Move(tmp, file, overwrite: true);
    }

    // ---------------------------------------------------------------- pictures

    private static async Task<byte[]?> LoadAsync(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        try { return await AsyncImage.BytesAsync(url); }
        catch { return null; }
    }

    /// <summary>A picture boiled down to one brightness per dot (stretched to use the whole range) and its main hue.</summary>
    private sealed class Picture
    {
        private double[]? _lum;
        private int _n;
        private Func<double, double, double>? _pattern;

        public bool HasImage => _lum != null;
        /// <summary>The picture file itself.</summary>
        public byte[]? Bytes { get; private init; }
        public double? Hue { get; private set; }

        /// <summary>Brightness at a dot; without a picture, a soft glow.</summary>
        public double At(int x, int y)
        {
            if (_lum != null) return _lum[y * _n + x];
            if (_pattern != null) return Math.Clamp(_pattern((x + 0.5) / Dots, (y + 0.5) / Dots), 0.04, 1);
            double u = (x + 0.5) / Dots - 0.5, v = (y + 0.5) / Dots - 0.4;
            return Math.Clamp(0.85 - 1.7 * Math.Sqrt(u * u + v * v), 0.04, 1);
        }

        public const int Bars = 6;

        /// <summary>Something abstract, the same every time for the same seed.</summary>
        public static Picture Pattern(int kind, byte[] seed)
        {
            double S(int i) => seed[i % seed.Length] / 255.0;
            double cx = 0.25 + 0.5 * S(4), cy = 0.18 + 0.3 * S(5), turn = S(6) * 2 * Math.PI;
            double Away(double x, double y) => Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
            return new Picture
            {
                _n = Dots,
                _pattern = kind switch
                {
                    // rings spreading from a point
                    0 => (x, y) => (0.5 + 0.5 * Math.Sin(Away(x, y) * (20 + 14 * S(7)) - turn)) * (1.05 - 0.6 * Away(x, y)),
                    // rolling waves
                    1 => (x, y) => 0.5 + 0.5 * Math.Sin(y * (13 + 8 * S(7)) + Math.Sin(x * (4 + 4 * S(8)) + turn) * 1.7),
                    // a sun behind bands that get wider on the way down
                    2 => (x, y) => Away(x, y) < 0.24 + 0.08 * S(7)
                        ? y > cy && Math.Sin(y * y * 150) > 0.35 ? 0.16 : 1 - 0.55 * (y - cy + 0.3)
                        : 0.22 - 0.2 * y,
                    // a spiral
                    3 => (x, y) => 0.5 + 0.5 * Math.Sin(Math.Atan2(y - cy, x - cx) * (2 + seed[7] % 3) + Away(x, y) * 15 + turn),
                    // drops melting into each other
                    4 => (x, y) =>
                    {
                        double sum = 0;
                        for (var i = 0; i < 5; i++)
                        {
                            double dx = x - S(8 + 2 * i), dy = y - 0.8 * S(9 + 2 * i);
                            sum += 0.013 / (dx * dx + dy * dy + 0.004);
                        }
                        return sum < 0.55 ? sum * 0.35 : 0.35 + 0.4 * Math.Min(1.6, sum);
                    },
                    // hills under a moon
                    5 => (x, y) =>
                    {
                        if (Away(x, y) < 0.13) return 1;
                        for (var i = 0; i < 3; i++)
                            if (y > 0.42 + 0.14 * i + 0.09 * Math.Sin(x * (5 + 3 * S(7 + i)) + 6 * S(10 + i))) continue;
                            else return i == 0 ? 0.10 : 0.30 + 0.2 * i;
                        return 0.9;
                    },
                    // a chart: bars
                    _ => (x, y) =>
                    {
                        var bar = (int)(x * 7);
                        var tall = 0.25 + 0.09 * bar + 0.2 * S(8 + bar);
                        return x * 7 - bar > 0.78 ? 0.06 : 1 - y < tall + 0.15 ? 0.55 + 0.45 * (1 - y) : 0.10;
                    },
                },
            };
        }

        public static Picture From(byte[]? bytes, int n)
        {
            var p = new Picture { _n = n, Bytes = bytes };
            if (bytes == null) return p;
            try
            {
                var (px, w, h) = CoverColors.Decode(bytes, n * 6);
                p.Hue = CoverColors.MainColor(px, w, h) is { } c ? CoverColors.ToHsl(c).H : null;
                // A square out of it: the middle, a little above center in a tall photo (that's where faces are).
                var side = Math.Min(w, h);
                int x0 = (w - side) / 2, y0 = (h - side) / 4;
                var lum = new double[n * n];
                for (var y = 0; y < n; y++)
                for (var x = 0; x < n; x++)
                {
                    int ax = x0 + x * side / n, bx = Math.Max(ax + 1, x0 + (x + 1) * side / n);
                    int ay = y0 + y * side / n, by = Math.Max(ay + 1, y0 + (y + 1) * side / n);
                    double sum = 0;
                    for (var j = ay; j < by; j++)
                    for (var i = ax; i < bx; i++)
                    {
                        var k = (j * w + i) * 4;
                        sum += 0.114 * px[k] + 0.587 * px[k + 1] + 0.299 * px[k + 2];
                    }
                    lum[y * n + x] = sum / ((bx - ax) * (by - ay)) / 255;
                }
                if (CoverColors.StretchContrast(lum)) p._lum = lum; // else one flat color: nothing to draw
            }
            catch { /* not a picture: the glow */ }
            return p;
        }
    }

    /// <summary>WPF drawing wants a thread of its own, which is wound down afterwards.</summary>
    private static Task OnStaThread(Action work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                work();
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
