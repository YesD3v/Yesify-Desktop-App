// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Yesify.Services;

/// <summary>
/// The little cards for Explore's moods and genres, in the mix covers' style: a picture of the genre (a
/// controller for Gaming, a saxophone for Jazz...) as dots in the genre's color, and its name in big wide
/// letters. The pictures are the shapes of Windows' own emoji font, so nothing has to be shipped.
/// </summary>
public static partial class MixCovers
{
    /// <summary>An address for a genre's card (see <see cref="UrlFor"/>).</summary>
    public static string GenreUrl(string title) => $"{Scheme}genre||{title}";

    // A card is 48 x 30 dots.
    private const int CardColumns = 48, CardRows = 30, CardCell = 11;
    private const int CardWidth = CardColumns * CardCell, CardHeight = CardRows * CardCell;

    /// <summary>
    /// What each genre looks like: words its name may contain, pictures to choose from (the first one this
    /// Windows has), and its hue (-1 is grey). The first match wins.
    /// </summary>
    private static readonly (string[] Words, string[] Pictures, double Hue)[] Genres =
    [
        // moods and moments
        (["chill", "relax"], ["\U0001F30A"], 180),                       // a wave
        (["christmas", "holiday"], ["\U0001F384"], 135),                 // a tree
        (["commute", "travel", "road trip", "drive"], ["\U0001F697"], 208), // a car
        (["energize", "energy", "boost"], ["⚡"], 48),               // lightning
        (["feel good", "happy"], ["\U0001F31E"], 24),                    // a smiling sun
        (["focus", "study"], ["\U0001F3AF"], 190),                       // a target
        (["gaming", "game"], ["\U0001F3AE"], 268),                       // a controller
        (["halloween"], ["\U0001F383"], 30),                             // a pumpkin
        (["hanukkah"], ["\U0001F54E"], 222),                             // a menorah
        (["party"], ["\U0001FAA9", "\U0001F389"], 312),                  // a mirror ball
        (["romance", "love", "valentine"], ["❤"], 345),             // a heart
        (["sad", "rainy"], ["\U0001F327"], 214),                         // rain
        (["sleep", "bedtime"], ["\U0001F319"], 246),                     // a moon
        (["workout", "fitness"], ["\U0001F3CB", "\U0001F4AA"], 8),       // a weightlifter
        (["summer", "beach"], ["\U0001F3D6"], 42),
        (["pride"], ["\U0001F308"], 300),
        (["new year"], ["\U0001F386"], 265),
        (["thanksgiving"], ["\U0001F983"], 26),
        // genres
        (["african", "afro"], ["\U0001FA98", "\U0001F941"], 32),         // a djembe
        (["arabic"], [Star], 162),                                       // an eight-pointed star
        (["bollywood", "indian", "desi"], ["\U0001FAB7", "\U0001FA94", "\U0001F33A"], 328), // a lotus
        (["blues"], ["\U0001F3B8"], 226),                                // a guitar
        (["brazil", "samba"], ["\U0001F99C"], 112),                      // a parrot
        (["christian", "gospel"], ["\U0001F54A"], 204),                  // a dove
        (["classical"], ["\U0001F3BB"], 36),                             // a violin
        (["country", "americana"], ["\U0001F40E"], 20),                  // a horse
        (["dance", "electronic", "edm", "house"], ["\U0001F39B"], 286),  // knobs
        (["decades", "0s"], ["\U0001F4FC"], 302),                        // a tape
        (["family", "kids", "children"], ["\U0001F9F8"], 40),            // a teddy bear
        (["folk", "acoustic"], ["\U0001FA95", "\U0001F342"], 84),        // a banjo
        (["franco", "french"], ["\U0001F5FC"], 232),                     // a tower
        (["hip-hop", "hip hop", "rap"], ["\U0001F3A4"], 14),             // a microphone
        (["indie", "alternative"], ["\U0001F4FB"], 172),                 // a radio
        (["j-pop", "japan", "anime"], ["\U0001F338"], 338),              // cherry blossom
        (["k-pop", "korea"], ["\U0001FAF0", "\U0001F49C"], 290),         // finger heart
        (["jazz"], ["\U0001F3B7"], 256),                                 // a saxophone
        (["latin", "reggaeton", "salsa"], ["\U0001FA87", "\U0001F483"], 4), // maracas
        (["mando", "canto", "c-pop"], ["\U0001F3EE"], 0),                // a lantern
        (["metal"], ["\U0001F480"], -1),                                 // a skull
        (["r&b", "soul"], ["\U0001F399"], 274),                          // a studio microphone
        (["reggae", "caribbean"], ["\U0001F334"], 122),                  // a palm
        (["rock", "punk"], ["\U0001F918"], 356),                         // the horns
        (["songwriter", "producer"], ["\U0001F3B9"], 196),               // piano keys
        (["soundtrack", "musical", "film"], ["\U0001F3AD"], 50),         // theatre masks
        (["pop"], ["\U0001F388"], 320),                                  // a balloon (last: K-Pop, J-Pop... are above)
        (["new release"], ["\U0001F680"], 200),
        (["chart"], ["\U0001F451"], 46),
        (["podcast"], ["\U0001F399"], 150),
    ];

