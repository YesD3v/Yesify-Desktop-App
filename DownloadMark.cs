// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// The download button's icon. At rest an arrow onto a line; while songs come in, the line opens into a dotted
/// circle that turns round the arrow. Paused, the circle rolls to a stop and dims. An update's also shows how far
/// along it is, in how many of the dots are lit, and ends with the dots running together round a check mark.
/// </summary>
public sealed class DownloadMark : FrameworkElement
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(DownloadState), typeof(DownloadMark), new PropertyMetadata(DownloadState.None, (d, _) => ((DownloadMark)d).Update()));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(DownloadMark),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Inherited: something covers this (Settings, search), so nothing should move behind its blur.</summary>
    public static readonly DependencyProperty CalmProperty = DependencyProperty.RegisterAttached(
        "Calm", typeof(bool), typeof(DownloadMark), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, (d, _) => (d as DownloadMark)?.Update()));

    /// <summary>How far along it is, 0..1; NaN when that isn't shown, and all the dots are lit.</summary>
    public static readonly DependencyProperty PartProperty = DependencyProperty.Register(
        nameof(Part), typeof(double), typeof(DownloadMark), new PropertyMetadata(double.NaN, (d, _) => ((DownloadMark)d).ShowPart()));

    public static readonly DependencyProperty IsDoneProperty = DependencyProperty.Register(
        nameof(IsDone), typeof(bool), typeof(DownloadMark), new PropertyMetadata(false, (d, _) => ((DownloadMark)d).Update()));

    public static readonly DependencyProperty DotsProperty = DependencyProperty.Register(
        nameof(Dots), typeof(int), typeof(DownloadMark), new FrameworkPropertyMetadata(12, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Part { get => (double)GetValue(PartProperty); set => SetValue(PartProperty, value); }
    public bool IsDone { get => (bool)GetValue(IsDoneProperty); set => SetValue(IsDoneProperty, value); }
    public int Dots { get => (int)GetValue(DotsProperty); set => SetValue(DotsProperty, value); }

    public static bool GetCalm(DependencyObject d) => (bool)d.GetValue(CalmProperty);
    public static void SetCalm(DependencyObject d, bool value) => d.SetValue(CalmProperty, value);

    private static DependencyProperty Animated(string name, double start) => DependencyProperty.Register(
        name, typeof(double), typeof(DownloadMark), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty TurnProperty = Animated("Turn", 0);  // degrees
    private static readonly DependencyProperty RingProperty = Animated("Ring", 0);  // 0 the line, 1 the circle
    private static readonly DependencyProperty GlowProperty = Animated("Glow", 1);  // the circle dims when paused

    private static readonly DependencyProperty LitProperty = Animated("Lit", 1);    // how much of the circle is lit
    private static readonly DependencyProperty CheckProperty = Animated("Check", 0); // 0 the arrow, 1 the check mark

    public DownloadState State { get => (DownloadState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private const double SecondsATurn = 3.2;
    private static readonly IEasingFunction Ease = Motion.Ease;
    private bool _turning;

    public DownloadMark()
    {
        Width = Height = 26;
        IsHitTestVisible = false;
        IsVisibleChanged += (_, _) => Update();
    }

    private void Update()
    {
        var circled = IsDone || State is DownloadState.Busy or DownloadState.Paused;
        var time = TimeSpan.FromMilliseconds(IsVisible ? 320 : 0);
        BeginAnimation(RingProperty, new DoubleAnimation(circled ? 1 : 0, time) { EasingFunction = Ease });
        BeginAnimation(GlowProperty, new DoubleAnimation(State == DownloadState.Paused ? 0.55 : 1, time));
        BeginAnimation(CheckProperty, new DoubleAnimation(IsDone ? 1 : 0, TimeSpan.FromMilliseconds(!IsVisible ? 0 : IsDone ? 700 : 200)) { EasingFunction = Ease });

        var turn = State == DownloadState.Busy && !IsDone && IsVisible && !GetCalm(this);
        if (turn == _turning) return;
        _turning = turn;
        var from = (double)GetValue(TurnProperty) % 360;
        if (turn) BeginAnimation(TurnProperty, new DoubleAnimation(from, from + 360, TimeSpan.FromSeconds(SecondsATurn)) { RepeatBehavior = RepeatBehavior.Forever });
        // Rolls to a stop from the speed it was going, rather than freezing.
        else BeginAnimation(TurnProperty, new DoubleAnimation(from, from + 24, TimeSpan.FromMilliseconds(IsVisible ? 640 : 0)) { EasingFunction = Ease });
    }

    private void ShowPart()
    {
        var to = double.IsNaN(Part) ? 1 : Math.Clamp(Part, 0, 1);
        var ease = IsVisible && to > (double)GetValue(LitProperty);
        BeginAnimation(LitProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ease ? 300 : 0)));
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Drawn for 26 px; larger ones are the same picture with slimmer lines.
        double side = Math.Min(ActualWidth, ActualHeight), s = side / 26, slim = s > 1 ? Math.Pow(s, -0.3) : 1;
        double ring = (double)GetValue(RingProperty), check = (double)GetValue(CheckProperty), k = 20.0 / 24 * s; // the arrow is drawn in a 24 x 24 box
        var c = new Point(ActualWidth / 2, ActualHeight / 2);

        // Inside the circle the arrow is smaller, and sits in the middle.
        var size = k * (1 - 0.2 * ring);
        if (check < 0.45)
        {
            dc.PushOpacity(1 - check / 0.45);
            dc.PushTransform(new MatrixTransform(size, 0, 0, size, c.X - 12 * size, c.Y - (12 - 2.5 * ring) * size));
            dc.DrawGeometry(null, Line(2.1 / (1 - 0.1 * ring) * slim), Arrow);
            dc.Pop();
            dc.Pop();
        }
        if (check > 0.3) WriteCheck(dc, c, size, 2.4 * size * slim, (check - 0.3) / 0.7);

        if (ring < 0.999)
        {
            // The line under it, drawing in to its middle.
            dc.PushOpacity(1 - ring);
            var half = 7.5 * k * (1 - ring);
            dc.DrawLine(Line(2.1 * k * slim), new Point(c.X - half, c.Y + 8 * k), new Point(c.X + half, c.Y + 8 * k));
            dc.Pop();
        }
        if (ring <= 0.001) return;
        double radius = (side / 2 - 1.3 * s) * (0.7 + 0.3 * ring), turn = (double)GetValue(TurnProperty) / 360, lit = (double)GetValue(LitProperty),
               glow = ring * (double)GetValue(GlowProperty) * (1 - check), dot = 1.15 * s * Math.Sqrt(12.0 / Dots);
        for (var i = 0; i < Dots && glow > 0.01; i++)
        {
            var at = (turn + (double)i / Dots) % 1; // from the top, in turns
            // The circle turns, but what's lit of it stays put: each dot lights up past the top and fades where the lit part ends.
            var on = double.IsNaN(Part) ? 1 : Math.Min(Math.Clamp(lit * (Dots + 1) - at * Dots, 0, 1), Math.Clamp(Math.Max(at * Dots, (lit - 1) * Dots + 1), 0, 1));
            dc.PushOpacity(glow * (0.26 + 0.74 * on));
            dc.DrawEllipse(Foreground, null, new Point(c.X + radius * Math.Sin(at * 2 * Math.PI), c.Y - radius * Math.Cos(at * 2 * Math.PI)), dot * (0.7 + 0.3 * on), dot * (0.7 + 0.3 * on));
            dc.Pop();
        }
        if (check <= 0.01) return;
        dc.PushOpacity(check * ring);
        dc.DrawEllipse(null, Line(1.9 * k * slim), c, radius, radius);
        dc.Pop();
    }

    private void WriteCheck(DrawingContext dc, Point c, double size, double width, double written)
    {
        Point At(double x, double y) => new(c.X + (x - 12) * size, c.Y + (y - 12) * size);
        Point a = At(7.2, 12.4), b = At(10.5, 15.7), e = At(16.8, 8.9);
        var pen = Line(width);
        const double first = 0.34; // the short stroke's part of it
        dc.DrawLine(pen, a, a + (b - a) * Math.Min(1, written / first));
        if (written > first) dc.DrawLine(pen, b, b + (e - b) * ((written - first) / (1 - first)));
    }

    private Pen Line(double width) => new(Foreground, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    private static readonly Geometry Arrow = MakeArrow();

    private static Geometry MakeArrow()
    {
        var g = Geometry.Parse("M12,3.5 V15 M7,10.5 L12,15.5 L17,10.5");
        g.Freeze();
        return g;
    }
}
