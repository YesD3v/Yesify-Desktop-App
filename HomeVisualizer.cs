// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Yesify.Services;

namespace Yesify;

/// <summary>
/// Home's visualizer, in the accent color, moving with what plays (as set in Settings, Appearance):
/// <list type="bullet">
/// <item>"circle": the playing cover in a ring of thin bars, lows at the top and highs at the bottom, mirrored left
/// and right; the cover swells a little on every beat.</item>
/// <item>"bars": five thick, rounded bars, lows to highs, growing from the middle.</item>
/// <item>"wave": many thin bars, lows to highs, mirrored around a middle line and shading from the accent to a
/// light version of it.</item>
/// </list>
/// Each bar follows its own recent loudness, so quiet highs move as much as the bass. Drawn into one drawing that's
/// replaced every frame (nothing is laid out again), only while it's on screen and <see cref="IsActive"/>. Paused,
/// it settles and stops, and looks now and then whether music has started again.
/// </summary>
public sealed class HomeVisualizer : FrameworkElement
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(HomeVisualizer),
        new PropertyMetadata(true, (d, _) => ((HomeVisualizer)d).UpdateRunning()));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(nameof(Mode), typeof(string), typeof(HomeVisualizer),
        new PropertyMetadata("circle", (d, _) => ((HomeVisualizer)d).ModeChanged()));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(HomeVisualizer),
        new PropertyMetadata(Brushes.White, (d, _) => ((HomeVisualizer)d).Recolor()));

    public static readonly DependencyProperty CoverUrlProperty = DependencyProperty.Register(nameof(CoverUrl), typeof(string), typeof(HomeVisualizer),
        new PropertyMetadata(null, (d, e) => AsyncImage.SetBackgroundUrl(((HomeVisualizer)d)._cover, (string?)e.NewValue)));

    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    /// <summary>"circle", "bars" or "wave".</summary>
    public string Mode { get => (string)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }

    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    /// <summary>The cover in the middle of the circle.</summary>
    public string? CoverUrl { get => (string?)GetValue(CoverUrlProperty); set => SetValue(CoverUrlProperty, value); }

    private const int Bands = 36;          // what HalftoneWave.Source fills
    private const int Spokes = 72;         // around the circle
    private const int WaveBars = 32;       // across the waveform
    private const double Resting = 0.07;   // how far everything reaches while nothing plays

    private readonly float[] _raw = new float[Bands];
    private readonly double[] _level = new double[Bands];  // quick up, softer down
    private readonly double[] _loud = new double[Bands];   // each band's recent loudest: what "full" is for it
    private readonly double[] _bars = new double[5];
    private readonly double[] _barsLoud = new double[5];
    private double _beat, _floor = 0.2;

    private readonly DrawingGroup _drawing = new();
    private readonly Border _cover = new() { ClipToBounds = false, IsHitTestVisible = false };
    private readonly ScaleTransform _coverSwell = new(1, 1);
    private Brush _fill = Brushes.White, _waveFill = Brushes.White;
    private Color _deep = Colors.White, _pale = Colors.White;
    private double _waveWidth;
    private Pen _spoke = new(Brushes.White, 3.2);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _last, _still;
    private TimeSpan _lastFrame;
    private bool _running, _animating;
    private DispatcherTimer? _ear;

    public HomeVisualizer()
    {
        IsHitTestVisible = false;
        AsyncImage.SetWidth(_cover, 240);
        _cover.RenderTransform = _coverSwell;
        _cover.RenderTransformOrigin = new Point(0.5, 0.5);
        AddVisualChild(_cover);
        Array.Fill(_loud, 0.15);
        Array.Fill(_barsLoud, 0.15);
        Loaded += (_, _) => { Recolor(); UpdateRunning(); };
        Unloaded += (_, _) => UpdateRunning();
        IsVisibleChanged += (_, _) => UpdateRunning();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _cover;

    protected override Size MeasureOverride(Size availableSize)
    {
        _cover.Measure(availableSize);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var d = CoverSize(finalSize);
        _cover.CornerRadius = new CornerRadius(d / 2);
        _cover.Arrange(new Rect((finalSize.Width - d) / 2, (finalSize.Height - d) / 2, d, d));
        _cover.Visibility = Mode == "circle" ? Visibility.Visible : Visibility.Hidden;
        Draw();
        return finalSize;
    }

    private static double CoverSize(Size s) => Math.Max(0, Math.Min(s.Width, s.Height) * 0.40);

    protected override void OnRender(DrawingContext dc) => dc.DrawDrawing(_drawing);

    private void ModeChanged()
    {
        _cover.Visibility = Mode == "circle" ? Visibility.Visible : Visibility.Hidden;
        Draw();
        BeginAnimation(OpacityProperty, Motion.Between(0, 1, 320)); // the new one fades in
    }

    private void Recolor()
    {
        var c = (Accent as SolidColorBrush)?.Color ?? Colors.White;
        _fill = Frozen(new SolidColorBrush(c));
        _spoke = Frozen(new Pen(_fill, 3.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        // Like the picture: from the color itself on the left to a light version of it on the right.
        var deep = Theme.IsLightAt(this) ? Theme.Mix(c, Colors.Black, 0.15) : Theme.Mix(c, Colors.Black, 0.35);
        var pale = Theme.IsLightAt(this) ? Theme.Mix(c, Colors.White, 0.45) : Theme.Mix(c, Colors.White, 0.70);
        (_deep, _pale, _waveWidth) = (deep, pale, 0); // (the waveform's shading is made again for its width)
        Draw();
    }

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    // ---------------------------------------------------------------- running

    private void UpdateRunning()
    {
        var run = IsActive && IsVisible && IsLoaded;
        if (run == _running) return;
        _running = run;
        _still = 0;
        Listen(false);
        Animate(run);
    }

    private void Animate(bool on)
    {
        if (on == _animating) return;
        _animating = on;
        if (on)
        {
            _last = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnFrame;
        }
        else CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>Settled and quiet: look now and then whether the music has started again.</summary>
    private void Listen(bool on)
    {
        if (on && _ear == null)
        {
            _ear = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _ear.Tick += (_, _) =>
            {
                if (HalftoneWave.Source?.Invoke(_raw) != true) return;
                Listen(false);
                _still = 0;
                if (_running) Animate(true);
            };
        }
        if (_ear != null) _ear.IsEnabled = on;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // Once per frame shown (the event can come more than once for the same one).
        if (e is RenderingEventArgs { RenderingTime: var frame })
        {
            if (frame == _lastFrame) return;
            _lastFrame = frame;
        }
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _last, 0, 0.1);
        _last = now;
        var live = HalftoneWave.Source?.Invoke(_raw) == true;
        Step(dt, live);
        Draw();
        // Nothing playing and everything settled: it rests (and costs nothing) until music starts.
        _still = live ? 0 : _still + dt;
        if (_still < 1.6) return;
        Animate(false);
        Listen(true);
    }

    /// <summary>Moves everything on by <paramref name="dt"/> seconds.</summary>
    internal void Step(double dt, bool live)
    {
        double bass = 0, all = 0;
        for (var b = 0; b < Bands; b++)
        {
            var target = live ? _raw[b] : 0;
            var k = target > _level[b] ? 1 - Math.Exp(-dt * 30) : 1 - Math.Exp(-dt * 7);
            _level[b] += (target - _level[b]) * k;
            // Its loudest lately: jumps up, sinks over a few seconds (never below a floor, so silence stays still).
            _loud[b] = Math.Max(Math.Max(_level[b], 0.08), _loud[b] * Math.Exp(-dt * 0.35));
            if (b < 6) bass += _level[b] / 6;
            all += _level[b] / Bands;
        }
        _floor += (bass - _floor) * (1 - Math.Exp(-dt * 1.5));
        var hit = live ? Math.Clamp((bass - _floor) * 4.2, 0, 1) : 0;
        _beat += (hit - _beat) * (hit > _beat ? 1 - Math.Exp(-dt * 40) : 1 - Math.Exp(-dt * 7.5));

        // Five bars: lows to highs, each in its own range of bands.
        ReadOnlySpan<int> from = [0, 3, 7, 13, 22, Bands];
        for (var i = 0; i < 5; i++)
        {
            double sum = 0;
            for (var b = from[i]; b < from[i + 1]; b++) sum += _level[b];
            var v = sum / (from[i + 1] - from[i]);
            _barsLoud[i] = Math.Max(Math.Max(v, 0.08), _barsLoud[i] * Math.Exp(-dt * 0.35));
            _bars[i] = v;
        }

        _coverSwell.ScaleX = _coverSwell.ScaleY = 1 + 0.07 * _beat;
    }

    /// <summary>How far band <paramref name="b"/> reaches now, 0..1, against its own loudest.</summary>
    private double Reach(double b)
    {
        var i = Math.Clamp((int)b, 0, Bands - 1);
        var j = Math.Min(Bands - 1, i + 1);
        var f = b - i;
        var a = _level[i] / _loud[i];
        var c = _level[j] / _loud[j];
        return Math.Clamp(Resting + (1 - Resting) * Math.Pow(a + (c - a) * f, 1.6), 0, 1);
    }

    // ---------------------------------------------------------------- drawing

    private void Draw()
    {
        var size = RenderSize;
        if (size.Width < 2 || size.Height < 2) return;
        using var dc = _drawing.Open();
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(size)); // keeps the drawing's place the same
        switch (Mode)
        {
            case "bars": DrawBars(dc, size); break;
            case "wave": DrawWave(dc, size); break;
            default: DrawCircle(dc, size); break;
        }
    }

    private void DrawCircle(DrawingContext dc, Size size)
    {
        var center = new Point(size.Width / 2, size.Height / 2);
        var inner = CoverSize(size) / 2 + 10 + 4 * _beat;
        var room = Math.Min(size.Width, size.Height) / 2 - inner - 4;
        for (var i = 0; i < Spokes; i++)
        {
            var angle = (i + 0.5) / Spokes * 2 * Math.PI;                 // 0 at the top, going round
            var band = Math.Abs(Math.Sin(angle / 2)) * (Bands - 1);       // lows at the top, highs at the bottom, both sides alike
            var reach = Reach(band);
            var (sin, cos) = Math.SinCos(angle);
            var from = new Point(center.X + sin * inner, center.Y - cos * inner);
            var length = 3 + room * reach;
            var to = new Point(center.X + sin * (inner + length), center.Y - cos * (inner + length));
            dc.PushOpacity(0.45 + 0.55 * reach);
            dc.DrawLine(_spoke, from, to);
            dc.Pop();
        }
    }

    private void DrawBars(DrawingContext dc, Size size)
    {
        const double Width = 22, Gap = 13;
        var left = (size.Width - (5 * Width + 4 * Gap)) / 2;
        var middle = size.Height / 2;
        var tallest = size.Height * 0.5;
        for (var i = 0; i < 5; i++)
        {
            var reach = Math.Clamp(Resting + (1 - Resting) * Math.Pow(_bars[i] / _barsLoud[i], 1.5), Resting, 1);
            var h = Math.Max(Width, tallest * reach);
            dc.DrawRoundedRectangle(_fill, null, new Rect(left + i * (Width + Gap), middle - h / 2, Width, h), Width / 2, Width / 2);
        }
    }

    /// <summary>Like the bars, but many thin ones (lows to highs), mirrored around a middle line and shaded across.</summary>
    private void DrawWave(DrawingContext dc, Size size)
    {
        const double Width = 4, Gap = 5;
        var row = WaveBars * (Width + Gap) - Gap;
        var left = (size.Width - row) / 2;
        if (_waveWidth != row)
        {
            // One shading across the whole row (not one inside each bar).
            _waveWidth = row;
            _waveFill = Frozen(new LinearGradientBrush(_deep, _pale, new Point(left, 0), new Point(left + row, 0)) { MappingMode = BrushMappingMode.Absolute });
        }
        var middle = size.Height / 2;
        var tallest = size.Height * 0.55;
        for (var i = 0; i < WaveBars; i++)
        {
            var h = Math.Max(Width, tallest * Reach((double)i / (WaveBars - 1) * (Bands - 1)));
            dc.DrawRoundedRectangle(_waveFill, null, new Rect(left + i * (Width + Gap), middle - h / 2, Width, h), Width / 2, Width / 2);
        }
    }
}