    private const string Star = "star"; // drawn here, not a letter

    private static BitmapSource DrawGenre(string title)
    {
        var name = title.ToLowerInvariant();
        var (words, pictures, hue) = Genres.FirstOrDefault(g => g.Words.Any(name.Contains));
        if (words == null)
        {
            // One it doesn't know: a record, in a color of its own.
            pictures = ["\U0001F4BF"];
            hue = name.Aggregate(17, (h, c) => (h * 31 + c) & 0xFFFF) % 360;
        }
        if (GenreDynamic) hue = -1; // colored where it's shown
        var named = GenreNames || !GenreIcons; // one of the two, or nobody could tell what it is
        if (!GenreDots) return PlainGenre(title, GenreIcons ? Shape(pictures!) : null, hue, named);
        var light = GenreIcons ? PictureLight(pictures!, middle: !named) : Ripples(name);
        return Paint((x, y) => light[y * CardColumns + x], CardColumns, CardRows, CardWidth, CardHeight, hue,
            // The dots step back behind the letters, less so under the picture on the right.
            dim: (u, v) => !named ? 1 : 1 - 0.5 * Math.Clamp((v - 0.5) / 0.3, 0, 1) * (1 - 0.65 * Math.Clamp((u - 0.5) / 0.3, 0, 1)),
            shade: (u, v) => !named ? 0 : 0.6 * Math.Clamp((v - 0.4) / 0.6, 0, 1) * (1 - 0.45 * Math.Clamp((u - 0.45) / 0.4, 0, 1)),
            dc => { if (named) GenreName(dc, L.T(title)); });
    }

    /// <summary>Dots without a picture: rings spreading from the corner, each genre's a little different.</summary>
    private static double[] Ripples(string name)
    {
        var seed = name.Aggregate(7, (h, c) => (h * 31 + c) & 0xFFFF);
        double cx = 0.62 + seed % 5 * 0.08, cy = 0.1 + seed / 5 % 4 * 0.08, wide = 15 + seed / 20 % 6 * 2;
        var light = new double[CardColumns * CardRows];
        for (var y = 0; y < CardRows; y++)
        for (var x = 0; x < CardColumns; x++)
        {
            double dx = (x + 0.5) / CardColumns - cx, dy = ((y + 0.5) / CardRows - cy) * CardRows / CardColumns;
            var away = Math.Sqrt(dx * dx + dy * dy);
            light[y * CardColumns + x] = Math.Clamp((0.5 + 0.5 * Math.Cos(away * wide * Math.PI / 2)) * (0.95 - 1.1 * away), 0.04, 1);
        }
        return light;
    }

