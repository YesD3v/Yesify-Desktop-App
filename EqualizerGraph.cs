// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Yesify;

/// <summary>
/// The equalizer's five bands as a curve with a handle on each: drag a handle up or down (-12 to +12 dB,
/// in half-dB steps), double-click it to set it back to 0. Drawn by hand (no templates), so it stays light.
/// </summary>
public sealed class EqualizerGraph : FrameworkElement
{
    public static readonly DependencyProperty GainsProperty = DependencyProperty.Register(nameof(Gains), typeof(double[]), typeof(EqualizerGraph),
        new FrameworkPropertyMetadata(new double[5], FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(EqualizerGraph),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(EqualizerGraph),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public double[] Gains { get => (double[])GetValue(GainsProperty); set => SetValue(GainsProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    /// <summary>Off: the curve is drawn dimmed (dragging a band turns the equalizer on).</summary>
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    private static readonly string[] Labels = ["60", "230", "910", "3.6k", "14k"];
    private const double Max = 12, Top = 18, Bottom = 26, Side = 28;
    private int _dragging = -1;

    public EqualizerGraph()
    {
        Height = 190;
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    private double X(int band) => Side + band * (ActualWidth - 2 * Side) / 4;
    private double Y(double db) => Top + (Max - db) / (2 * Max) * (ActualHeight - Top - Bottom);
    private double Db(double y) => Math.Round(Math.Clamp(Max - (y - Top) / (ActualHeight - Top - Bottom) * 2 * Max, -Max, Max) * 2) / 2;

    private int BandAt(Point p)
    {
        var step = (ActualWidth - 2 * Side) / 4;
        var band = (int)Math.Round((p.X - Side) / step);
        return band is >= 0 and < 5 && Math.Abs(p.X - X(band)) < step / 2 ? band : -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var band = BandAt(e.GetPosition(this));
        if (band < 0) return;
        if (e.ClickCount == 2) { SetBand(band, 0); e.Handled = true; return; }
        _dragging = band;
        CaptureMouse();
        SetBand(band, Db(e.GetPosition(this).Y));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging >= 0 && e.LeftButton == MouseButtonState.Pressed) SetBand(_dragging, Db(e.GetPosition(this).Y));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _dragging = -1;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _dragging = -1;
        InvalidateVisual();
    }

    private void SetBand(int band, double db)
    {
        var gains = (double[])(Gains ?? new double[5]).Clone();
        if (gains.Length < 5) Array.Resize(ref gains, 5);
        if (Math.Abs(gains[band] - db) < 0.01 && IsActive) return;
        gains[band] = db;
        Gains = gains; // the binding hands it to the settings, which change the sound at once
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 2 * Side + 10 || h < Top + Bottom + 10) return;
        var gains = Gains is { Length: >= 5 } g ? g : new double[5];
        var accent = (Accent as SolidColorBrush)?.Color ?? Colors.White;
        var dim = IsActive ? 1.0 : 0.45;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // hit area, and the grid: -12, 0 and +12 dB, and a line for each band
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var faint = new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 1);
        var zero = new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 1) { DashStyle = new DashStyle([3, 3], 0) };
        foreach (var db in new[] { Max, -Max }) dc.DrawLine(faint, new Point(Side - 12, Y(db)), new Point(w - Side + 12, Y(db)));
        dc.DrawLine(zero, new Point(Side - 12, Y(0)), new Point(w - Side + 12, Y(0)));
        for (var b = 0; b < 5; b++) dc.DrawLine(faint, new Point(X(b), Y(Max)), new Point(X(b), Y(-Max)));

        // the curve through the five handles (Catmull-Rom, so it's smooth), and the area to the 0 line
        var pts = Enumerable.Range(0, 5).Select(b => new Point(X(b), Y(gains[b]))).ToArray();
        var curve = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var c = curve.Open()) Curve(c, pts, false);
        using (var f = fill.Open()) Curve(f, pts, true);
        curve.Freeze(); fill.Freeze();
        var area = new LinearGradientBrush(Color.FromArgb((byte)(90 * dim), accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B), 90);
        dc.DrawGeometry(area, null, fill);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * dim), accent.R, accent.G, accent.B)), 2.5) { LineJoin = PenLineJoin.Round }, curve);

        // handles and labels
        var text = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255));
        var strong = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
        var face = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        for (var b = 0; b < 5; b++)
        {
            var p = pts[b];
            var r = _dragging == b ? 8.5 : 7;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(255 * dim), accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(Color.FromArgb(230, 12, 12, 14)), 2.5), p, r, r);
            var label = new FormattedText(Labels[b], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 11.5, text, dpi);
            dc.DrawText(label, new Point(p.X - label.Width / 2, h - Bottom + 8));
            if (_dragging == b || Math.Abs(gains[b]) > 0.01)
            {
                var v = gains[b];
                var value = new FormattedText((v > 0 ? "+" : "") + v.ToString("0.#", CultureInfo.InvariantCulture), CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, face, 11, _dragging == b ? strong : text, dpi);
                var above = p.Y - r - 4 - value.Height;
                dc.DrawText(value, new Point(p.X - value.Width / 2, above < 0 ? p.Y + r + 3 : above));
            }
        }
    }

    /// <summary>A smooth line through the points; closed down to the 0 dB line for the fill.</summary>
    private void Curve(StreamGeometryContext c, Point[] p, bool toZero)
    {
        c.BeginFigure(toZero ? new Point(p[0].X, Y(0)) : p[0], toZero, toZero);
        if (toZero) c.LineTo(p[0], false, false);
        for (var i = 0; i < p.Length - 1; i++)
        {
            var p0 = p[Math.Max(0, i - 1)]; var p1 = p[i]; var p2 = p[i + 1]; var p3 = p[Math.Min(p.Length - 1, i + 2)];
            var c1 = new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6);
            var c2 = new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6);
            c.BezierTo(c1, c2, p2, true, true);
        }
        if (toZero) c.LineTo(new Point(p[^1].X, Y(0)), false, false);
    }
}
