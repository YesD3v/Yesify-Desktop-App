// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Yesify;

/// <summary>
/// A color picker: a wheel (hue around, stronger toward the rim) and a bar beside it for how bright. Drag
/// either one; <see cref="Color"/> follows as you drag.
/// </summary>
public sealed class ColorWheel : FrameworkElement
{
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(Color), typeof(ColorWheel),
        new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((ColorWheel)d).OnColorChanged((Color)e.NewValue)));

    public Color Color { get => (Color)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

    private const double Diameter = 168, Gap = 20, BarWidth = 16, Ring = 8; // Ring: the knob's radius, kept inside the edges

    private static BitmapSource? _wheel;
    // Kept as hue / strength / brightness: at the middle (or black) a color alone forgets its hue.
    private double _hue, _strength, _bright = 1;
    private bool _onBar, _own, _queued;

    public ColorWheel()
    {
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Diameter + Gap + BarWidth, Diameter);

    private static Point Center => new(Diameter / 2, Diameter / 2);
    private static double Radius => Diameter / 2 - 1;
    private static Rect Bar => new(Diameter + Gap, 0, BarWidth, Diameter);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // clicks near the edges count too
        dc.DrawImage(_wheel ??= MakeWheel(), new Rect(0, 0, Diameter, Diameter));
        if (_bright < 1) dc.DrawEllipse(Solid(Color.FromArgb((byte)((1 - _bright) * 255), 0, 0, 0)), null, Center, Radius, Radius);

        var bar = new LinearGradientBrush(FromHsv(_hue, _strength, 1), Colors.Black, 90);
        bar.Freeze();
        dc.DrawRoundedRectangle(bar, null, Bar, BarWidth / 2, BarWidth / 2);

        var angle = _hue / 180 * Math.PI;
        var reach = _strength * (Radius - Ring);
        Knob(dc, new Point(Center.X + Math.Cos(angle) * reach, Center.Y + Math.Sin(angle) * reach), Ring);
        Knob(dc, new Point(Bar.X + BarWidth / 2, Ring + (1 - _bright) * (Diameter - 2 * Ring)), Ring - 1);

        void Knob(DrawingContext to, Point at, double r)
        {
            to.DrawEllipse(Solid(FromHsv(_hue, _strength, _bright)), new Pen(Solid(Color.FromArgb(0x80, 0, 0, 0)), 4), at, r, r);
            to.DrawEllipse(null, new Pen(Brushes.White, 2.2), at, r, r);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var at = e.GetPosition(this);
        _onBar = at.X > Diameter + Gap / 2;
        CaptureMouse();
        Drag(at);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) Drag(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Drag(Point at)
    {
        if (_onBar) _bright = 1 - Math.Clamp((at.Y - Ring) / (Diameter - 2 * Ring), 0, 1);
        else
        {
            var d = at - Center;
            if (d.Length > 0.5) _hue = (Math.Atan2(d.Y, d.X) * 180 / Math.PI + 360) % 360;
            _strength = Math.Clamp(d.Length / (Radius - Ring), 0, 1);
        }
        InvalidateVisual();
        // The color itself moves on once per frame at most: a theme change repaints the whole window.
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _queued = false;
            _own = true;
            try { SetCurrentValue(ColorProperty, FromHsv(_hue, _strength, _bright)); }
            finally { _own = false; }
        }, DispatcherPriority.Background);
    }

    private void OnColorChanged(Color c)
    {
        if (_own || IsMouseCaptured) return; // it's what's being dragged
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), span = max - min;
        _bright = max / 255;
        _strength = max > 0 ? span / max : 0;
        if (span > 0)
            _hue = (max == c.R ? (c.G - c.B) / span + 6 : max == c.G ? (c.B - c.R) / span + 2 : (c.R - c.G) / span + 4) * 60 % 360;
        InvalidateVisual();
    }

    private static Color FromHsv(double h, double s, double v)
    {
        double Part(double n)
        {
            var k = (n + h / 60) % 6;
            return v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
        }
        return Color.FromRgb((byte)Math.Round(Part(5) * 255), (byte)Math.Round(Part(3) * 255), (byte)Math.Round(Part(1) * 255));
    }

    private static BitmapSource MakeWheel()
    {
        const int n = (int)Diameter * 2; // sharp on a 200% screen
        var px = new byte[n * n * 4];
        for (var y = 0; y < n; y++)
        for (var x = 0; x < n; x++)
        {
            double dx = x + 0.5 - n / 2.0, dy = y + 0.5 - n / 2.0, r = Math.Sqrt(dx * dx + dy * dy);
            var alpha = Math.Clamp(Radius * 2 - r + 0.5, 0, 1); // a smooth rim
            if (alpha <= 0) continue;
            var c = FromHsv((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, Math.Min(1, r / ((Radius - Ring) * 2)), 1);
            var i = (y * n + x) * 4;
            px[i] = (byte)(c.B * alpha);
            px[i + 1] = (byte)(c.G * alpha);
            px[i + 2] = (byte)(c.R * alpha);
            px[i + 3] = (byte)(alpha * 255);
        }
        var bmp = BitmapSource.Create(n, n, 192, 192, PixelFormats.Pbgra32, null, px, n * 4);
        bmp.Freeze();
        return bmp;
    }

    private static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
