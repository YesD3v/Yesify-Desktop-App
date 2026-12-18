// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Yesify;

/// <summary>
/// One highlight for a whole group of buttons, rows or tiles: it slides from what the pointer was on to what
/// it's on now, instead of each lighting up by itself. A second one (<see cref="MarkFill"/>) sits on the
/// picked item and slides when another is picked.
/// <para>Wrap the group in it. Whatever can be highlighted says so with <c>local:HoverSlide.Item</c> (its
/// corner radius), and the picked one with <c>local:HoverSlide.On</c>. Both highlights are drawn behind the
/// group in one go, so moving them never lays anything out.</para>
/// </summary>
public sealed class HoverSlide : Decorator
{
    // ---------------------------------------------------------------- what the items say

    /// <summary>The item's corner radius; unset for anything that isn't an item.</summary>
    public static readonly DependencyProperty ItemProperty = DependencyProperty.RegisterAttached(
        "Item", typeof(double), typeof(HoverSlide), new PropertyMetadata(double.NaN));

    public static double GetItem(DependencyObject d) => (double)d.GetValue(ItemProperty);
    public static void SetItem(DependencyObject d, double value) => d.SetValue(ItemProperty, value);

    /// <summary>The picked item of its group.</summary>
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached(
        "On", typeof(bool), typeof(HoverSlide), new PropertyMetadata(false, OnPicked));

    public static bool GetOn(DependencyObject d) => (bool)d.GetValue(OnProperty);
    public static void SetOn(DependencyObject d, bool value) => d.SetValue(OnProperty, value);

