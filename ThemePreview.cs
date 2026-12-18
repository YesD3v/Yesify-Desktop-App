// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// A little picture of the app for Settings, Appearance: its window with the sidebar, a page and the player,
/// in a look and a theme's colors. Drawn live, so it changes (with a fade) as the theme or the cover does.
/// </summary>
public sealed class ThemePreview : FrameworkElement
{
    private static DependencyProperty Add<T>(string name, T start, PropertyChangedCallback? changed = null) => DependencyProperty.Register(
        name, typeof(T), typeof(ThemePreview), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender, changed));

    public static readonly DependencyProperty IsHalftoneProperty = Add(nameof(IsHalftone), false);
    public static readonly DependencyProperty MainProperty = Add(nameof(Main), Colors.White, (d, e) => ((ThemePreview)d).Fade(ShownMainProperty!, e));
    public static readonly DependencyProperty SecondProperty = Add(nameof(Second), Colors.Black, (d, e) => ((ThemePreview)d).Fade(ShownSecondProperty!, e));
    public static readonly DependencyProperty IsChosenProperty = Add(nameof(IsChosen), false, (d, e) => ((ThemePreview)d).Choose((bool)e.NewValue));
    public static readonly DependencyProperty IsAddProperty = Add(nameof(IsAdd), false);
    private static readonly DependencyProperty ShownMainProperty = Add("ShownMain", Colors.White);
    private static readonly DependencyProperty ShownSecondProperty = Add("ShownSecond", Colors.Black);
    private static readonly DependencyProperty PickProperty = Add("Pick", 0.0);

    public bool IsHalftone { get => (bool)GetValue(IsHalftoneProperty); set => SetValue(IsHalftoneProperty, value); }
    public Color Main { get => (Color)GetValue(MainProperty); set => SetValue(MainProperty, value); }
    public Color Second { get => (Color)GetValue(SecondProperty); set => SetValue(SecondProperty, value); }
    /// <summary>The one in use: a ring round it and a check mark.</summary>
    public bool IsChosen { get => (bool)GetValue(IsChosenProperty); set => SetValue(IsChosenProperty, value); }
    /// <summary>The "+" card.</summary>
    public bool IsAdd { get => (bool)GetValue(IsAddProperty); set => SetValue(IsAddProperty, value); }

    private void Fade(DependencyProperty shown, DependencyPropertyChangedEventArgs e) =>
        BeginAnimation(shown, new ColorAnimation((Color)e.NewValue, TimeSpan.FromMilliseconds(IsLoaded ? 350 : 0)));

    private void Choose(bool on) =>
        BeginAnimation(PickProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(IsLoaded ? 240 : 0)) { EasingFunction = Motion.Ease });

    private static SolidColorBrush Solid(Color c, double opacity = 1) => new(Color.FromArgb((byte)(opacity * 255), c.R, c.G, c.B));
    private static SolidColorBrush White(double opacity) => Solid(Colors.White, opacity);

    /// <summary>The preview is of the light theme.</summary>
    public static readonly DependencyProperty IsLightProperty = Add(nameof(IsLight), false);
    public bool IsLight { get => (bool)GetValue(IsLightProperty); set => SetValue(IsLightProperty, value); }

    /// <summary>What's drawn on it: white on dark, and nearly black on light.</summary>
    private SolidColorBrush Ink(double opacity) => IsLight ? Solid(Color.FromRgb(0x14, 0x14, 0x18), opacity) : White(opacity);

    /// <summary>What's drawn round it is on Settings' own ground.</summary>
    private SolidColorBrush Round(double opacity) => Theme.IsLightAt(this) ? Solid(Color.FromRgb(0x14, 0x14, 0x18), opacity) : White(opacity);

    protected override void OnRender(DrawingContext dc)
    {
        const double ring = 4, round = 11;
        var all = new Rect(RenderSize);
        if (all.Width < 30 || all.Height < 30) return;
        dc.DrawRectangle(Brushes.Transparent, null, all);
        var box = Rect.Inflate(all, -ring, -ring);
        Color main = (Color)GetValue(ShownMainProperty), second = (Color)GetValue(ShownSecondProperty);
        var pick = (double)GetValue(PickProperty);

        if (IsAdd)
        {
            dc.DrawRoundedRectangle(Round(0.05), new Pen(Round(0.28), 1.4) { DashStyle = new DashStyle([4, 3.2], 0) }, box, round, round);
            var pen = new Pen(Round(0.85), 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var mid = new Point(all.Width / 2, all.Height / 2);
            dc.DrawLine(pen, new Point(mid.X - 8, mid.Y), new Point(mid.X + 8, mid.Y));
            dc.DrawLine(pen, new Point(mid.X, mid.Y - 8), new Point(mid.X, mid.Y + 8));
            return;
        }

        dc.PushClip(new RectangleGeometry(box, round, round));
        if (IsHalftone) Halftone(dc, box, IsLight ? Theme.InkFromChoice(main) : Theme.AccentFromChoice(main));
        else Glass(dc, box, main, second);
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(Round(0.13), 1), Rect.Inflate(box, -0.5, -0.5), round, round);

        if (pick <= 0.01) return;
        dc.DrawRoundedRectangle(null, new Pen(Round(0.95 * pick), 2.2), Rect.Inflate(box, 2.2, 2.2), round + 2, round + 2);
        // the check mark, growing in
        var at = new Point(box.Right - 14, box.Top + 14);
        dc.PushTransform(new ScaleTransform(pick, pick, at.X, at.Y));
        dc.DrawEllipse(Round(1), null, at, 8.5, 8.5);
        var tick = new Pen(new SolidColorBrush(Theme.IsLightAt(this) ? Colors.White : Color.FromRgb(0x10, 0x10, 0x14)), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, tick, Geometry.Parse(FormattableString.Invariant($"M{at.X - 3.6:0.##},{at.Y + 0.2:0.##} L{at.X - 1:0.##},{at.Y + 2.8:0.##} L{at.X + 3.8:0.##},{at.Y - 2.6:0.##}")));
        dc.Pop();
    }

    /// <summary>Where the window's parts go, for a box of any size.</summary>
    private static (double Unit, Rect Side, Rect Page, Rect Player) Parts(Rect box)
    {
        var u = box.Height / 100;
        var side = box.Width * 0.25;
        var player = new Rect(box.X + 5 * u, box.Bottom - 19 * u, box.Width - 10 * u, 14 * u);
        return (u, new Rect(box.X + 7 * u, box.Y, side, box.Height), new Rect(box.X + side + 4 * u, box.Y + 6 * u, box.Width - side - 9 * u, box.Height - 29 * u), player);
    }

    private void Frame(DrawingContext dc, Rect box, Rect side, double u, Brush lit)
    {
        // the window's three buttons
        var x = box.X + 9 * u;
        foreach (var c in new[] { Color.FromRgb(0xFF, 0x5F, 0x57), Color.FromRgb(0xFE, 0xBC, 0x2E), Color.FromRgb(0x28, 0xC8, 0x40) })
        {
            dc.DrawEllipse(new SolidColorBrush(c), null, new Point(x, box.Y + 10 * u), 2.2 * u, 2.2 * u);
            x += 7 * u;
        }
        // the sidebar's entries
        double[] widths = [0.62, 0.5, 0.7, 0.44];
        for (var i = 0; i < widths.Length; i++)
        {
            var y = box.Y + (24 + i * 12) * u;
            dc.DrawEllipse(i == 0 ? lit : Ink(0.4), null, new Point(side.X + 4 * u, y + 2.2 * u), 2.4 * u, 2.4 * u);
            dc.DrawRoundedRectangle(i == 0 ? lit : Ink(0.3), null, new Rect(side.X + 10 * u, y, (side.Width - 18 * u) * widths[i] / 0.7, 4.4 * u), 2.2 * u, 2.2 * u);
        }
    }

    private static void Tiles(DrawingContext dc, Rect page, double u, Func<int, Brush> brush)
    {
        const int across = 3;
        double gap = 5 * u, left = page.X + 7 * u, top = page.Y + 25 * u;
        var size = (page.Width - 14 * u - (across - 1) * gap) / across;
        var height = Math.Min(size, (page.Bottom - top - 5 * u));
        for (var i = 0; i < across; i++)
            dc.DrawRoundedRectangle(brush(i), null, new Rect(left + i * (size + gap), top, size, Math.Max(4, height)), 3.5 * u, 3.5 * u);
    }

    private void Player(DrawingContext dc, Rect at, double u, Brush fill, Brush lit)
    {
        dc.DrawRoundedRectangle(fill, null, at, 5 * u, 5 * u);
        dc.DrawRoundedRectangle(Ink(0.45), null, new Rect(at.X + 4 * u, at.Y + 3.5 * u, 7 * u, 7 * u), 1.6 * u, 1.6 * u);
        dc.DrawEllipse(lit, null, new Point(at.X + at.Width / 2, at.Y + at.Height / 2), 3.4 * u, 3.4 * u);
        dc.DrawRoundedRectangle(Ink(0.3), null, new Rect(at.Right - 22 * u, at.Y + 6 * u, 17 * u, 2.4 * u), 1.2 * u, 1.2 * u);
    }

    /// <summary>Panes of glass over the theme's two colors.</summary>
    private void Glass(DrawingContext dc, Rect box, Color main, Color second)
    {
        var (u, side, page, player) = Parts(box);
        var (from, to) = (MainViewModel.GlassTop(main), second);
        if (IsLight) (from, to) = (Theme.Mix(from, Colors.White, 0.58), Theme.Mix(to, Colors.White, 0.74));
        dc.DrawRectangle(new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1)), null, box);
        dc.DrawRoundedRectangle(IsLight ? White(0.5) : Solid(Colors.Black, 0.2), new Pen(White(IsLight ? 0.8 : 0.2), 0.8), page, 6 * u, 6 * u);
        Frame(dc, box, side, u, Ink(0.95));
        dc.DrawRoundedRectangle(Ink(0.95), null, new Rect(page.X + 7 * u, page.Y + 8 * u, page.Width * 0.4, 8 * u), 2.4 * u, 2.4 * u);
        Tiles(dc, page, u, i => Ink(0.34 - 0.07 * i));
        Player(dc, player, u, IsLight ? White(0.6) : Solid(Colors.Black, 0.3), Ink(0.95));
    }

    /// <summary>Near black, one color, and dots.</summary>
    private void Halftone(DrawingContext dc, Rect box, Color accent)
    {
        var (u, side, page, player) = Parts(box);
        dc.DrawRectangle(new SolidColorBrush(IsLight ? Color.FromRgb(0xEA, 0xEB, 0xE7) : Color.FromRgb(0x07, 0x08, 0x07)), null, box);
        dc.DrawRoundedRectangle(IsLight ? new LinearGradientBrush(Theme.Mix(accent, Colors.White, 0.68), Color.FromRgb(0xFB, 0xFB, 0xF9), 80)
            : new LinearGradientBrush(Theme.Mix(accent, Colors.Black, 0.66), Color.FromRgb(0x0E, 0x0F, 0x0E), 80), null, page, 6 * u, 6 * u);
        var lit = Solid(accent);
        Frame(dc, box, side, u, lit);
        dc.DrawRoundedRectangle(lit, null, new Rect(page.X + 7 * u, page.Y + 8 * u, page.Width * 0.36, 8 * u), 2.4 * u, 2.4 * u);
        // the visualizer's cloud of dots
        var middle = new Point(page.Right - 29 * u, page.Y + 13 * u);
        for (var y = -4; y <= 4; y++)
        for (var x = -4; x <= 4; x++)
        {
            var away = Math.Sqrt(x * x + y * y);
            if (away > 4.2) continue;
            var dot = new Point(middle.X + x * 3.1 * u, middle.Y + y * 3.1 * u);
            dc.DrawEllipse(lit, null, dot, 1.35 * u * (1.1 - away / 5), 1.35 * u * (1.1 - away / 5));
        }
        Tiles(dc, page, u, i => Solid(Theme.Mix(accent, IsLight ? Color.FromRgb(0xF0, 0xF1, 0xEE) : Color.FromRgb(0x16, 0x17, 0x16), 0.35 + 0.2 * i)));
        Player(dc, player, u, new SolidColorBrush(IsLight ? Colors.White : Color.FromRgb(0x17, 0x18, 0x17)), lit);
    }
}
