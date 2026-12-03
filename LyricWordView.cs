using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.Models;

namespace Yesify;

/// <summary>
/// One sung word of the lyrics, drawn by hand so its letters can move on their own.
/// <para>The light sweeps across the word as it's sung (a soft-edged gradient driven by
/// <see cref="SetProgress"/>). On word-timed lines each letter floats up a little as the light reaches it and
/// stays up until the line is over; a long, held word lifts its letters one after another in a wave, each
/// one swelling a touch while it's under the light. No glow: the letters alone carry it.</para>
/// <para>Letters are filled with a faint top-to-bottom gradient (the "liquid glass" look); the line it sits
/// in adds the blur (every line but the one being sung), see <see cref="LyricsAnimator"/>.</para>
/// </summary>
public sealed class LyricWordView : FrameworkElement
{
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(LyricWordView),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(LyricWordView),
        new FrameworkPropertyMetadata(FontWeights.Bold, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(LyricWordView),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    /// <summary>How lit the word is shown (1 normally; eases to 0 when its line ends, so the light fades instead of snapping off).</summary>
    public static readonly DependencyProperty LitProperty = DependencyProperty.Register(nameof(Lit), typeof(double), typeof(LyricWordView),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double Lit { get => (double)GetValue(LitProperty); set => SetValue(LitProperty, value); }

    private const double Feather = 0.35;   // the light's soft edge, relative to the word's width
    private const double LiftEm = 0.06;    // how far a sung letter floats up, in ems
    private const double WaveWidth = 0.13; // the held-word wave, relative to the word
    private const double WaveReach = 0.32;

    /// <summary>A word held at least this long gets the letter wave.</summary>
    private static readonly TimeSpan HeldWord = TimeSpan.FromSeconds(0.95);

    private static readonly Brush LitGlass = Glass(0xFF, 0xE0);
    private static readonly Brush UnlitGlass = Glass(0x66, 0x46);
    private static readonly Brush BackLitGlass = Glass(0xD8, 0xB4);
    private static readonly Brush BackUnlitGlass = Glass(0x4C, 0x36);
    private static readonly Brush Unsynced = Glass(0xD8, 0xB8);
    private static readonly Brush BackUnsynced = Glass(0x96, 0x7C);

    private LyricWord? _word;
    private FormattedText? _text;
    private FormattedText[]? _letters;
    private double[]? _letterX, _letterW;
    private double _sungWidth = -1;
    private double _progress;
    private bool _floating, _held;
    private bool _fading;

    public LyricWordView()
    {
        Focusable = false;
        // The letters move by fractions of a pixel: render them for animation, so they glide instead of
        // jumping from one pixel row to the next.
        TextOptions.SetTextHintingMode(this, TextHintingMode.Animated);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        DataContextChanged += (_, _) =>
        {
            _word = DataContext as LyricWord;
            _held = _word is { } w && w.End - w.Start >= HeldWord && w.Text.Trim().Length is > 1 and <= 14;
            _progress = 0;
            _floating = false;
            if (_fading)
            {
                _fading = false;
                BeginAnimation(LitProperty, null);
                Lit = 1;
            }
            Reset();
            InvalidateMeasure();
            InvalidateVisual();
        };
    }

    private static void OnFontChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((LyricWordView)d).Reset();

    private void Reset()
    {
        _text = null;
        _sungWidth = -1;
        _letters = null;
        _letterX = _letterW = null;
    }

    /// <summary>
    /// The word is lit as far as <paramref name="progress"/> (0 = not yet sung, 1 = done). With
    /// <paramref name="floating"/> (word-timed lines) its letters float up as the light reaches them.
    /// </summary>
    public void SetProgress(double progress, bool floating)
    {
        if (_fading)
        {
            _fading = false;
            BeginAnimation(LitProperty, null);
            Lit = 1;
        }
        if (Math.Abs(progress - _progress) < 0.002 && floating == _floating) return;
        _progress = progress;
        _floating = floating;
        InvalidateVisual();
    }

    /// <summary>The line is over: the light fades out and the letters settle back down.</summary>
    public void Release()
    {
        if (_progress <= 0 || _fading) return;
        _fading = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(560)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        fade.Completed += (_, _) =>
        {
            if (!_fading) return;
            _fading = false;
            _progress = 0;
            BeginAnimation(LitProperty, null);
            Lit = 1;
        };
        BeginAnimation(LitProperty, fade);
    }

    private double Dip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private FormattedText Format(string s) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal), FontSize, Brushes.White, Dip);

    private FormattedText Text => _text ??= Format(_word?.Text ?? "");

