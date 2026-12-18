// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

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
/// <para>Letters are filled with a faint top-to-bottom gradient (flat, in the Halftone look); the line it sits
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

    private static readonly Brush FlatUnlit = Still(Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF));
    private static readonly Brush FlatBackUnlit = Still(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly Brush FlatUnsynced = Still(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
    private static readonly Brush FlatBackUnsynced = Still(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF));
    private static SolidColorBrush _accent = Still(Colors.White), _ink = Still(Colors.Black);

    // On a light ground.
    private static readonly Brush LitInk = Still(Color.FromArgb(0xF0, 0x10, 0x10, 0x14));
    private static readonly Brush BackLitInk = Still(Color.FromArgb(0xC4, 0x10, 0x10, 0x14));
    private static readonly Brush UnlitInk = Still(Color.FromArgb(0x57, 0x10, 0x10, 0x14));
    private static readonly Brush BackUnlitInk = Still(Color.FromArgb(0x40, 0x10, 0x10, 0x14));
    private static readonly Brush UnsyncedInk = Still(Color.FromArgb(0xD0, 0x10, 0x10, 0x14));
    private static readonly Brush BackUnsyncedInk = Still(Color.FromArgb(0x8C, 0x10, 0x10, 0x14));

    private LyricWord? _word;
    private FormattedText? _text;
    // The word as drawn, lit and unlit, kept only while the light is moving across it: drawing text lays it out
    // again every time, which every frame added up to most of what the lyrics cost.
    private (Drawing Drawing, Brush Brush)? _unlitDrawn, _litDrawn;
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
        _unlitDrawn = _litDrawn = null;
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
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(560)) { EasingFunction = Motion.Ease };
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

        // Halftone: flat letters, sung in the accent color.
        var flat = Theme.IsHalftone;
        var paper = Theme.IsLightAt(this);
        if (flat && _accent.Color != Theme.DarkAccent) _accent = Still(Theme.DarkAccent);
        if (flat && _ink.Color != Theme.Accent) _ink = Still(Theme.Accent);

        if (_word.End == TimeSpan.Zero) // unsynced lyrics: plain, nothing to follow
        {
            DrawWith(dc, text, paper ? back ? BackUnsyncedInk : UnsyncedInk : flat ? back ? FlatBackUnsynced : FlatUnsynced : back ? BackUnsynced : Unsynced);
            return;
        }

        var lit = Lit;
        Brush litBrush = flat ? paper ? _ink : _accent : paper ? back ? BackLitInk : LitInk : back ? BackLitGlass : LitGlass;
        Brush unlitBrush = paper ? back ? BackUnlitInk : UnlitInk : flat ? back ? FlatBackUnlit : FlatUnlit : back ? BackUnlitGlass : UnlitGlass;
        var moving = _progress is > 0 and < 1 || lit < 1;
        if (!moving) _unlitDrawn = _litDrawn = null;
        if (moving) dc.DrawDrawing(Drawn(ref _unlitDrawn, text, unlitBrush));
        else DrawWith(dc, text, unlitBrush);
        if (_progress <= 0 || lit <= 0.001) return;

        var width = SungWidth;
        var front = _progress * (1 + Feather); // the light's leading edge, 0 → 1 + feather across the word
        var litUpTo = front - Feather;          // fully lit left of this
        dc.PushOpacity(lit);
        if (litUpTo >= 1)
        {
            if (moving) dc.DrawDrawing(Drawn(ref _litDrawn, text, litBrush));
            else DrawWith(dc, text, litBrush);
        }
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
            dc.DrawDrawing(Drawn(ref _litDrawn, text, litBrush));
            dc.Pop();
        }
        dc.Pop();
    }

    private static Drawing Drawn(ref (Drawing Drawing, Brush Brush)? kept, FormattedText text, Brush brush)
    {
        if (kept is { } have && ReferenceEquals(have.Brush, brush)) return have.Drawing;
        var group = new DrawingGroup();
        using (var dc = group.Open()) DrawWith(dc, text, brush);
        group.Freeze();
        kept = (group, brush);
        return group;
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

    private static SolidColorBrush Still(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }
}
