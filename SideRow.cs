// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Yesify;

/// <summary>How a tile looks: a cover with its name under it, or a genre's card.</summary>
public sealed class TileSelector : DataTemplateSelector
{
    public DataTemplate? Tile { get; set; }
    public DataTemplate? Genre { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is Services.HomeItem { Kind: Services.HomeItemKind.MusicCategory } ? Genre : Tile;
}

/// <summary>
/// A row that goes on sideways, so it needs no "Show all": drag it (a flick carries on and lands on a whole
/// tile), tilt the wheel or turn it with Shift, or use the arrows that come up while the pointer is on it. It
/// fades out at whichever edge there's more behind.
/// <para>Only the tiles in sight and the next few are built; more follow as it moves. When the end of what
/// there is comes near, <see cref="NearEnd"/> asks for the rest.</para>
/// <para>With <see cref="ColumnWidth"/> the items are columns that share the width (<see cref="ItemWidth"/>),
/// as many as fit, with the start of the next one showing. Its looks are in App.xaml.</para>
/// </summary>
[TemplatePart(Name = "PART_Scroller", Type = typeof(ScrollViewer))]
public sealed class SideRow : ItemsControl
{
    private const int First = 7;      // tiles built before the width is known
    private const double Fade = 44;   // px the edges fade over
    private const double Peek = 52;   // px of the next column left showing

    // ---------------------------------------------------------------- properties

    /// <summary>Everything in the row. (What's built so far is the ItemsSource, filled from it.)</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(IList), typeof(SideRow), new PropertyMetadata(null, (d, e) => ((SideRow)d).Attach(e.OldValue as IList, e.NewValue as IList)));

    /// <summary>
    /// Set on the page the row is in (it's inherited): the page's margins. The row runs through them to the
    /// page's own edges, and its first tile lines up with everything else.
    /// </summary>
    public static readonly DependencyProperty EdgesProperty = DependencyProperty.RegisterAttached(
        "Edges", typeof(Thickness), typeof(SideRow), new FrameworkPropertyMetadata(new Thickness(), FrameworkPropertyMetadataOptions.Inherits, (d, _) => (d as SideRow)?.ApplyEdges()));

    /// <summary>The padding the items have of their own (for their highlight): they start this much further out, so what's in them lines up.</summary>
    public static readonly DependencyProperty InsetProperty = DependencyProperty.Register(
        nameof(Inset), typeof(double), typeof(SideRow), new PropertyMetadata(0.0, (d, _) => ((SideRow)d).ApplyEdges()));

    /// <summary>For a row of columns: the narrowest one may be. 0: the items have their own width.</summary>
    public static readonly DependencyProperty ColumnWidthProperty = DependencyProperty.Register(
        nameof(ColumnWidth), typeof(double), typeof(SideRow), new PropertyMetadata(0.0, (d, _) => ((SideRow)d).ShareWidth()));

    private static readonly DependencyPropertyKey ItemWidthKey = DependencyProperty.RegisterReadOnly(
        nameof(ItemWidth), typeof(double), typeof(SideRow), new PropertyMetadata(340.0));
    public static readonly DependencyProperty ItemWidthProperty = ItemWidthKey.DependencyProperty;

    /// <summary>Built one tile per idle moment from the start: for rows further down a page, and lists that arrive while something moves.</summary>
    public static readonly DependencyProperty GradualProperty = DependencyProperty.Register(nameof(Gradual), typeof(bool), typeof(SideRow), new PropertyMetadata(false));

    /// <summary>How far down the arrows are centered (the middle of the covers); unset, the middle of the row.</summary>
    public static readonly DependencyProperty MiddleProperty = DependencyProperty.Register(
        nameof(Middle), typeof(double), typeof(SideRow), new PropertyMetadata(double.NaN, (d, _) => ((SideRow)d).PlaceArrows()));

    /// <summary>The last of what there is will be in sight soon.</summary>
    public static readonly RoutedEvent NearEndEvent = EventManager.RegisterRoutedEvent("NearEnd", RoutingStrategy.Direct, typeof(RoutedEventHandler), typeof(SideRow));

