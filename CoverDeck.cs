// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Yesify;

/// <summary>Something with a cover, for a <see cref="CoverDeck"/>.</summary>
public interface IHasCover
{
    string? Cover { get; }
}

/// <summary>
/// A few covers in a stack: the one shown is in front, and the next two look out from behind it. Clicking one of
/// those brings it forward; the one in front slips off to the side and goes to the back.
/// </summary>
public sealed class CoverDeck : Panel
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(IList), typeof(CoverDeck), new PropertyMetadata(null, (d, e) => ((CoverDeck)d).Attach(e.OldValue as IList, e.NewValue as IList)));

    /// <summary>Which one is in front.</summary>
    public static readonly DependencyProperty IndexProperty = DependencyProperty.Register(
        nameof(Index), typeof(int), typeof(CoverDeck), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, e) => ((CoverDeck)d).Turned((int)e.OldValue, (int)e.NewValue)));

    /// <summary>How big the front cover is.</summary>
    public static readonly DependencyProperty SideProperty = DependencyProperty.Register(
        nameof(Side), typeof(double), typeof(CoverDeck), new FrameworkPropertyMetadata(248.0, FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((CoverDeck)d).Build()));

    /// <summary>The front cover was clicked.</summary>
    public static readonly RoutedEvent OpenEvent = EventManager.RegisterRoutedEvent("Open", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(CoverDeck));

    public IList? Source { get => (IList?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public int Index { get => (int)GetValue(IndexProperty); set => SetValue(IndexProperty, value); }
    public double Side { get => (double)GetValue(SideProperty); set => SetValue(SideProperty, value); }
    public event RoutedEventHandler Open { add => AddHandler(OpenEvent, value); remove => RemoveHandler(OpenEvent, value); }

    private const double Shadow = 34; // room around a cover for its shadow

    private sealed class Card
    {
        public required Grid Body;
        public required Border Shade;
        public required ScaleTransform Scale;
        public required TranslateTransform Move;
        public int Ticket; // a way out that's been overtaken doesn't finish
    }

    private readonly List<Card> _cards = [];

    private void Attach(IList? old, IList? now)
    {
        if (old is INotifyCollectionChanged was) CollectionChangedEventManager.RemoveHandler(was, OnSourceChanged);
        if (now is INotifyCollectionChanged will) CollectionChangedEventManager.AddHandler(will, OnSourceChanged);
        Build();
    }

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e) => Build();

    private void Build()
    {
        Children.Clear();
        _cards.Clear();
        if (Source == null) return;
        var side = Side;
        for (var i = 0; i < Source.Count; i++)
        {
            var radius = new CornerRadius(Math.Round(side * 0.073));
            var art = new Border { CornerRadius = radius };
            AsyncImage.SetHold(art, true); // loaded when it's nearly its turn
            AsyncImage.SetWidth(art, (int)(side * 2));
            AsyncImage.SetBackgroundUrl(art, (Source[i] as IHasCover)?.Cover);
            var shade = new Border { CornerRadius = radius, Background = Brushes.Black, Opacity = 0 };
            var cover = new Border { CornerRadius = radius, Margin = new Thickness(Shadow), Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 7, Opacity = 0.5 } };
            cover.SetResourceReference(Border.BackgroundProperty, "WindowBrush");
            cover.Child = new Grid { Children = { art, shade } };
            var card = new Card
            {
                // Drawn once, shadow and all, and moved as a picture.
                Body = new Grid { Width = side + 2 * Shadow, Height = side + 2 * Shadow, Cursor = Cursors.Hand, Children = { cover }, CacheMode = new BitmapCache { RenderAtScale = 1.5 } },
                Shade = shade, Scale = new ScaleTransform(), Move = new TranslateTransform(),
            };
            card.Body.RenderTransformOrigin = new Point(0, 0.5);
            card.Body.RenderTransform = new TransformGroup { Children = { card.Scale, card.Move } };
            var index = i;
            card.Body.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (index == Index) RaiseEvent(new RoutedEventArgs(OpenEvent, this));
                else SetCurrentValue(IndexProperty, index);
            };
            _cards.Add(card);
            Children.Add(card.Body);
        }
        for (var i = 0; i < _cards.Count; i++) Place(i, 0);
    }

    private int Depth(int i, int index) => _cards.Count == 0 ? 0 : ((i - index) % _cards.Count + _cards.Count) % _cards.Count;

    private void Turned(int old, int now)
    {
        if (_cards.Count == 0) return;
        // Forward or back, whichever is the shorter way round.
        var forward = Depth(now, old) <= _cards.Count / 2;
        for (var i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            if (i == old && forward && IsVisible && _cards.Count > 1)
            {
                // Off to the side, then to the back of the stack without being seen.
                var ticket = ++card.Ticket;
                SetZIndex(card.Body, 100);
                card.Body.IsHitTestVisible = false;
                var leave = Motion.To(0, 230);
                leave.Completed += (_, _) =>
                {
                    if (card.Ticket != ticket) return;
                    var at = _cards.IndexOf(card);
                    Place(at, 0);
                    if (Depth(at, Index) <= 2) card.Body.BeginAnimation(OpacityProperty, Motion.Between(0, 1, 260)); // only a few: it can be seen back there
                };
                card.Body.BeginAnimation(OpacityProperty, leave);
                card.Move.BeginAnimation(TranslateTransform.XProperty, Motion.To(-Shadow - 54, 300));
                continue;
            }
            if (i == now && !forward && IsVisible)
            {
                // Back again from the side it left by.
                card.Body.BeginAnimation(OpacityProperty, Motion.Between(0, 1, 260));
                card.Move.BeginAnimation(TranslateTransform.XProperty, Motion.Between(-Shadow - 54, -Shadow, 420));
                Set(card.Scale, ScaleTransform.ScaleXProperty, 1, 0);
                Set(card.Scale, ScaleTransform.ScaleYProperty, 1, 0);
                card.Shade.BeginAnimation(OpacityProperty, Motion.To(0, 0));
                card.Ticket++;
                card.Body.IsHitTestVisible = true;
                SetZIndex(card.Body, 90);
                AsyncImage.SetHold(Art(card), false);
                continue;
            }
            Place(i, IsVisible ? 460 : 0);
        }
    }

    private static Border Art(Card card) => (Border)((Grid)((Border)card.Body.Children[0]).Child).Children[0];

    /// <summary>Puts a cover where its place in the stack says: in front, or looking out behind, smaller and darker.</summary>
    private void Place(int i, double ms)
    {
        if (i < 0 || i >= _cards.Count) return;
        var card = _cards[i];
        card.Ticket++;
        var depth = Depth(i, Index);
        var (scale, beyond, shade) = depth switch { 0 => (1.0, 0.0, 0.0), 1 => (0.83, 0.19, 0.38), 2 => (0.68, 0.335, 0.62), _ => (0.56, 0.36, 0.8) };
        // Its right edge is this far past the front cover's; the shadow's room is part of the picture.
        var x = Side * (1 + beyond) - Side * scale - Shadow * scale;
        SetZIndex(card.Body, 50 - depth);
        card.Body.IsHitTestVisible = depth <= 2;
        AsyncImage.SetHold(Art(card), depth > 3);
        Set(card.Body, OpacityProperty, depth <= 2 ? 1 : 0, ms);
        Set(card.Scale, ScaleTransform.ScaleXProperty, scale, ms);
        Set(card.Scale, ScaleTransform.ScaleYProperty, scale, ms);
        Set(card.Move, TranslateTransform.XProperty, x, ms);
        Set(card.Shade, OpacityProperty, shade, ms);
    }

    private static void Set(IAnimatable on, DependencyProperty property, double value, double ms) => on.BeginAnimation(property, Motion.To(value, ms));

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in Children) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(Side * 1.335, Side);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = Side + 2 * Shadow;
        foreach (UIElement child in Children) child.Arrange(new Rect(0, (finalSize.Height - size) / 2, size, size));
        return finalSize;
    }
}

