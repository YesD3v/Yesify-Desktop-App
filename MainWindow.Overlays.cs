// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Yesify.Models;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Settings and search open over the app, which blurs behind them: Settings rises into the middle, the search
/// bar swipes down from the top. The blur is a small picture of the window (blurred once per change, at half
/// size) that fades in over the sharp one, so nothing is blurred live on top of everything else.
/// </summary>
public partial class MainWindow
{
    private bool _shadeOn;
    private bool _shadeShown; // still on screen: also while it fades away

    private void InitOverlays()
    {
        Search.FillMenu = FillSearchMenu;
        Stage.SizeChanged += (_, e) => { if (ShadePicture.Fill is VisualBrush b) b.Viewbox = new Rect(e.NewSize); };
        AllowDrop = true;
        DragEnter += Files_DragOver;
        DragOver += Files_DragOver;
        Drop += Files_Drop;
        Loaded += (_, _) => UpdateOverlays(); // one is open already when the window was made again for another language
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(BuildSettings, DispatcherPriority.ApplicationIdle);
        // Both panels are laid out ahead of time, once the window has settled, and from then on only hidden:
        // building them while they open held up the first frames of the animation.
        Loaded += async (_, _) =>
        {
            await Task.Delay(2500);
            foreach (var panel in new FrameworkElement[] { SearchHost, SettingsHost })
                await Dispatcher.InvokeAsync(() => { if (panel.Visibility == Visibility.Collapsed) panel.Visibility = Visibility.Hidden; }, DispatcherPriority.SystemIdle);
        };
    }

    private SettingsPanel? _settings;

    /// <summary>All the pages of Settings. They're built once the window is on screen (or when they're wanted before that): they held up the start.</summary>
    private void BuildSettings()
    {
        if (_settings == null && DataContext != null) SettingsHost.Children.Add(_settings = new SettingsPanel());
    }

    private void UpdateOverlays()
    {
        if (Vm.IsSettingsOpen) BuildSettings();
        ShowPanel(SettingsHost, Vm.IsSettingsOpen, fromTop: false);
        ShowPanel(SearchHost, Vm.IsSearchOpen, fromTop: true);
        ShowPanel(UpdateHost, Vm.IsUpdateScreenOpen, fromTop: false);
        ShowPanel(ReviewHost, Vm.IsReviewOpen, fromTop: false);
        ShowShade(Vm.IsSettingsOpen || Vm.IsSearchOpen || Vm.IsUpdateScreenOpen || Vm.IsReviewOpen);
        if (Vm.IsSearchOpen) Dispatcher.BeginInvoke(() => { if (Vm.IsSearchOpen) Search.Focus(select: true); }, DispatcherPriority.Input);
        else if (!Vm.IsSettingsOpen) Keyboard.Focus(this); // the space bar plays and pauses again
    }

    private void ShowShade(bool on)
    {
        if (on == _shadeOn) return;
        _shadeOn = on;
        Stage.IsHitTestVisible = !on;
        DownloadMark.SetCalm(Stage, on);
        if (on)
        {
            _shadeShown = true;
            UpdateHomeWave(); // what moves behind the blur would have it redrawn every frame
            ShadePicture.Fill = new VisualBrush(Stage)
            {
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(Stage.RenderSize), Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
            };
            Shade.Visibility = Visibility.Visible;
        }
        var fade = new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 300 : 260)) { EasingFunction = Motion.Ease };
        fade.Completed += (_, _) =>
        {
            if (_shadeOn) return;
            Shade.Visibility = Visibility.Collapsed;
            ShadePicture.Fill = null;
            _shadeShown = false;
            UpdateHomeWave();
        };
        Shade.BeginAnimation(OpacityProperty, fade);
    }

    private static void ShowPanel(FrameworkElement panel, bool on, bool fromTop)
    {
        if (panel.IsHitTestVisible == on && (on || panel.Visibility != Visibility.Visible)) return;
        panel.IsHitTestVisible = on;
        // While it moves, the panel is a picture of itself: its text isn't drawn anew for every step of the zoom.
        void Still() => panel.CacheMode ??= new BitmapCache(VisualTreeHelper.GetDpi(panel).DpiScaleX) { SnapsToDevicePixels = true };
        if (panel.RenderTransform is not TransformGroup { IsFrozen: false, Children: [ScaleTransform scale, TranslateTransform move] })
        {
            (scale, move) = (new ScaleTransform(1, 1), new TranslateTransform());
            panel.RenderTransform = new TransformGroup { Children = { scale, move } };
            panel.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        if (!on)
        {
            Still();
            var leave = TimeSpan.FromMilliseconds(fromTop ? 260 : 190);
            var into = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(0, leave) { EasingFunction = into };
            fade.Completed += (_, _) => { if (!panel.IsHitTestVisible) (panel.Visibility, panel.CacheMode) = (Visibility.Hidden, null); };
            panel.BeginAnimation(OpacityProperty, fade);
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromTop ? -150 : 16, leave) { EasingFunction = into });
            if (!fromTop) foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) scale.BeginAnimation(p, new DoubleAnimation(0.975, leave) { EasingFunction = into });
            return;
        }
        // Built out of sight first, so the animation isn't spent on layout.
        panel.Visibility = Visibility.Visible;
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.Zero));
        panel.Dispatcher.BeginInvoke(() =>
        {
            if (!panel.IsHitTestVisible) return;
            Still();
            var ease = Motion.Ease;
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            var glide = new DoubleAnimation(fromTop ? -170 : 26, 0, TimeSpan.FromMilliseconds(fromTop ? 480 : 420)) { EasingFunction = ease };
            glide.Completed += (_, _) => { if (panel.IsHitTestVisible) panel.CacheMode = null; };
            move.BeginAnimation(TranslateTransform.YProperty, glide);
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                scale.BeginAnimation(p, new DoubleAnimation(fromTop ? 1 : 0.965, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        }, DispatcherPriority.Loaded);
    }

    /// <summary>A click beside the panel closes it.</summary>
    private void Shade_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Vm.CloseSettingsCommand.Execute(null);
        Vm.CloseSearchCommand.Execute(null);
        Vm.DismissUpdateCommand.Execute(null);
        Vm.CloseReviewCommand.Execute(null);
    }

    private void FillSearchMenu(ItemCollection items, SearchHit hit)
    {
        items.Add(Item(hit.Track != null ? L.T("Play") : L.T("Open"), () => Vm.OpenSearchHitCommand.Execute(hit)));
        if (hit.Track is { } track)
        {
            AddSongItems(items, track);
            return;
        }
        if (hit.Item is { } item)
        {
            items.Clear();
            FillTileMenu(items, item);
            return;
        }
        Task<List<Track>?>? loading = null;
        items.Add(new Separator());
        AddCollectionItems(items, hit.Title, () => loading ??= Vm.LibraryItemTracksAsync(hit.Library!));
    }

    // ---------------------------------------------------------------- music files dropped on the window

    private static void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Files_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) _ = Vm.AddLocalAsync(files);
        e.Handled = true;
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e) => SettingsPanel.ChooseFiles(this, Vm);
}