    public IList? Source { get => (IList?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public double Inset { get => (double)GetValue(InsetProperty); set => SetValue(InsetProperty, value); }
    public double ColumnWidth { get => (double)GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }
    public double ItemWidth => (double)GetValue(ItemWidthProperty);
    public bool Gradual { get => (bool)GetValue(GradualProperty); set => SetValue(GradualProperty, value); }
    public double Middle { get => (double)GetValue(MiddleProperty); set => SetValue(MiddleProperty, value); }
    public event RoutedEventHandler NearEnd { add => AddHandler(NearEndEvent, value); remove => RemoveHandler(NearEndEvent, value); }

    public static Thickness GetEdges(DependencyObject d) => (Thickness)d.GetValue(EdgesProperty);
    public static void SetEdges(DependencyObject d, Thickness value) => d.SetValue(EdgesProperty, value);

    // ---------------------------------------------------------------- parts

    private readonly ObservableCollection<object> _shown = [];
    private IList? _all;
    private ScrollViewer? _scroller;
    private FrameworkElement? _items, _backSpot, _onSpot;

    public SideRow()
    {
        ItemsSource = _shown;
        MouseEnter += (_, _) => { UpdateArrows(); LookAhead(); };
        MouseLeave += (_, _) => UpdateArrows();
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) Stop(); };
    }

    /// <summary>The row <paramref name="d"/> is in, if any.</summary>
    public static SideRow? Around(DependencyObject? d)
    {
        for (; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is SideRow row) return row;
        return null;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _scroller = GetTemplateChild("PART_Scroller") as ScrollViewer;
        _items = GetTemplateChild("PART_Items") as FrameworkElement;
        _backSpot = GetTemplateChild("PART_BackSpot") as FrameworkElement;
        _onSpot = GetTemplateChild("PART_OnSpot") as FrameworkElement;
        if (GetTemplateChild("PART_Back") is ButtonBase back) back.Click += (_, e) => { Page(-1); e.Handled = true; };
        if (GetTemplateChild("PART_On") is ButtonBase on) on.Click += (_, e) => { Page(1); e.Handled = true; };
        if (_scroller != null)
        {
            _scroller.ScrollChanged += (_, _) => { UpdateFade(); UpdateArrows(); Fill(); };
            _scroller.SizeChanged += (_, _) => { ShareWidth(); Fill(); };
        }
        ApplyEdges();
        PlaceArrows();
    }

    private void ApplyEdges()
    {
        var edges = GetEdges(this);
        Margin = new Thickness(-edges.Left, 0, -edges.Right, 0);
        if (_items != null) _items.Margin = new Thickness(Math.Max(0, edges.Left - Inset), 0, edges.Right, 0);
    }

    private void PlaceArrows()
    {
        foreach (var spot in new[] { _backSpot, _onSpot })
        {
            if (spot == null) continue;
            spot.VerticalAlignment = double.IsNaN(Middle) ? VerticalAlignment.Center : VerticalAlignment.Top;
            spot.Margin = new Thickness(10, double.IsNaN(Middle) ? 0 : Math.Max(0, Middle - spot.Height / 2), 10, 0);
        }
    }

    // ---------------------------------------------------------------- what's built