/// <summary>
/// Which one of a few is showing: a row of dots, the one that counts stretched out. It slides from one to the
/// next, and a click goes there.
/// </summary>
public sealed class DotRow : FrameworkElement
{
    private const double Size = 7, Long = 22, Gap = 7;

    private static DependencyProperty Add<T>(string name, T start, PropertyChangedCallback? changed = null, FrameworkPropertyMetadataOptions options = FrameworkPropertyMetadataOptions.AffectsRender) =>
        DependencyProperty.Register(name, typeof(T), typeof(DotRow), new FrameworkPropertyMetadata(start, options, changed));

    public static readonly DependencyProperty CountProperty = Add(nameof(Count), 0, options: FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender);
    public static readonly DependencyProperty IndexProperty = Add(nameof(Index), 0, (d, e) => ((DotRow)d).BeginAnimation(ShownProperty, Motion.To((int)e.NewValue, ((DotRow)d).IsVisible ? 380 : 0)),
        FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty FillProperty = Add<Brush?>(nameof(Fill), Brushes.White);
    private static readonly DependencyProperty ShownProperty = Add("Shown", 0.0);

    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public int Index { get => (int)GetValue(IndexProperty); set => SetValue(IndexProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public DotRow() => Cursor = Cursors.Hand;

    protected override Size MeasureOverride(Size availableSize) => new(Count < 2 ? 0 : Count * Size + (Count - 1) * Gap + Long - Size, 18);

    private IEnumerable<Rect> Dots()
    {
        var shown = (double)GetValue(ShownProperty);
        var x = 0.0;
        for (var i = 0; i < Count; i++)
        {
            var width = Size + (Long - Size) * Math.Max(0, 1 - Math.Abs(i - shown));
            yield return new Rect(x, (ActualHeight - Size) / 2, width, Size);
            x += width + Gap;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Count < 2) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        foreach (var dot in Dots())
        {
            dc.PushOpacity(0.28 + 0.72 * (dot.Width - Size) / (Long - Size));
            dc.DrawRoundedRectangle(Fill, null, dot, Size / 2, Size / 2);
            dc.Pop();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var x = e.GetPosition(this).X;
        var i = 0;
        foreach (var dot in Dots())
        {
            if (x < dot.Right + Gap / 2) break;
            i++;
        }
        SetCurrentValue(IndexProperty, Math.Clamp(i, 0, Math.Max(0, Count - 1)));
        e.Handled = true;
    }
}