    /// <summary>The word's width without its trailing space: the light crosses the letters, not the gap after them.</summary>
    private double SungWidth => _sungWidth >= 0 ? _sungWidth
        : _sungWidth = Math.Max(1, Format((_word?.Text ?? "").TrimEnd()).WidthIncludingTrailingWhitespace);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_word == null) return default;
        var t = Text;
        return new Size(t.WidthIncludingTrailingWhitespace, t.Height);
    }

    /// <summary>Each letter (text element, so accents and emoji stay whole) and where it sits, measured once.</summary>
    private void LayOutLetters()
    {
        if (_letters != null || _word == null) return;
        var s = _word.Text.TrimEnd();
        var starts = StringInfo.ParseCombiningCharacters(s);
        _letters = new FormattedText[starts.Length];
        _letterX = new double[starts.Length];
        _letterW = new double[starts.Length];
        for (var i = 0; i < starts.Length; i++)
        {
            var end = i + 1 < starts.Length ? starts[i + 1] : s.Length;
            _letters[i] = Format(s[starts[i]..end]);
            // Where the letter starts in the whole word (keeps the font's spacing and kerning).
            _letterX[i] = starts[i] == 0 ? 0 : Format(s[..starts[i]]).WidthIncludingTrailingWhitespace;
        }
        var total = SungWidth;
        for (var i = 0; i < starts.Length; i++)
            _letterW[i] = (i + 1 < starts.Length ? _letterX[i + 1] : total) - _letterX[i];
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_word == null) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // clicks between the letters reach the line
        var back = _word.IsBackground;

        if (_word.End == TimeSpan.Zero) // unsynced lyrics: plain, nothing to follow
        {
            DrawWith(dc, Text, back ? BackUnsynced : Unsynced, default);
            return;
        }

        var lit = Lit;
        Brush litBrush = back ? BackLitGlass : LitGlass, unlitBrush = back ? BackUnlitGlass : UnlitGlass;
        if (_progress <= 0 || lit <= 0.001)
        {
            DrawWith(dc, Text, unlitBrush, default);
            return;
        }

        var width = SungWidth;
        var front = _progress * (1 + Feather); // the light's leading edge, 0 → 1 + feather across the word

        if (!_floating)
        {
            // Line-timed: the whole word lights, no letters moving.
            Layered(dc, Text, default, front, width, 0, litBrush, unlitBrush, lit);
            return;
        }

        LayOutLetters();
        var lift = LiftEm * FontSize * lit;
        var n = _letters!.Length;
        var wave = _progress * (1 + 2 * WaveReach) - WaveReach; // the held-word wave's centre, relative to the word
        for (var i = 0; i < n; i++)
        {
            var centre = (_letterX![i] + _letterW![i] / 2) / width;
            var reached = SmoothStep(Math.Clamp((front - centre) / Feather, 0, 1)); // how far the light has got over this letter
            var y = -lift * reached;
            double swell = 0;
            if (_held)
            {
                var d = (wave - centre) / WaveWidth;
                swell = Math.Exp(-d * d) * lit;
                y -= lift * 1.3 * swell;
            }
            var origin = new Point(_letterX[i], y);
            if (swell > 0.02)
            {
                // The letter being held swells a little.
                var scale = 1 + 0.07 * swell;
                dc.PushTransform(new ScaleTransform(scale, scale, _letterX[i] + _letterW[i] / 2, y + _letters[i].Baseline));
                Layered(dc, _letters[i], origin, front, width, _letterX[i], litBrush, unlitBrush, lit);
                dc.Pop();
            }
            else Layered(dc, _letters[i], origin, front, width, _letterX[i], litBrush, unlitBrush, lit);
        }
    }

    /// <summary>
    /// Draws text lit up to the light's front: fully lit or unlit parts use the glass fills; only the part
    /// under the soft edge needs the sweep. <paramref name="x"/> is where this text starts in the word.
    /// </summary>
    private static void Layered(DrawingContext dc, FormattedText text, Point origin, double front, double width, double x,
                                Brush litBrush, Brush unlitBrush, double lit)
    {
        var from = x / width;
        var to = (x + text.WidthIncludingTrailingWhitespace) / width;
        var litUpTo = front - Feather; // fully lit left of this
        if (litUpTo >= to) // all lit
        {
            if (lit < 1) DrawWith(dc, text, unlitBrush, origin);
            dc.PushOpacity(lit);
            DrawWith(dc, text, litBrush, origin);
            dc.Pop();
            return;
        }
        DrawWith(dc, text, unlitBrush, origin);
        if (front <= from) return; // not reached yet
        // The edge is over this text: a horizontal fade, in word coordinates so it lines up across letters.
        var sweep = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(litUpTo * width, 0),
            EndPoint = new Point(front * width, 0),
            GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 1) },
        };
        sweep.Freeze();
        dc.PushOpacityMask(sweep);
        dc.PushOpacity(lit);
        DrawWith(dc, text, litBrush, origin);
        dc.Pop();
        dc.Pop();
    }

    private static void DrawWith(DrawingContext dc, FormattedText text, Brush brush, Point origin)
    {
        text.SetForegroundBrush(brush);
        dc.DrawText(text, origin);
    }

    private static double SmoothStep(double x) => x * x * (3 - 2 * x);

    /// <summary>A white fill that's a touch brighter at the top than at the bottom (the liquid glass look).</summary>
    private static Brush Glass(byte top, byte bottom) => Frozen(new LinearGradientBrush(
        [new GradientStop(Color.FromArgb(top, 0xFF, 0xFF, 0xFF), 0), new GradientStop(Color.FromArgb((byte)((top + bottom) / 2), 0xFF, 0xFF, 0xFF), 0.55),
         new GradientStop(Color.FromArgb(bottom, 0xFF, 0xFF, 0xFF), 1)], new Point(0, 0), new Point(0, 1)));

    private static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }
}