    /// <summary>Without the dots: a plain card in the genre's color, with its picture, its name, or both.</summary>
    private static BitmapSource PlainGenre(string title, PathGeometry? picture, double hue, bool named) => Render(CardWidth, CardHeight, dc =>
    {
        Color Tone(double s, double l) => CoverColors.FromHsl(Math.Max(0, hue), hue < 0 ? 0 : s, l);
        dc.DrawRectangle(new LinearGradientBrush(Tone(0.62, 0.46), Tone(0.7, 0.2), 50), null, new Rect(0, 0, CardWidth, CardHeight));
        if (picture != null)
        {
            var b = picture.Bounds;
            // In the corner over the name, or big in the middle by itself.
            var scale = Math.Min(CardHeight * (named ? 0.4 : 0.62) / b.Height, CardWidth * (named ? 0.34 : 0.6) / b.Width);
            dc.PushTransform(named ? new TranslateTransform(CardWidth - 40 - b.Width * scale / 2, 34 + b.Height * scale / 2) : new TranslateTransform(CardWidth / 2.0, CardHeight / 2.0));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.PushTransform(new TranslateTransform(-b.X - b.Width / 2, -b.Y - b.Height / 2));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), null, picture);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
        if (named) GenreName(dc, L.T(title));
    });

    private static void GenreName(DrawingContext dc, string title)
    {
        var lines = BreakLines(title.ToUpperInvariant(), 3, lines => Math.Min(Math.Min(60, 500.0 / lines.Max(l => l.Length)), 168.0 / lines.Count)).Split('\n');
        const double left = 34, stretch = 1.3;
        var widest = lines.Max(l => Letters(l, 100, stretch).Bounds.Width);
        var size = Math.Min(60, 100 * (CardWidth - 2 * left) / widest);
        var y = CardHeight - 36.0;
        foreach (var line in lines.Reverse())
        {
            var g = Letters(line, size, stretch);
            dc.PushTransform(new TranslateTransform(left - g.Bounds.Left, y));
            dc.DrawGeometry(Brushes.White, null, g);
            dc.Pop();
            y -= size * 0.9;
        }
    }

    /// <summary>
    /// How bright each dot of a card is: the picture's lines bright, its inside half bright, with a soft glow
    /// behind it.
    /// </summary>
    private static double[] PictureLight(string[] pictures, bool middle)
    {
        double atX = middle ? 0.5 : 0.71, atY = middle ? 0.5 : 0.44;
        const int fine = 8; // each dot is averaged from 8 x 8 pixels
        const int w = CardColumns * fine, h = CardRows * fine;
        var shape = Shape(pictures);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            var b = shape.Bounds;
            var scale = Math.Min(h * 0.82 / b.Height, w * 0.56 / b.Width);
            dc.PushTransform(new TranslateTransform(w * atX, h * atY));
            dc.PushTransform(new RotateTransform(-7));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.PushTransform(new TranslateTransform(-b.X - b.Width / 2, -b.Y - b.Height / 2));
            var inside = new SolidColorBrush(Color.FromRgb(0x62, 0x62, 0x62));
            foreach (var figure in shape.Figures) dc.DrawGeometry(inside, null, new PathGeometry([figure.Clone()]));
            dc.DrawGeometry(Brushes.White, null, shape);
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);

        var light = new double[CardColumns * CardRows];
        for (var y = 0; y < CardRows; y++)
        for (var x = 0; x < CardColumns; x++)
        {
            double sum = 0;
            for (var j = 0; j < fine; j++)
            for (var i = 0; i < fine; i++)
                sum += px[((y * fine + j) * w + x * fine + i) * 4];
            double dx = (x + 0.5) / CardColumns - atX, dy = ((y + 0.5) / CardRows - atY) * 0.62;
            var glow = 0.17 * Math.Exp(-(dx * dx + dy * dy) / 0.09);
            light[y * CardColumns + x] = Math.Clamp(0.03 + glow + sum / (fine * fine * 255), 0, 1);
        }
        return light;
    }

    private static PathGeometry Shape(string[] pictures)
    {
        var font = new Typeface(new FontFamily("Segoe UI Emoji"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        font.TryGetGlyphTypeface(out var glyphs);
        foreach (var picture in pictures)
        {
            if (picture == Star) return EightPointedStar();
            // Newer pictures aren't in older Windows' font.
            if (glyphs != null && !glyphs.CharacterToGlyphMap.ContainsKey(char.ConvertToUtf32(picture, 0))) continue;
            var text = new FormattedText(picture, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 100, Brushes.White, 1.0);
            var shape = text.BuildGeometry(default).GetOutlinedPathGeometry();
            if (!shape.Bounds.IsEmpty) return shape;
        }
        return EightPointedStar();
    }

    /// <summary>Two squares turned across each other, with a smaller star inside.</summary>
    private static PathGeometry EightPointedStar()
    {
        Geometry Squares(double r)
        {
            Geometry a = new RectangleGeometry(new Rect(-r, -r, 2 * r, 2 * r)), b = new RectangleGeometry(new Rect(-r, -r, 2 * r, 2 * r), 0, 0, new RotateTransform(45));
            return Geometry.Combine(a, b, GeometryCombineMode.Union, null);
        }
        var star = Geometry.Combine(Squares(50), Squares(41), GeometryCombineMode.Exclude, null);
        star = Geometry.Combine(star, Geometry.Combine(Squares(26), Squares(19), GeometryCombineMode.Exclude, null), GeometryCombineMode.Union, null);
        return Geometry.Combine(star, new EllipseGeometry(default, 8, 8), GeometryCombineMode.Union, null);
    }
}
