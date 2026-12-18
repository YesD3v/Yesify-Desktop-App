// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Yesify.Services;

namespace Yesify;

/// <summary>
/// Home's visualizer: the playing cover as a cloud of dots in the accent color that moves with what Yesify is
/// playing. Its edge reaches out with the spectrum of the sound coming out of the speakers (lows at the top,
/// highs at the bottom, mirrored left and right), and every beat swells the dots from the middle outward.
/// Paused, it breathes slowly.
/// <para>The app works out each dot's size (a few thousand, a fraction of a millisecond) and the graphics card
/// paints them (Shaders/HalftoneWave.fx). Only runs while it's on screen and <see cref="IsActive"/>.</para>
/// </summary>
public sealed class HalftoneWave : FrameworkElement
{
    /// <summary>Where the levels come from (set once by the window): fills the bands, false when nothing plays.</summary>
    public static Func<float[], bool>? Source { get; set; }

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(HalftoneWave),
        new PropertyMetadata(true, (d, _) => ((HalftoneWave)d).UpdateRunning()));

    public static readonly DependencyProperty CoverUrlProperty = DependencyProperty.Register(nameof(CoverUrl), typeof(string), typeof(HalftoneWave),
        new PropertyMetadata(null, (d, e) => { _ = ((HalftoneWave)d).LoadCoverAsync(); }));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(HalftoneWave),
        new PropertyMetadata(Brushes.White, (d, _) => ((HalftoneWave)d).Upload()));

    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    /// <summary>The cover the dots draw.</summary>
    public string? CoverUrl { get => (string?)GetValue(CoverUrlProperty); set => SetValue(CoverUrlProperty, value); }

    /// <summary>The dots' color (a solid brush).</summary>
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    /// <summary>On the sleep screen: hold still (and use nothing) while no music plays, instead of breathing.</summary>
    public bool StillWhenQuiet { get; set; }

    /// <summary>One dot's square.</summary>
    public double Cell { get; set; } = 6;

    private const int Bands = 36;
    private readonly float[] _raw = new float[Bands];
    private readonly double[] _level = new double[Bands];   // what's shown: quick up, softer down
    private readonly double[] _usual = new double[Bands];   // each band's recent average: what a hit stands out from
    private readonly double[] _reach = new double[Bands + 1]; // how far the cloud's edge is, per band
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _last, _beat, _floor = 0.25;
    private double _rest = 1; // 1 = paused (the cloud rests at a good size), 0 = playing
    private TimeSpan _lastFrame;
    private bool _running;

    // The beat over the last moments, newest at _head: the further out a dot is, the later it feels it.
    private const int HistoryRate = 120; // per second
    private readonly double[] _history = new double[64];
    private int _head;
    private double _historyDue;

    public HalftoneWave()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            Build();
            UpdateRunning();
        };
        Unloaded += (_, _) => UpdateRunning();
        IsVisibleChanged += (_, _) => UpdateRunning();
    }

    private void UpdateRunning()
    {
        var run = IsActive && IsVisible && IsLoaded;
        if (run == _running) return;
        _running = run;
        _quiet = 0;
        Listen(false);
        Animate(run);
    }

    private bool _animating;

    private void Animate(bool on)
    {
        if (on == _animating) return;
        _animating = on;
        if (on) CompositionTarget.Rendering += OnFrame;
        else CompositionTarget.Rendering -= OnFrame;
    }

    private double _quiet; // seconds since anything played
    private System.Windows.Threading.DispatcherTimer? _ear;

    /// <summary>Settled and quiet: look now and then whether the music has started again.</summary>
    private void Listen(bool on)
    {
        if (on && _ear == null)
        {
            _ear = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _ear.Tick += (_, _) =>
            {
                if (Source?.Invoke(_raw) != true) return;
                Listen(false);
                _quiet = 0;
                if (_running) Animate(true);
            };
        }
        if (_ear != null) _ear.IsEnabled = on;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // Once per frame the screen shows (this event can fire more than once for the same frame). It must not
        // skip frames on its own: a frame where nothing changes throws WPF's frame timing off, which stutters.
        if (e is RenderingEventArgs { RenderingTime: var frame })
        {
            if (frame == _lastFrame) return;
            _lastFrame = frame;
        }
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _last, 0.1);
        _last = now;
        var live = Source?.Invoke(_raw) == true;
        Step(now, dt, live);
        Upload();
        _quiet = live ? 0 : _quiet + dt;
        if (!StillWhenQuiet || _quiet < 1.5) return;
        Animate(false);
        Listen(true);
    }

    /// <summary>Moves everything on by <paramref name="dt"/> seconds.</summary>
    internal void Step(double now, double dt, bool live)
    {
        _rest += ((live ? 0 : 1) - _rest) * (1 - Math.Exp(-dt * 4));
        double bass = 0;
        for (var b = 0; b < Bands; b++)
        {
            // Paused: a slow, gentle breathing wave instead of the music.
            var target = live ? _raw[b] : 0.10 + 0.07 * Math.Sin(now * 1.3 + b * 0.45);
            // Quick attack, soft release.
            var k = target > _level[b] ? 1 - Math.Exp(-dt * 34) : 1 - Math.Exp(-dt * 8);
            _level[b] += (target - _level[b]) * k;
            _usual[b] += (target - _usual[b]) * (1 - Math.Exp(-dt * 1.4));
            if (b < 6) bass += _level[b] / 6;
        }
        // The beat: lows above their recent average.
        _floor += (bass - _floor) * (1 - Math.Exp(-dt * 1.5));
        var hit = live ? Math.Clamp((bass - _floor) * 4.2, 0, 1) : 0;
        _beat += (hit - _beat) * (hit > _beat ? 1 - Math.Exp(-dt * 40) : 1 - Math.Exp(-dt * 7.5));
        for (_historyDue += dt * HistoryRate; _historyDue >= 1; _historyDue--)
        {
            _head = (_head + _history.Length - 1) % _history.Length;
            _history[_head] = live ? _beat : 0.10 + 0.10 * Math.Sin(now * 1.6);
        }
        // The edge, all the way round: how loud each pitch is, and above all how much louder than a moment ago.
        for (var b = 0; b < Bands; b++)
        {
            var left = _level[Math.Max(0, b - 1)] - _usual[Math.Max(0, b - 1)];
            var right = _level[Math.Min(Bands - 1, b + 1)] - _usual[Math.Min(Bands - 1, b + 1)];
            var jump = 0.5 * (_level[b] - _usual[b]) + 0.25 * (left + right);
            var edge = 0.46 + 0.26 * _level[b] + (jump > 0 ? 0.85 : 0.45) * jump + 0.13 * _beat + 0.24 * _rest;
            // Softly held inside its area, so a huge hit never flattens against the sides.
            _reach[b] = edge < 0.8 ? edge : 0.8 + 0.22 * (1 - Math.Exp((0.8 - edge) / 0.22));
        }
        _reach[Bands] = _reach[Bands - 1];
        if (_light.Length > 0)
        {
            var ease = 1 - Math.Exp(-dt * 5); // a new cover eases in
            for (var i = 0; i < _light.Length; i++) _light[i] += (_lightTo[i] - _light[i]) * (float)ease;
        }
    }

    // ---------------------------------------------------------------- the dots

    private static PixelShader? _shader;
    private Layer? _layer;
    private WriteableBitmap? _dots;
    private byte[] _pixels = [];
    private int _columns, _rows;
    // Per dot: distance from the middle (0..1), which band its direction is, and the cover's brightness there.
    private float[] _away = [], _pitch = [], _light = [], _lightTo = [];
    private BitmapSource? _grey;

    private void Build()
    {
        if (_layer != null || !RenderCapability.IsPixelShaderVersionSupported(2, 0)) return;
        try
        {
            if (_shader == null)
            {
                _shader = new PixelShader { UriSource = new Uri("pack://application:,,,/Yesify;component/Shaders/HalftoneWave.ps") };
                _shader.Freeze();
            }
        }
        catch
        {
            return; // no shaders: no dots
        }
        _layer = new Layer(new DotsEffect(_shader));
        AddVisualChild(_layer);
        InvalidateMeasure();
        InvalidateArrange();
        _ = LoadCoverAsync();
    }

    private async Task LoadCoverAsync()
    {
        var url = CoverUrl;
        var cover = await CoverColors.GetBackdropAsync(url);
        if (url != CoverUrl) return;
        _grey = cover.Grey ?? CoverColors.Glow;
        SampleCover();
        if (!_running)
        {
            _lightTo.CopyTo(_light, 0);
            Upload();
        }
    }

    /// <summary>One dot per cell for this size.</summary>
    private void LayDots(Size size)
    {
        int columns = (int)Math.Round(size.Width / Cell), rows = (int)Math.Round(size.Height / Cell);
        if (_layer == null || columns < 2 || rows < 2 || columns == _columns && rows == _rows) return;
        (_columns, _rows) = (columns, rows);
        var n = columns * rows;
        _pixels = new byte[n * 4];
        (_away, _pitch, _light, _lightTo) = (new float[n], new float[n], new float[n], new float[n]);
        for (var i = 0; i < n; i++)
        {
            double x = (i % columns + 0.5) / columns * 2 - 1, y = (i / columns + 0.5) / rows * 2 - 1;
            _away[i] = (float)Math.Sqrt(x * x + y * y);
            _pitch[i] = (float)(Math.Abs(Math.Atan2(x, -y)) / Math.PI * (Bands - 1)); // 0 straight up, the last band straight down
        }
        SampleCover();
        _lightTo.CopyTo(_light, 0);
        _dots = new WriteableBitmap(columns, rows, 96, 96, PixelFormats.Bgra32, null);
        var brush = new ImageBrush(_dots) { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        _layer.Dots.Map = brush;
    }

    private void SampleCover()
    {
        if (_columns == 0) return;
        var from = new FormatConvertedBitmap(_grey ?? CoverColors.Glow, PixelFormats.Bgra32, null, 0);
        int w = from.PixelWidth, h = from.PixelHeight;
        var px = new byte[w * h * 4];
        from.CopyPixels(px, w * 4, 0);
        var side = Math.Min(w, h); // the square in the middle
        for (var i = 0; i < _lightTo.Length; i++)
        {
            double x = (i % _columns + 0.5) / _columns, y = (i / _columns + 0.5) / _rows;
            var sx = Math.Clamp((int)((w - side) / 2.0 + x * side), 0, w - 1);
            var sy = Math.Clamp((int)((h - side) / 2.0 + y * side), 0, h - 1);
            _lightTo[i] = px[(sy * w + sx) * 4] / 255f;
        }
    }

    private void Upload()
    {
        if (_layer == null || _dots == null) return;
        // On paper the dots are ink: the dark parts of the cover are the big ones, and the beat doesn't turn them white.
        var paper = Theme.IsLightAt(this);
        var negative = paper && _grey != null;
        for (var i = 0; i < _away.Length; i++)
        {
            var r = _away[i];
            double size = 0, inside = 0, hit = 0;
            if (r < 1.02)
            {
                var b = (int)_pitch[i];
                var edge = _reach[b] + (_reach[b + 1] - _reach[b]) * (_pitch[i] - b);
                inside = Math.Clamp((edge - r) * 2.5 + 0.10, 0, 1) * Math.Clamp((1.02 - r) * 12, 0, 1);
                if (inside > 0)
                {
                    inside = inside * inside * (3 - 2 * inside);
                    // Each ring of dots feels the beat a little after the one inside it (a quarter second to the rim).
                    hit = _history[(_head + (int)(r * 0.26 * HistoryRate)) % _history.Length];
                    size = inside * (0.28 + 0.50 * (negative ? 1 - _light[i] : _light[i]) + 0.52 * hit);
                }
            }
            var k = i * 4;
            _pixels[k] = paper ? (byte)0 : (byte)(Math.Clamp(hit - 0.35, 0, 0.6) * 0.5 * 255);
            _pixels[k + 1] = (byte)((0.5 + 0.5 * inside) * 255);
            _pixels[k + 2] = (byte)(Math.Min(1, size) * 255);
            _pixels[k + 3] = 255;
        }
        _dots.WritePixels(new Int32Rect(0, 0, _columns, _rows), _pixels, _columns * 4, 0);

        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var c = (Accent as SolidColorBrush)?.Color ?? Colors.White;
        _layer.Dots.Grid = new Point4D(_columns, _rows, Cell / 2 * scale, 0);
        _layer.Dots.Accent = new Point4D(c.R / 255.0, c.G / 255.0, c.B / 255.0, 1);
    }

    protected override int VisualChildrenCount => _layer != null ? 1 : 0;

    protected override Visual GetVisualChild(int index) => _layer!;

    protected override Size MeasureOverride(Size availableSize)
    {
        _layer?.Measure(availableSize);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _layer?.Arrange(new Rect(finalSize));
        LayDots(finalSize);
        if (_last == 0) Step(0, 0.1, false);
        Upload();
        return finalSize;
    }

    /// <summary>An empty area the size of the cloud, which its shader paints.</summary>
    private sealed class Layer : FrameworkElement
    {
        public DotsEffect Dots { get; }

        public Layer(DotsEffect effect)
        {
            Dots = effect;
            Effect = effect;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
    }

    /// <summary>The shader's inputs (see Shaders/HalftoneWave.fx).</summary>
    private sealed class DotsEffect : ShaderEffect
    {
        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(DotsEffect), 0);
        public static readonly DependencyProperty MapProperty = RegisterPixelShaderSamplerProperty(nameof(Map), typeof(DotsEffect), 1, SamplingMode.NearestNeighbor);
        public static readonly DependencyProperty GridProperty = Constant(nameof(Grid), 0);
        public static readonly DependencyProperty AccentProperty = Constant(nameof(Accent), 1);

        private static DependencyProperty Constant(string name, int register) => DependencyProperty.Register(name, typeof(Point4D), typeof(DotsEffect),
            new UIPropertyMetadata(default(Point4D), PixelShaderConstantCallback(register)));

        public DotsEffect(PixelShader shader)
        {
            PixelShader = shader;
            foreach (var p in new[] { InputProperty, MapProperty, GridProperty, AccentProperty }) UpdateShaderValue(p);
        }

        public Brush Map { set => SetValue(MapProperty, value); }
        public Point4D Grid { set => Set(GridProperty, value); }
        public Point4D Accent { set => Set(AccentProperty, value); }

        private void Set(DependencyProperty p, Point4D value)
        {
            if ((Point4D)GetValue(p) != value) SetValue(p, value);
        }
    }
}
