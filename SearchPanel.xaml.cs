// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>The search bar and its results (see <see cref="MainViewModel.SearchQuery"/>).</summary>
public partial class SearchPanel : UserControl
{
    /// <summary>Fills the menu of a result; the window has the app's menus.</summary>
    public Action<ItemCollection, SearchHit>? FillMenu { get; set; }

    private MainViewModel? Vm => DataContext as MainViewModel;

    public SearchPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.SearchHits.CollectionChanged -= OnHits;
            if (e.NewValue is MainViewModel now) now.SearchHits.CollectionChanged += OnHits;
        };
    }

    /// <summary>Cursor in, with what was typed last time selected (typing replaces it).</summary>
    public void Focus(bool select)
    {
        Keyboard.Focus(Box);
        if (select) Box.SelectAll();
    }

    /// <summary>New results fade and rise into place.</summary>
    private void OnHits(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        Scroller.ScrollToTop();
        if (!IsVisible) return;
        if (HitsHost.RenderTransform is not TranslateTransform { IsFrozen: false } move) HitsHost.RenderTransform = move = new TranslateTransform();
        var ease = Motion.Ease;
        HitsHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
    }

    private void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                if (Vm?.MoveSearchSelection(e.Key == Key.Down ? 1 : -1) is { } hit) (Hits.ItemContainerGenerator.ContainerFromItem(hit) as FrameworkElement)?.BringIntoView();
                break;
            case Key.Enter:
                Vm?.OpenSelectedHitCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => Keyboard.Focus(Box);

    private void Hit_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SearchHit hit, ContextMenu: { } menu } || hit.Kind == SearchHitKind.Link)
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        FillMenu?.Invoke(menu.Items, hit);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // the row itself isn't clicked
        if (sender is not FrameworkElement { DataContext: SearchHit hit } button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        FillMenu?.Invoke(menu.Items, hit);
        menu.IsOpen = true;
    }
}
