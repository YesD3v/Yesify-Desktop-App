// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Yesify.Models;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// The song page's moving parts: the slim bar that stays when its header has scrolled away, the sort menu, the
/// "…" on every row, the shade behind the songs, and the player bar's cover.
/// </summary>
public partial class MainWindow
{
    private void InitSongs()
    {
        Press.Enable();
        TrackList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is ScrollViewer sv) UpdateSticky(sv);
        }));
        Vm.ShownSongs.CollectionChanged += OnShownSongsChanged;
        Closed += (_, _) => Vm.ShownSongs.CollectionChanged -= OnShownSongsChanged;
        var background = DependencyPropertyDescriptor.FromProperty(Border.BackgroundProperty, typeof(Border));
        background.AddValueChanged(BarCover, OnBarCover);
        Closed += (_, _) => background.RemoveValueChanged(BarCover, OnBarCover);
        UpdatePageShade(animate: false);
        Sticky.Background = _stickyBack;
        StickyFade.Fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1), GradientStops = { _fadeFrom, _fadeTo } };
        RecolorSticky();
    }

    // ---------------------------------------------------------------- the slim bar

    private bool _stickyShown;
    private System.Windows.Controls.Primitives.ScrollBar? _trackBar;
    private readonly SolidColorBrush _stickyBack = new(Color.FromRgb(0x15, 0x15, 0x1A));
    private readonly GradientStop _fadeFrom = new(Color.FromRgb(0x15, 0x15, 0x1A), 0), _fadeTo = new(Color.FromArgb(0, 0x15, 0x15, 0x1A), 1);

    /// <summary>The bar's color: the page's, deep (or pale) enough for its text. Solid, so no song shows through it.</summary>
    private void RecolorSticky()
    {
        Color to;
        if (Theme.IsHalftone) to = Theme.Mix(Theme.Accent, Theme.IsLight ? Colors.White : Colors.Black, Theme.IsLight ? 0.93 : 0.91);
        else
        {
            var (h, s, l) = Services.CoverColors.ToHsl(Vm.BackdropMode == "color" ? Vm.BackdropColorA : _coverTint.A);
            to = Theme.IsLight ? Services.CoverColors.FromHsl(h, s * 0.6, 0.95) : Services.CoverColors.FromHsl(h, s * 0.75, Math.Clamp(l * 0.6, 0.08, 0.19));
        }
        _stickyBack.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(500)));
        _fadeFrom.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(500)));
        _fadeTo.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.FromArgb(0, to.R, to.G, to.B), TimeSpan.FromMilliseconds(500)));
    }

    private void UpdateSticky(ScrollViewer? sv)
    {
        var show = false;
        if (sv != null && Vm is { ShowTrackList: true, HasTracks: true })
        {
            // Once the header's buttons are out of sight. (The header itself may not exist that far down.)
            var header = (TrackList.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement)?.ActualHeight ?? 0;
            show = sv.VerticalOffset > Math.Max(150, header - 34);
        }
        if (show == _stickyShown) return;
        _stickyShown = show;
        Sticky.IsHitTestVisible = show;
        if (show) Sticky.Visibility = Visibility.Visible;
        // The scrollbar starts under the bar instead of behind it.
        _trackBar ??= Named<System.Windows.Controls.Primitives.ScrollBar>(TrackList, "PART_VerticalScrollBar");
        _trackBar?.BeginAnimation(MarginProperty, new ThicknessAnimation(new Thickness(0, show ? Sticky.Height : 0, 0, 0), TimeSpan.FromMilliseconds(260)) { EasingFunction = Motion.Ease });
        var fade = Motion.To(show ? 1 : 0, show ? 220 : 160);
        fade.Completed += (_, _) => { if (!_stickyShown) Sticky.Visibility = Visibility.Collapsed; };
        Sticky.BeginAnimation(OpacityProperty, fade);
        ((TranslateTransform)Sticky.RenderTransform).BeginAnimation(TranslateTransform.YProperty, Motion.To(show ? 0 : -22, show ? 340 : 220));
    }

    /// <summary>Another page starts at its top, wherever the last one was scrolled to.</summary>
    private void StartAtTop()
    {
        if (Viewer(TrackList) is not { } sv) return;
        SmoothScroll.Halt(sv);
        sv.ScrollToTop();
    }

    /// <summary>Clicking the bar's name goes back up.</summary>
    private void Sticky_Click(object sender, MouseButtonEventArgs e)
    {
        if (Viewer(TrackList) is not { } sv) return;
        SmoothScroll.Halt(sv);
        SmoothScroll.To(sv, 0);
        e.Handled = true;
    }

    private static ScrollViewer? Viewer(DependencyObject d)
    {
        if (d is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (Viewer(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    // ---------------------------------------------------------------- search and sort

    /// <summary>
    /// When the whole list is replaced its header is built anew, search field included: if that's being typed in,
    /// the cursor goes back where it was.
    /// </summary>
    private void OnShownSongsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Reset || Keyboard.FocusedElement is not TextBox { Name: "ViewSearchBox" } box) return;
        var caret = box.CaretIndex;
        Dispatcher.BeginInvoke(() =>
        {
            if (Named<TextBox>(TrackList, "ViewSearchBox") is not { } now || now.IsKeyboardFocused) return;
            Keyboard.Focus(now);
            now.CaretIndex = Math.Min(caret, now.Text.Length);
        }, DispatcherPriority.Loaded);
    }

    private static T? Named<T>(DependencyObject d, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is T t && t.Name == name) return t;
            if (Named<T>(child, name) is { } found) return found;
        }
        return null;
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (id, name) in Vm.SortChoices)
        {
            var on = Vm.ViewSort == id;
            // The one in use says which way it goes; clicking it again turns it round.
            var item = Item(on ? $"{name}  {(Vm.ViewSortDown ? "↑" : "↓")}" : name, () => Vm.SortViewCommand.Execute(id));
            if (on) item.SetResourceReference(ForegroundProperty, "AccentBrush");
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ClearViewQuery_Click(object sender, RoutedEventArgs e) => Vm.ViewQuery = "";

    /// <summary>"…" on a song row: the same menu as a right-click.</summary>
    private void RowMore_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: Track track } button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        FillTrackMenu(menu.Items, track, inList: !ReferenceEquals(button.Tag, "library"));
        menu.IsOpen = true;
    }

    private void FillTrackMenu(ItemCollection items, Track track, bool inList)
    {
        items.Add(Item(L.T("Play"), () =>
        {
            if (inList) Vm.PlayFromCommand.Execute(track);
            else Vm.PlayLibrarySongCommand.Execute(track);
        }));
        AddSongItems(items, track);
        if (!inList || Vm.CurrentUserPlaylist == null) return;
        items.Add(new Separator());
        items.Add(Item(L.T("Remove from this Playlist"), () => Vm.RemoveFromCurrentPlaylist(track)));
    }

    // ---------------------------------------------------------------- the shade behind the songs

    /// <summary>
    /// A page with songs, or Explore: its color is at its strongest at the top, and nearly black behind the list, where the
    /// text is. (Halftone's own wash fades out that way already.)
    /// </summary>
    private void UpdatePageShade(bool animate = true)
    {
        var on = (Vm.IsTrackView || Vm.IsExploreView) && !Theme.IsHalftone;
        PageShade.BeginAnimation(OpacityProperty, Motion.To(on ? 1 : 0, animate ? 420 : 0));
    }

    // ---------------------------------------------------------------- the player bar's cover

    private Brush? _barCoverShown;

    /// <summary>The new song's cover is in: the old one fades out over it.</summary>
    private void OnBarCover(object? sender, EventArgs e)
    {
        var old = _barCoverShown;
        _barCoverShown = BarCover.Background;
        if (old == null || !IsVisible || ReferenceEquals(old, BarCover.Background)) return;
        BarCoverOld.Background = old;
        var fade = Motion.Between(1, 0, 520);
        fade.Completed += (_, _) => { if (BarCoverOld.Background == old) BarCoverOld.Background = null; };
        BarCoverOld.BeginAnimation(OpacityProperty, fade);
    }

    // ---------------------------------------------------------------- the queue

    /// <summary>A song taken out of the queue slides away, and the ones under it close the gap.</summary>
    private void TakeFromQueue(QueueItem item)
    {
        if (UpNextList.ItemContainerGenerator.ContainerFromItem(item) is not ContentPresenter { IsVisible: true } row)
        {
            Vm.RemoveQueueItemCommand.Execute(item);
            return;
        }
        var move = new TranslateTransform();
        row.RenderTransform = move;
        row.IsHitTestVisible = false;
        row.BeginAnimation(OpacityProperty, Motion.To(0, 170));
        move.BeginAnimation(TranslateTransform.XProperty, Motion.To(-46, 240));
        var close = Motion.Between(row.ActualHeight, 0, 260, 60);
        close.Completed += (_, _) =>
        {
            Vm.RemoveQueueItemCommand.Execute(item);
            // (A row that's used again for another song starts afresh.)
            row.BeginAnimation(HeightProperty, null);
            row.BeginAnimation(OpacityProperty, null);
            row.RenderTransform = null;
            row.IsHitTestVisible = true;
        };
        row.BeginAnimation(HeightProperty, close);
    }
}
