// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Yesify.Models;

namespace Yesify;

/// <summary>
/// Library tiles can be dragged somewhere else. The tile lifts off and follows the pointer, the place it left stays
/// faint, and a bar shows where it will land (before or after the tile under the pointer). Near the top or bottom
/// the page scrolls along. Letting go puts it there (MainViewModel.MoveLibraryTile); Esc puts it back.
/// </summary>
public partial class MainWindow
{
    private LibraryItem? _libPressed;
    private FrameworkElement? _libTile;
    private Point _libPressAt, _libGrab;
    private bool _libDragging;
    private FrameworkElement? _libGhost;
    private Border? _libBar;
    private LibraryItem? _libTarget;
    private bool _libAfter, _libBarOn;
    private DispatcherTimer? _libScroll;

    private void InitLibraryDrag()
    {
        LibraryList.PreviewMouseLeftButtonDown += LibraryDrag_Down;
        LibraryList.PreviewMouseMove += LibraryDrag_Move;
        LibraryList.PreviewMouseLeftButtonUp += LibraryDrag_Up;
        LibraryList.LostMouseCapture += (_, _) => { if (_libDragging) EndLibraryDrag(commit: false); };
    }

    private static FrameworkElement? TileAt(DependencyObject? d)
    {
        for (; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Button { DataContext: LibraryItem } tile) return tile;
        return null;
    }

    private void LibraryDrag_Down(object sender, MouseButtonEventArgs e)
    {
        _libTile = TileAt(e.OriginalSource as DependencyObject);
        _libPressed = _libTile?.DataContext as LibraryItem;
        _libPressAt = e.GetPosition(LibraryDragLayer);
        if (_libTile != null) _libGrab = e.GetPosition(_libTile);
    }

    private void LibraryDrag_Move(object sender, MouseEventArgs e)
    {
        if (_libPressed == null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (_libDragging) EndLibraryDrag(commit: false);
            _libPressed = null;
            return;
        }
        if (!_libDragging)
        {
            var at = e.GetPosition(LibraryDragLayer);
            if (Math.Abs(at.X - _libPressAt.X) < 6 && Math.Abs(at.Y - _libPressAt.Y) < 6) return; // still a click
            BeginLibraryDrag();
            if (!_libDragging) return;
        }
        FollowLibraryDrag(e.GetPosition(LibraryDragLayer));
        e.Handled = true;
    }

    private void LibraryDrag_Up(object sender, MouseButtonEventArgs e)
    {
        if (_libDragging)
        {
            EndLibraryDrag(commit: true);
            e.Handled = true; // (no click on what's under it)
        }
        _libPressed = null;
    }

    private void BeginLibraryDrag()
    {
        if (_libTile is not { ActualWidth: > 0 } tile || _libPressed == null) return;
        // A picture of the tile, on a card of its own, follows the pointer.
        var dpi = VisualTreeHelper.GetDpi(tile);
        var picture = new RenderTargetBitmap((int)Math.Ceiling(tile.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(tile.ActualHeight * dpi.DpiScaleY),
                                             dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        picture.Render(tile);
        picture.Freeze();
        var lift = new ScaleTransform(1, 1);
        _libGhost = new Border
        {
            Width = tile.ActualWidth,
            Height = tile.ActualHeight,
            CornerRadius = new CornerRadius(Vm.LibraryListMode ? 12 : 14),
            Background = (Brush)FindResource("SheetBrush"),
            Child = new Image { Source = picture, Stretch = Stretch.Fill },
            Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 6, Opacity = 0.35, Direction = 270 },
            RenderTransformOrigin = new Point(_libGrab.X / tile.ActualWidth, _libGrab.Y / tile.ActualHeight),
            RenderTransform = lift,
            IsHitTestVisible = false,
            Opacity = 0,
        };
        LibraryDragLayer.Children.Add(_libGhost);
        _libGhost.BeginAnimation(OpacityProperty, Motion.To(0.94, 120));
        lift.BeginAnimation(ScaleTransform.ScaleXProperty, Motion.To(1.04, 220));
        lift.BeginAnimation(ScaleTransform.ScaleYProperty, Motion.To(1.04, 220));

        _libBar = new Border { Background = (Brush)FindResource("AccentBrush"), CornerRadius = new CornerRadius(1.5), IsHitTestVisible = false, Opacity = 0 };
        LibraryDragLayer.Children.Add(_libBar);

        tile.BeginAnimation(OpacityProperty, Motion.To(0.28, 160)); // the place it left
        _libTarget = null;
        _libBarOn = false;
        _libDragging = true;
        Press.Release();
        if (IsActive && Mouse.LeftButton == MouseButtonState.Pressed) LibraryList.CaptureMouse(); // (only while it's being held)
        _libScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => ScrollLibraryDrag(), Dispatcher);
        _libScroll.Start();
    }