    private void Attach(IList? old, IList? now)
    {
        // Weakly: the lists belong to the view model, which outlives the window.
        if (old is INotifyCollectionChanged was) CollectionChangedEventManager.RemoveHandler(was, OnSourceChanged);
        if (now is INotifyCollectionChanged will) CollectionChangedEventManager.AddHandler(will, OnSourceChanged);
        Stop();
        _scroller?.ScrollToHorizontalOffset(0);
        _askedAt = -1;
        _all = now;
        _shown.Clear();
        Fill();
    }

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewStartingIndex >= _shown.Count: break;
            case NotifyCollectionChangedAction.Add when e.NewItems is { Count: 1 }:
                _shown.Insert(e.NewStartingIndex, e.NewItems[0]!);
                break;
            case NotifyCollectionChangedAction.Replace when e.NewItems is { Count: 1 }:
                if (e.NewStartingIndex < _shown.Count) _shown[e.NewStartingIndex] = e.NewItems[0]!;
                break;
            case NotifyCollectionChangedAction.Remove when e.OldItems is { } gone:
                for (var i = 0; i < gone.Count && e.OldStartingIndex < _shown.Count; i++) _shown.RemoveAt(e.OldStartingIndex);
                break;
            default:
                _shown.Clear();
                break;
        }
        Fill();
    }

    /// <summary>An item's width, its margin included; 0 until the first one is laid out.</summary>
    private double Step => ColumnWidth > 0 ? ItemWidth : (ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement)?.ActualWidth ?? 0;

    private bool _adding;

    /// <summary>Builds what's in sight and a bit over half a view more.</summary>
    private void Fill()
    {
        if (_all == null) return;
        if (_shown.Count == 0)
        {
            var first = Gradual ? 1 : ColumnWidth > 0 ? 4 : First;
            while (_shown.Count < Math.Min(first, _all.Count)) _shown.Add(_all[_shown.Count]!);
            return; // (laying them out comes back here)
        }
        if (_shown.Count >= Wanted())
        {
            if (_scroller is { HorizontalOffset: > 1 }) LookAhead();
            return;
        }
        if (_adding) return;
        _adding = true;
        // One at a time between frames, so a row on the move never waits for its tiles.
        Dispatcher.BeginInvoke(() =>
        {
            _adding = false;
            if (_all == null || _shown.Count >= Math.Min(_all.Count, Wanted())) return;
            _shown.Add(_all[_shown.Count]!);
            Fill();
        }, DispatcherPriority.Background);
    }

    private int Wanted()
    {
        if (_all == null) return 0;
        var step = Step;
        if (_scroller == null || step < 1) return Math.Min(_all.Count, _shown.Count);
        var reach = Math.Max(_scroller.HorizontalOffset, _moving ? _target : 0) + _scroller.ViewportWidth * 1.6;
        return Math.Min(_all.Count, (int)Math.Ceiling(reach / step) + 1);
    }

    private int _askedAt = -1; // how many there were when the rest was asked for

    /// <summary>Asks for more once everything there is has been built and its end isn't far.</summary>
    private void LookAhead()
    {
        if (_all == null || _scroller == null || _shown.Count < _all.Count || _askedAt == _all.Count) return;
        if (_scroller.ScrollableWidth - _scroller.HorizontalOffset > _scroller.ViewportWidth * 1.4) return;
        _askedAt = _all.Count;
        RaiseEvent(new RoutedEventArgs(NearEndEvent, this));
    }

    /// <summary>Columns: as many as fit side by side share the width.</summary>
    private void ShareWidth()
    {
        if (ColumnWidth <= 0 || _scroller == null || _scroller.ActualWidth < 60) return;
        var room = _scroller.ActualWidth - GetEdges(this).Left - Peek;
        var width = Math.Floor(room / Math.Clamp((int)(room / ColumnWidth), 1, 4));
        var was = ItemWidth;
        if (Math.Abs(width - was) < 0.5) return;
        var at = _scroller.HorizontalOffset / was;
        Stop();
        SetValue(ItemWidthKey, width);
        // The same column stays in front.
        if (at > 0) Dispatcher.BeginInvoke(() => _scroller.ScrollToHorizontalOffset(at * width), DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- edges and arrows

    private LinearGradientBrush? _mask;

    private void UpdateFade()
    {
        if (_scroller == null) return;
        double width = _scroller.ActualWidth, left = Math.Clamp(_scroller.HorizontalOffset / Fade, 0, 1),
               right = Math.Clamp((_scroller.ScrollableWidth - _scroller.HorizontalOffset) / Fade, 0, 1);
        if (width < Fade * 3 || left < 0.01 && right < 0.01)
        {
            _scroller.OpacityMask = null;
            return;
        }
        if (_mask == null)
        {
            _mask = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute };
            for (var i = 0; i < 4; i++) _mask.GradientStops.Add(new GradientStop(Colors.Black, 0));
        }
        Color Edge(double gone) => Color.FromArgb((byte)(255 * (1 - gone)), 0, 0, 0);
        if (_mask.EndPoint.X != width)
        {
            _mask.EndPoint = new Point(width, 0);
            _mask.GradientStops[1].Offset = Fade / width;
            _mask.GradientStops[2].Offset = 1 - Fade / width;
            _mask.GradientStops[3].Offset = 1;
        }
        if (_mask.GradientStops[0].Color != Edge(left)) _mask.GradientStops[0].Color = Edge(left);
        if (_mask.GradientStops[3].Color != Edge(right)) _mask.GradientStops[3].Color = Edge(right);
        _scroller.OpacityMask = _mask;
    }

    private bool _backShown, _onShown;

    private void UpdateArrows()
    {
        if (_scroller == null) return;
        var over = IsMouseOver && !_dragging;
        Show(_backSpot, ref _backShown, over && _scroller.HorizontalOffset > 1, -10);
        Show(_onSpot, ref _onShown, over && _scroller.ScrollableWidth - _scroller.HorizontalOffset > 1, 10);

        static void Show(FrameworkElement? spot, ref bool shown, bool show, double from)
        {
            if (spot == null || shown == show) return;
            shown = show;
            spot.IsHitTestVisible = show;
            if (spot.RenderTransform is not TranslateTransform { IsFrozen: false } move) spot.RenderTransform = move = new TranslateTransform(from, 0);
            spot.BeginAnimation(OpacityProperty, Motion.To(show ? 1 : 0, show ? 200 : 170));
            move.BeginAnimation(TranslateTransform.XProperty, Motion.To(show ? 0 : from, 280));
        }
    }

    // ---------------------------------------------------------------- moving

    private readonly Stopwatch _clock = new();
    private double _position, _target, _rate;
    private bool _moving;

    /// <summary>One view on or back, starting with a whole tile.</summary>
    internal void Page(int way)
    {
        if (_scroller == null) return;
        var step = Step;
        double from = _moving ? _target : _scroller.HorizontalOffset, room = _scroller.ViewportWidth - GetEdges(this).Left;
        var fit = step > 0 ? Math.Max(1, Math.Floor(room / step)) : 1;
        To(step > 0 ? (way > 0 ? Math.Floor((from + 1) / step) + fit : Math.Ceiling((from - 1) / step) - fit) * step : from + way * room * 0.85, 9.5);
    }

    /// <summary>The wheel (with Shift, or tilted) or a touchpad, in pixels.</summary>
    public void Turn(double pixels)
    {
        if (_scroller != null) To((_moving ? _target : _scroller.HorizontalOffset) + pixels, 16);
    }

    /// <param name="rate">1/s: how quickly it closes in.</param>
    private void To(double offset, double rate)
    {
        if (_scroller == null) return;
        // More tiles may be on their way in: it can head past what's built.
        var end = Math.Max(_scroller.ScrollableWidth, (_all?.Count ?? 0) * Step + GetEdges(this).Left + GetEdges(this).Right - _scroller.ViewportWidth);
        _target = Math.Clamp(offset, 0, Math.Max(0, end));
        _rate = rate;
        Fill();
        if (_moving) return;
        _position = _scroller.HorizontalOffset;
        _moving = true;
        _clock.Restart();
        CompositionTarget.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_moving) return;
        _moving = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var dt = Math.Min(0.05, _clock.Elapsed.TotalSeconds);
        _clock.Restart();
        _position += (_target - _position) * (1 - Math.Exp(-_rate * dt));
        _position = Math.Min(_position, _scroller!.ScrollableWidth); // waits for tiles that aren't built yet
        if (Math.Abs(_target - _position) < 0.4)
        {
            _position = _target;
            Stop();
        }
        else if (_position >= _scroller.ScrollableWidth && _shown.Count >= (_all?.Count ?? 0)) Stop();
        _scroller.ScrollToHorizontalOffset(_position);
    }

    // ---------------------------------------------------------------- dragging

    private readonly List<(long At, double X)> _trail = [];
    private Point _from;
    private double _fromOffset;
    private bool _pressed, _dragging;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (_scroller == null || IsArrow(e.OriginalSource as DependencyObject)) return;
        _pressed = true;
        _from = e.GetPosition(this);
        _fromOffset = _scroller.HorizontalOffset;
        _trail.Clear();
        _trail.Add((Environment.TickCount64, _from.X));
        if (!_moving || Math.Abs(_target - _position) < 24) return;
        Stop();
        e.Handled = true; // caught while it was moving: that stops it, and isn't a click on what was passing by
    }

    private bool IsArrow(DependencyObject? d)
    {
        for (; d != null && d != this; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == _backSpot || d == _onSpot) return true;
        return false;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (!_pressed || _scroller == null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressed = false;
            return;
        }
        var at = e.GetPosition(this);
        if (!_dragging)
        {
            var across = Math.Abs(at.X - _from.X);
            if (across < 7 || across < Math.Abs(at.Y - _from.Y) || _scroller.ScrollableWidth < 1) return;
            _dragging = true;
            CaptureMouse(); // taken from the tile that was pressed, so letting go won't click it
            UpdateArrows();
        }
        DragTo(at.X, Environment.TickCount64);
        e.Handled = true;
    }

    internal void DragTo(double x, long now)
    {
        Stop();
        _trail.RemoveAll(t => now - t.At > 110);
        _trail.Add((now, x));
        _scroller!.ScrollToHorizontalOffset(_fromOffset - (x - _from.X));
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        _pressed = false;
        if (!_dragging) return;
        e.Handled = true;
        LetGo();
        ReleaseMouseCapture();
    }

    /// <summary>It carries on at the speed it had, and comes to rest on a whole tile.</summary>
    internal void LetGo()
    {
        if (_trail.Count < 2 || _scroller == null) return;
        var ms = _trail[^1].At - _trail[0].At;
        var speed = ms > 12 ? Math.Clamp((_trail[0].X - _trail[^1].X) / ms * 1000, -5200, 5200) : 0; // px/s
        if (Math.Abs(speed) < 90) return;
        const double ease = 3.4; // closing in at this rate starts at the speed it's going
        var land = _scroller.HorizontalOffset + speed / ease;
        if (Step is var step and > 1) land = (speed > 0 ? Math.Ceiling(land / step) : Math.Floor(land / step)) * step;
        To(land, Math.Clamp(Math.Abs(speed) / Math.Max(1, Math.Abs(land - _scroller.HorizontalOffset)), 2.2, 9));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_dragging || e.OriginalSource != this) return; // (a tile giving it up comes through here too)
        _dragging = _pressed = false;
        UpdateArrows();
    }
}
