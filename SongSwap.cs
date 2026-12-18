// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Yesify;

/// <summary>
/// Shows one thing (the playing song's title and artist); when it changes, the old one leaves upwards while the
/// new one comes in from below.
/// </summary>
public sealed class SongSwap : Panel
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(object), typeof(SongSwap), new PropertyMetadata(null, (d, _) => ((SongSwap)d).Swap()));

    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate), typeof(DataTemplate), typeof(SongSwap), new PropertyMetadata(null, (d, _) => ((SongSwap)d).Swap()));

    public object? Item { get => GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public DataTemplate? ItemTemplate { get => (DataTemplate?)GetValue(ItemTemplateProperty); set => SetValue(ItemTemplateProperty, value); }

    private const double Way = 14;

    private void Swap()
    {
        if (ItemTemplate == null) return;
        var old = Children.Count > 0 ? (ContentPresenter)Children[^1] : null;
        if (old != null && ReferenceEquals(old.Content, Item) && old.ContentTemplate == ItemTemplate) return;
        // A quick run of skips: only the last one's way out is shown.
        while (Children.Count > 1) Children.RemoveAt(0);
        if (Item == null)
        {
            Children.Clear();
            return;
        }
        var now = new ContentPresenter { Content = Item, ContentTemplate = ItemTemplate };
        Children.Add(now);
        if (old == null) return;
        if (!IsVisible)
        {
            Children.Remove(old);
            return;
        }
        old.IsHitTestVisible = false;
        TranslateTransform leaving = new(), coming = new(0, Way);
        old.RenderTransform = leaving;
        now.RenderTransform = coming;
        now.Opacity = 0;
        var away = Motion.To(0, 190);
        away.Completed += (_, _) => Children.Remove(old);
        old.BeginAnimation(OpacityProperty, away);
        leaving.BeginAnimation(TranslateTransform.YProperty, Motion.To(-Way, 260));
        now.BeginAnimation(OpacityProperty, Motion.To(1, 300, 70));
        coming.BeginAnimation(TranslateTransform.YProperty, Motion.To(0, 420, 50));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in Children) child.Measure(availableSize);
        return Children.Count > 0 ? Children[^1].DesiredSize : default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in Children)
            child.Arrange(new Rect(0, 0, Math.Max(finalSize.Width, child.DesiredSize.Width), finalSize.Height));
        return finalSize;
    }
}