    /// <summary>The picture follows the pointer (<paramref name="at"/>, over the Library), and the bar goes to where it would land.</summary>
    private void FollowLibraryDrag(Point at)
    {
        if (_libGhost == null || _libBar == null) return;
        Canvas.SetLeft(_libGhost, at.X - _libGrab.X);
        Canvas.SetTop(_libGhost, at.Y - _libGrab.Y);

        var under = TileAt(LibraryList.InputHitTest(LibraryDragLayer.TranslatePoint(at, LibraryList)) as DependencyObject);
        if (under is not { DataContext: LibraryItem target }) return; // over a gap: where it was going stays
        if (target.PinKey == _libPressed?.PinKey)
        {
            _libTarget = null;
            if (_libBarOn) _libBar.BeginAnimation(OpacityProperty, Motion.To(0, 120));
            _libBarOn = false;
            return;
        }
        var list = Vm.LibraryListMode;
        var p = LibraryDragLayer.TranslatePoint(at, under);
        _libAfter = list ? p.Y > under.ActualHeight / 2 : p.X > under.ActualWidth / 2;
        _libTarget = target;
        var box = under.TransformToVisual(LibraryDragLayer).TransformBounds(new Rect(under.RenderSize));
        // Grid: between two tiles (they're 4 px apart), the height of a cover. List: between two rows.
        var bar = list
            ? new Rect(box.Left + 8, (_libAfter ? box.Bottom + 1 : box.Top - 1) - 1.5, Math.Max(0, box.Width - 16), 3)
            : new Rect((_libAfter ? box.Right + 2 : box.Left - 2) - 1.5, box.Top + 8, 3, Math.Min(168, Math.Max(0, box.Height - 16)));
        // Showing: it appears there. Moving on: it slides over.
        var slide = _libBarOn;
        Place(WidthProperty, bar.Width);
        Place(HeightProperty, bar.Height);
        Place(Canvas.LeftProperty, bar.Left);
        Place(Canvas.TopProperty, bar.Top);
        if (!_libBarOn) _libBar.BeginAnimation(OpacityProperty, Motion.To(1, 120));
        _libBarOn = true;

        void Place(DependencyProperty side, double to)
        {
            if (slide && Math.Abs((double)_libBar!.GetValue(side) - to) > 0.5) _libBar.BeginAnimation(side, Motion.To(to, 110));
            else if (!slide)
            {
                _libBar!.BeginAnimation(side, null);
                _libBar.SetValue(side, to);
            }
        }
    }

    /// <summary>Near the top or bottom edge, the Library scrolls along (faster the closer it gets).</summary>
    private void ScrollLibraryDrag()
    {
        if (!_libDragging || Viewer(LibraryList) is not { } sv) return;
        const double Edge = 70;
        var y = Mouse.GetPosition(LibraryList).Y;
        var h = LibraryList.ActualHeight;
        var speed = y < Edge ? -(Edge - Math.Max(0, y)) / 3.5 : y > h - Edge ? (Math.Min(h, y) - (h - Edge)) / 3.5 : 0;
        if (Math.Abs(speed) < 0.5) return;
        sv.ScrollToVerticalOffset(sv.VerticalOffset + speed);
        FollowLibraryDrag(Mouse.GetPosition(LibraryDragLayer));
    }

    private void EndLibraryDrag(bool commit)
    {
        _libScroll?.Stop();
        var (item, target, after) = (_libPressed, _libTarget, _libAfter);
        _libDragging = false;
        _libPressed = null;
        _libTarget = null;
        if (LibraryList.IsMouseCaptured) LibraryList.ReleaseMouseCapture();
        if (_libTile != null)
        {
            _libTile.BeginAnimation(OpacityProperty, Motion.To(1, 200));
            _libTile = null;
        }
        foreach (var gone in new FrameworkElement?[] { _libGhost, _libBar })
        {
            if (gone == null) continue;
            var fade = Motion.To(0, 140);
            fade.Completed += (_, _) => LibraryDragLayer.Children.Remove(gone);
            gone.BeginAnimation(OpacityProperty, fade);
        }
        _libGhost = null;
        _libBar = null;
        if (!commit || item == null || target == null) return;
        Vm.MoveLibraryTile(item, target, after);
        // It settles into its new place.
        Dispatcher.BeginInvoke(() =>
        {
            if (Find(LibraryList, item.PinKey) is not { } placed) return;
            var settle = new ScaleTransform(0.94, 0.94);
            placed.RenderTransformOrigin = new Point(0.5, 0.5);
            placed.RenderTransform = settle;
            settle.BeginAnimation(ScaleTransform.ScaleXProperty, Motion.To(1, 320));
            settle.BeginAnimation(ScaleTransform.ScaleYProperty, Motion.To(1, 320));
            placed.BeginAnimation(OpacityProperty, Motion.Between(0.4, 1, 260));
        }, DispatcherPriority.Loaded);

        static FrameworkElement? Find(DependencyObject d, string key)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var child = VisualTreeHelper.GetChild(d, i);
                if (child is Button { DataContext: LibraryItem tile } b && tile.PinKey == key) return b;
                if (Find(child, key) is { } found) return found;
            }
            return null;
        }
    }

    /// <summary>Esc while dragging: it goes back where it was.</summary>
    private bool CancelLibraryDrag()
    {
        if (!_libDragging) return false;
        EndLibraryDrag(commit: false);
        return true;
    }
}
