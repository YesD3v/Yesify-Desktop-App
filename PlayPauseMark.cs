// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Yesify;

/// <summary>
/// Play and pause as one shape: the triangle is two halves that straighten into the two bars, and back.
/// Takes the icon font's characters (like <see cref="Icon"/>), so it goes wherever those did.
/// </summary>
public sealed class PlayPauseMark : FrameworkElement
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(object), typeof(PlayPauseMark), new PropertyMetadata(null, (d, _) => ((PlayPauseMark)d).Update()));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(PlayPauseMark),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(PlayPauseMark),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>0 is play, 1 is pause.</summary>
    public static readonly DependencyProperty MorphProperty = DependencyProperty.Register(
        nameof(Morph), typeof(double), typeof(PlayPauseMark), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public object? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public double Morph { get => (double)GetValue(MorphProperty); set => SetValue(MorphProperty, value); }

    private const string Pause = "";

    // Both halves in a 24 x 24 box, a little inside their outline: a round pen gives them their size and corners.
    private static readonly Point[] PlayLeft = [new(9, 5.6), new(13.4, 8.45), new(13.4, 14.95), new(9, 17.8)];
    private static readonly Point[] PlayRight = [new(13.4, 8.45), new(18.5, 11.7), new(18.5, 11.7), new(13.4, 14.95)];
    private static readonly Point[] PauseLeft = [new(5.75, 5.5), new(9.25, 5.5), new(9.25, 18.5), new(5.75, 18.5)];
    private static readonly Point[] PauseRight = [new(14.75, 5.5), new(18.25, 5.5), new(18.25, 18.5), new(14.75, 18.5)];
    private const double Round = 3;

    private void Update()
    {
        var to = Glyph as string == Pause ? 1.0 : 0.0;
        if (IsVisible && IsLoaded) BeginAnimation(MorphProperty, Motion.To(to, 320));
        else
        {
            BeginAnimation(MorphProperty, null);
            Morph = to;
        }
    }

    private double Box => Math.Round(FontSize * 1.25);

    protected override Size MeasureOverride(Size availableSize) => new(Box, Box);

    protected override void OnRender(DrawingContext dc)
    {
        var k = Box / 24;
        dc.PushTransform(new MatrixTransform(k, 0, 0, k, (ActualWidth - Box) / 2, (ActualHeight - Box) / 2));
        var pen = new Pen(Foreground, Round) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var t = Morph;
        var shape = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var s = shape.Open())
        {
            Half(s, PlayLeft, PauseLeft, t);
            Half(s, PlayRight, PauseRight, t);
        }
        shape.Freeze();
        dc.DrawGeometry(Foreground, pen, shape);
        dc.Pop();
    }

    private static void Half(StreamGeometryContext s, Point[] from, Point[] to, double t)
    {
        Point At(int i) => from[i] + (to[i] - from[i]) * t;
        s.BeginFigure(At(0), true, true);
        for (var i = 1; i < from.Length; i++) s.LineTo(At(i), true, true);
    }
}