    /// <summary>
    /// Inherited: there's a group highlight here, so a button leaves the lighting up to it. Set to False on
    /// the content of a row whose own buttons should light up by themselves.
    /// </summary>
    public static readonly DependencyProperty IsHostedProperty = DependencyProperty.RegisterAttached(
        "IsHosted", typeof(bool), typeof(HoverSlide), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsHosted(DependencyObject d) => (bool)d.GetValue(IsHostedProperty);
    public static void SetIsHosted(DependencyObject d, bool value) => d.SetValue(IsHostedProperty, value);

    // ---------------------------------------------------------------- the highlights

    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty MarkFillProperty = Register<Brush?>(nameof(MarkFill), null);
    private static readonly DependencyProperty SpotProperty = Register("Spot", new Rect(0, 0, 0, 0));
    private static readonly DependencyProperty SpotOpacityProperty = Register("SpotOpacity", 0.0);
    private static readonly DependencyProperty MarkProperty = Register("Mark", new Rect(0, 0, 0, 0));
    private static readonly DependencyProperty MarkOpacityProperty = Register("MarkOpacity", 0.0);

    private static DependencyProperty Register<T>(string name, T start) => DependencyProperty.Register(
        name, typeof(T), typeof(HoverSlide), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The highlight under the pointer.</summary>
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    /// <summary>The highlight on the picked item.</summary>
    public Brush? MarkFill { get => (Brush?)GetValue(MarkFillProperty); set => SetValue(MarkFillProperty, value); }

    private static readonly IEasingFunction Ease = Motion.Ease;
    private static readonly Duration Slide = new(TimeSpan.FromMilliseconds(190));
    private static readonly Duration MarkSlide = new(TimeSpan.FromMilliseconds(260));

    private FrameworkElement? _item, _mark;
    private double _radius = 10, _markRadius = 10;
    private bool _lookQueued;

    public HoverSlide()
    {
        SetIsHosted(this, true);
        SetResourceReference(FillProperty, "RaisedBrush");
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrolled), true);
        SizeChanged += (_, _) => Replace();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false) Hide(now: true);
            else Dispatcher.BeginInvoke(Replace, DispatcherPriority.Loaded); // once its items are laid out again
        };
    }

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    protected override void OnRender(DrawingContext dc)
    {
        Draw(MarkFill, (Rect)GetValue(MarkProperty), (double)GetValue(MarkOpacityProperty), _markRadius);
        Draw(Fill, (Rect)GetValue(SpotProperty), (double)GetValue(SpotOpacityProperty), _radius);

        void Draw(Brush? brush, Rect at, double opacity, double radius)
        {
            if (brush == null || opacity <= 0.002 || at.Width < 1 || at.Height < 1) return;
            radius = Math.Min(radius, Math.Min(at.Width, at.Height) / 2);
            dc.PushOpacity(opacity);
            dc.DrawRoundedRectangle(brush, null, at, radius, radius);
            dc.Pop();
        }
    }

    // Empty space between the items belongs to the group too, or the pointer would "leave" in every gap.
    protected override HitTestResult HitTestCore(PointHitTestParameters hit) => new PointHitTestResult(this, hit.HitPoint);

    // ---------------------------------------------------------------- following the pointer

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        Follow(ItemAt(e.OriginalSource as DependencyObject));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Hide(now: false);
    }

    private FrameworkElement? ItemAt(DependencyObject? d)
    {
        FrameworkElement? found = null;
        for (; d != null && d != this; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is HoverSlide) return null; // a group of its own within this one
            if (found == null && d is FrameworkElement el && !double.IsNaN(GetItem(el)) && GetIsHosted(el)) found = el;
        }
        return found;
    }

    private void Follow(FrameworkElement? item)
    {
        if (item == _item) return;
        if (item == null || PlaceOf(item) is not { } to)
        {
            Hide(now: false); // in a gap: it waits there, fading, for the next item
            return;
        }
        var showing = _item != null || (double)GetValue(SpotOpacityProperty) > 0.05;
        _item = item;
        _radius = GetItem(item);
        if (showing) BeginAnimation(SpotProperty, new RectAnimation(to, Slide) { EasingFunction = Ease });
        else
        {
            BeginAnimation(SpotProperty, null);
            SetValue(SpotProperty, to);
        }
        BeginAnimation(SpotOpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
    }

    private void Hide(bool now)
    {
        _item = null;
        BeginAnimation(SpotOpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(now ? 0 : 200)));
    }

    private Rect? PlaceOf(FrameworkElement item)
    {
        if (!item.IsVisible || !IsAncestorOf(item)) return null;
        var at = item.TransformToAncestor(this).TransformBounds(new Rect(item.RenderSize));
        // In a list that scrolls inside the group: only as far as it can be seen.
        for (var d = VisualTreeHelper.GetParent(item); d != null && d != this; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv)
            {
                at.Intersect(sv.TransformToAncestor(this).TransformBounds(new Rect(sv.RenderSize)));
                if (at.IsEmpty || at.Height < 1) return null;
            }
        return at;
    }

    /// <summary>The list moved under the pointer: the highlight stays on its row, then goes to the one that's there now.</summary>
    private void OnScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 && e.HorizontalChange == 0) return;
        Replace();
        if (_lookQueued || !IsMouseOver) return;
        _lookQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _lookQueued = false;
            if (IsMouseOver) Follow(ItemAt(InputHitTest(Mouse.GetPosition(this)) as DependencyObject));
        }, DispatcherPriority.Input);
    }

    /// <summary>The layout changed: both highlights go straight to where their items are.</summary>
    private void Replace()
    {
        if (_item != null)
        {
            if (PlaceOf(_item) is { } at)
            {
                BeginAnimation(SpotProperty, null);
                SetValue(SpotProperty, at);
            }
            else Hide(now: true);
        }
        if (_mark != null) MoveMark(slide: false);
    }

    // ---------------------------------------------------------------- the picked item

    private static void OnPicked(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        if (Host(el) is { } host) host.Picked(el, (bool)e.NewValue);
        else if (e.NewValue is true && !el.IsLoaded) el.Loaded += OnItemLoaded;
    }

    private static void OnItemLoaded(object sender, RoutedEventArgs e)
    {
        var el = (FrameworkElement)sender;
        el.Loaded -= OnItemLoaded;
        if (GetOn(el)) Host(el)?.Picked(el, true);
    }

    private static HoverSlide? Host(DependencyObject? d)
    {
        while ((d = d == null ? null : VisualTreeHelper.GetParent(d)) != null)
            if (d is HoverSlide host) return host;
        return null;
    }

    private void Picked(FrameworkElement item, bool on)
    {
        if (on)
        {
            if (_mark != null) _mark.SizeChanged -= OnMarkSized;
            var first = _mark == null;
            _mark = item;
            _mark.SizeChanged += OnMarkSized;
            _markRadius = GetItem(item) is var r && double.IsNaN(r) ? 10 : r;
            // After layout, so a group that's just being built knows where its items are.
            Dispatcher.BeginInvoke(() => { if (_mark == item) MoveMark(slide: !first); }, DispatcherPriority.Loaded);
        }
        else if (_mark == item)
        {
            // Another one is usually picked in the same breath; if not, the mark fades away.
            Dispatcher.BeginInvoke(() =>
            {
                if (_mark != item || GetOn(item)) return;
                _mark.SizeChanged -= OnMarkSized;
                _mark = null;
                BeginAnimation(MarkOpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
            }, DispatcherPriority.Background);
        }
    }

    private void OnMarkSized(object sender, SizeChangedEventArgs e) => MoveMark(slide: false);

    private void MoveMark(bool slide)
    {
        if (_mark == null) return;
        if (PlaceOf(_mark) is not { } to)
        {
            if (_mark.IsVisible) BeginAnimation(MarkOpacityProperty, new DoubleAnimation(0, TimeSpan.Zero)); // scrolled out of sight
            return;
        }
        if (slide && (double)GetValue(MarkOpacityProperty) > 0.05)
            BeginAnimation(MarkProperty, new RectAnimation(to, MarkSlide) { EasingFunction = Ease });
        else
        {
            BeginAnimation(MarkProperty, null);
            SetValue(MarkProperty, to);
        }
        BeginAnimation(MarkOpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(slide ? 140 : 0)));
    }
}
