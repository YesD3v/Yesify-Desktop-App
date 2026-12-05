using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.Models;

namespace Yesify;

/// <summary>
/// One sung word of the lyrics. The light sweeps across the word as it's sung (a soft-edged gradient driven
/// by <see cref="SetProgress"/>); the word itself stays still: no lift, no glow.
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

    private const double Feather = 0.35; // the light's soft edge, relative to the word's width

    private static readonly Brush LitGlass = Glass(0xFF, 0xE0);
    private static readonly Brush UnlitGlass = Glass(0x66, 0x46);
    private static readonly Brush BackLitGlass = Glass(0xD8, 0xB4);
    private static readonly Brush BackUnlitGlass = Glass(0x4C, 0x36);
    private static readonly Brush Unsynced = Glass(0xD8, 0xB8);
    private static readonly Brush BackUnsynced = Glass(0x96, 0x7C);

    private LyricWord? _word;
    private FormattedText? _text;
    private double _sungWidth = -1;
    private double _progress;
    private bool _fading;

    public LyricWordView()
    {
        Focusable = false;
        DataContextChanged += (_, _) =>
        {
            _word = DataContext as LyricWord;
            _progress = 0;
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
    }

    /// <summary>The word is lit as far as <paramref name="progress"/> (0 = not yet sung, 1 = done).</summary>
    public void SetProgress(double progress)
    {
        if (_fading)
        {
            _fading = false;
            BeginAnimation(LitProperty, null);
            Lit = 1;
        }
        if (Math.Abs(progress - _progress) < 0.002) return;
        _progress = progress;
        InvalidateVisual();
    }

    /// <summary>The line is over: the light fades out.</summary>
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

    private FormattedText Format(string s) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal), FontSize, Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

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

    protected override void OnRender(DrawingContext dc)
    {
        if (_word == null) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // clicks between the letters reach the line
        var back = _word.IsBackground;
        var text = Text;

        if (_word.End == TimeSpan.Zero) // unsynced lyrics: plain, nothing to follow
        {
            DrawWith(dc, text, back ? BackUnsynced : Unsynced);
            return;
        }

        var lit = Lit;
        Brush litBrush = back ? BackLitGlass : LitGlass, unlitBrush = back ? BackUnlitGlass : UnlitGlass;
        DrawWith(dc, text, unlitBrush);
        if (_progress <= 0 || lit <= 0.001) return;

        var width = SungWidth;
        var front = _progress * (1 + Feather); // the light's leading edge, 0 → 1 + feather across the word
        var litUpTo = front - Feather;          // fully lit left of this
        dc.PushOpacity(lit);
        if (litUpTo >= 1) DrawWith(dc, text, litBrush);
        else
        {
            // The edge is over the word: the lit fill shows through a horizontal fade.
            var sweep = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(litUpTo * width, 0),
                EndPoint = new Point(front * width, 0),
                GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 1) },
            };
            sweep.Freeze();
            dc.PushOpacityMask(sweep);
            DrawWith(dc, text, litBrush);
            dc.Pop();
        }
        dc.Pop();
    }

    private static void DrawWith(DrawingContext dc, FormattedText text, Brush brush)
    {
        text.SetForegroundBrush(brush);
        dc.DrawText(text, default);
    }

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
