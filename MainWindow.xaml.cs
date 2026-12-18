// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Yesify.Models;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// The UI only. It is created when shown and thrown away when closed (Yesify keeps playing from the tray),
/// so it must not hold on to anything the view model outlives.
/// </summary>
public partial class MainWindow : Window, IFrostSource
{
    /// <summary>Behind a pop-up: the artwork backdrop, then the panels.</summary>
    public IEnumerable<Visual> FrostLayers => [Backdrop, Root];

    private readonly MainViewModel _vm;
    private readonly LyricsAnimator _lyrics;
    private readonly LyricsAnimator _cinemaLyrics;
    private string? _backdropUrl;
    private bool _backdropOnA;

    private MainViewModel Vm => _vm;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Theme.KeepDark(Cinema); // these sit on the cover's colors
        Theme.KeepDark(IdleScreen);
        PutWhereItWas();

        // The header is the song list's first row, so it scrolls away with the songs (the list stays virtualized).
        TrackList.ItemsSource = new CompositeCollection
        {
            new HeaderMarker(),
            new TopSectionsMarker(),
            new CollectionContainer { Collection = vm.ShownSongs },
            new SectionsMarker(),
        };

        _lyrics = new LyricsAnimator(vm, LyricsList, LyricsScroller, blurScale: 0.7);
        LyricsList.IsVisibleChanged += (_, _) => _lyrics.Refresh();
        _cinemaLyrics = new LyricsAnimator(vm, CinemaLyricsList, CinemaLyricsScroller, anchor: 0.4);
        CinemaLyricsList.IsVisibleChanged += (_, _) => _cinemaLyrics.Refresh();
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Border.BackgroundProperty, typeof(Border))
            .AddValueChanged(CinemaCover, (_, _) => CrossfadeCinemaCover());

        StateChanged += (_, _) =>
        {
            UpdateMaximizedState(); RepaintAll(); UpdateBackdropMotion(); UpdateHomeWave(); _lyrics.Refresh(); _cinemaLyrics.Refresh();
            // Back from the taskbar: the button that minimized it no longer looks hovered (the pointer is elsewhere now).
            if (WindowState != WindowState.Minimized) Dispatcher.BeginInvoke(Mouse.Synchronize, DispatcherPriority.Input);
        };
        HalftoneWave.Source = vm.ReadSpectrum;
        Activated += (_, _) => RepaintAll();
        InitIdle();
        InitUpdate();
        IsVisibleChanged += (_, _) => { RepaintAll(); UpdateBackdropMotion(); };
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSystemWake;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnSystemWake;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnSystemWake;
        Vm.PropertyChanged += OnVmPropertyChanged;
        Vm.HomeSections.CollectionChanged += OnHomeSectionsChanged;
        Vm.ShownSongs.CollectionChanged += OnSongCountChanged;
        // Library: a header, rows of tiles cut to the page width, then matching songs (virtualized).
        LibraryList.ItemsSource = new CompositeCollection
        {
            new LibraryHeaderMarker(),
            new CollectionContainer { Collection = _libraryRows },
            new LibrarySongsMarker(),
            new CollectionContainer { Collection = Vm.LibrarySongs },
            new LibraryEndMarker(),
        };
        Vm.LibraryItems.CollectionChanged += OnLibraryItemsChanged;
        LibraryList.SizeChanged += (_, _) => RebuildLibraryRows(force: false);
        Vm.BackdropSettingsChanged += ApplyBackdropSettings;
        ApplyBackdropSettings();
        Theme.Changed += OnThemeChanged;
        ApplyLook();
        SetUpTaskbarButtons();
        UpdateVirtualization();
        UpdateRightPanel();
        UpdateSidebarWidth();
        _ = UpdateBackdropAsync();
        InitNotices();
        InitOverlays();
        InitSongs();
        InitLibraryDrag();
        InitExplore();
        Vm.LyricsLookChanged += ApplyLyricsLook;
        Vm.WindowAction += OnWindowAction;
        ApplyLyricsLook();
        UpdateCinemaPlace(animate: false);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Windows 11 rounded corners (with the system shadow). Windows squares them off by itself when
        // the window is maximized, so they only show while it's windowed.
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // After a long time in the background (or a fullscreen game taking the GPU), WPF can come back
    // showing a stale frame and only repaint the bits that change, like a hovered button. Asking for a
    // full repaint whenever the window comes back draws everything again.
    // Unlocking, waking from sleep and screen changes, which can happen without the window being re-activated.
    private void OnSystemWake(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RepaintAll);

    private void RepaintAll()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        Dispatcher.BeginInvoke(() =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0080 | 0x0100); // RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

    protected override void OnClosed(EventArgs e)
    {
        // The view model lives on; unhook so it doesn't keep this window (and all its images) alive.
        Vm.PropertyChanged -= OnVmPropertyChanged;
        UnhookUpdate();
        Vm.HomeSections.CollectionChanged -= OnHomeSectionsChanged;
        Vm.ShownSongs.CollectionChanged -= OnSongCountChanged;
        Vm.LibraryItems.CollectionChanged -= OnLibraryItemsChanged;
        Vm.BackdropSettingsChanged -= ApplyBackdropSettings;
        Vm.LyricsLookChanged -= ApplyLyricsLook;
        Vm.WindowAction -= OnWindowAction;
        Theme.Changed -= OnThemeChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSystemWake;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnSystemWake;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnSystemWake;
        _lyrics.Stop();
        _cinemaLyrics.Stop();
        DataContext = null;
        base.OnClosed(e);
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.CurrentLyricIndex):
            case nameof(MainViewModel.IsPlaying):
            case nameof(MainViewModel.ShowLyrics):
                _lyrics.Refresh();
                _cinemaLyrics.Refresh();
                if (e.PropertyName == nameof(MainViewModel.ShowLyrics) && Vm.ShowLyrics) EaseInPane();
                if (e.PropertyName == nameof(MainViewModel.IsPlaying)) UpdateTaskbarButtons();
                break;
            case nameof(MainViewModel.IsCinema):
                UpdateCinema();
                break;
            case nameof(MainViewModel.CurrentNotice):
                ShowNotice();
                break;
            case nameof(MainViewModel.IsSettingsOpen):
            case nameof(MainViewModel.IsSearchOpen):
            case nameof(MainViewModel.IsUpdateScreenOpen):
            case nameof(MainViewModel.IsReviewOpen):
                UpdateOverlays();
                break;
            case nameof(MainViewModel.IsMuted):
                UpdateTaskbarButtons();
                break;
            case nameof(MainViewModel.LibraryListMode):
                RebuildLibraryRows(force: true);
                break;
            case nameof(MainViewModel.IsRightPanelOpen):
                UpdateRightPanel();
                break;
            case nameof(MainViewModel.ShowQueue):
                ScrollQueueToNowPlaying();
                if (Vm.ShowQueue) EaseInPane();
                break;
            case nameof(MainViewModel.CurrentTrack):
                // In cinema the queue is out of sight: it catches up when cinema closes.
                if (!Vm.IsCinema) ScrollQueueToNowPlaying();
                else CinemaSongChanged();
                break;
            case nameof(MainViewModel.IsLyricsLoading):
                UpdateLyricsLoading();
                UpdateCinemaPlace(animate: true);
                if (Vm.IsLyricsLoading) HideCinemaLyrics();
                else RevealCinemaLyrics();
                break;
            case nameof(MainViewModel.BackdropImageUrl):
                _ = UpdateBackdropAsync();
                break;
            case nameof(MainViewModel.SidebarCollapsed):
                UpdateSidebarWidth();
                break;
            case nameof(MainViewModel.ShowPageSkeleton):
                UpdateSkeleton();
                break;
            case nameof(MainViewModel.PageKey):
                StartAtTop();
                break;
            case nameof(MainViewModel.ShowTrackList):
                UpdatePageShade();
                if (!Vm.ShowTrackList) UpdateSticky(null);
                break;
            case nameof(MainViewModel.CurrentView):
            case nameof(MainViewModel.ViewTitle):
                UpdatePageShade();
                // A page behind the skeleton makes its entrance when it's revealed instead.
                if (!Vm.ShowPageSkeleton && !_revealing) EaseInView();
                break;
        }
    }

    private readonly System.Diagnostics.Stopwatch _skeletonClock = new();
    private bool _revealing;

    /// <summary>
    /// The loading skeleton appears the moment a page is opened (it's always laid out, just hidden). When the
    /// page is ready it's first laid out invisibly behind the skeleton; only then do the two cross-fade, so
    /// building a heavy page (rows of tiles, pictures) never eats the first frames of the animation.
    /// </summary>
    private void UpdateSkeleton()
    {
        if (Vm.ShowPageSkeleton)
        {
            _revealing = false;
            MainContent.BeginAnimation(OpacityProperty, null);
            if (MainContent.RenderTransform is TranslateTransform { IsFrozen: false } stay) stay.BeginAnimation(TranslateTransform.YProperty, null);
            PageSkeleton.Visibility = Visibility.Visible;
            // Starts faint and settles in fast: instant to the eye, and a page that turns out to be ready a
            // frame later (cached) doesn't flash a full skeleton.
            PageSkeleton.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = Motion.Ease });
            _skeletonClock.Restart();
            return;
        }
        if (PageSkeleton.Visibility != Visibility.Visible) return;

        // Every page (even one that's ready at once, like Liked Songs) is built invisibly behind the
        // skeleton and then cross-faded in, so building it never lands in the middle of an animation.
        _revealing = true;
        TrackList.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.Zero)); // invisible while it's built
        Dispatcher.BeginInvoke(async () =>
        {
            // Loaded priority runs after layout and the next render: the page is built by now.
            // The shimmer stays up a moment at least, so a fast page doesn't flash it.
            var wait = 240 - (int)_skeletonClock.ElapsedMilliseconds;
            if (wait > 0) await Task.Delay(wait);
            _revealing = false;
            if (Vm.ShowPageSkeleton) return; // another page started loading meanwhile
            var ease = Motion.Ease;
            // While it fades and rises, the page is drawn once into a bitmap and that is moved, instead of
            // every tile and cover being redrawn each frame.
            TrackList.CacheMode = new BitmapCache { EnableClearType = false, RenderAtScale = VisualTreeHelper.GetDpi(this).DpiScaleX };
            var show = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease };
            TrackList.BeginAnimation(OpacityProperty, show);
            if (TrackList.RenderTransform is not TranslateTransform { IsFrozen: false } rise)
                TrackList.RenderTransform = rise = new TranslateTransform();
            var lift = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease };
            lift.Completed += (_, _) => TrackList.CacheMode = null; // back to live drawing (sharp text, scrolling)
            rise.BeginAnimation(TranslateTransform.YProperty, lift);
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            fade.Completed += (_, _) => { if (!Vm.ShowPageSkeleton) HideSkeleton(); };
            PageSkeleton.BeginAnimation(OpacityProperty, fade);
        }, DispatcherPriority.Loaded);
    }

    private void HideSkeleton()
    {
        PageSkeleton.BeginAnimation(OpacityProperty, null);
        PageSkeleton.Opacity = 0;
        PageSkeleton.Visibility = Visibility.Hidden; // stays laid out for next time
        TrackList.BeginAnimation(OpacityProperty, null);
        if (TrackList.RenderTransform is TranslateTransform { IsFrozen: false, HasAnimatedProperties: false }) TrackList.CacheMode = null;
    }

    /// <summary>A new page (Home, Library, a playlist) fades and rises into place instead of snapping.</summary>
    private void EaseInView()
    {
        var ease = Motion.Ease;
        MainContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(200)));
        if (MainContent.RenderTransform is TranslateTransform { IsFrozen: false } move)
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    private bool? _virtualizing;

    private void OnSongCountChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateVirtualization();

    /// <summary>
    /// A short page (an artist, an album, a playlist of a few dozen songs) is laid out whole. Virtualized,
    /// its tall rows (the header with the artwork, rows of album tiles) were torn down when scrolled out of
    /// view and rebuilt, re-measured and their pictures reloaded when scrolled back, which made scrolling
    /// up stutter and jump. Long lists stay virtualized so a 1,000-song playlist doesn't build every row.
    /// </summary>
    private void UpdateVirtualization()
    {
        var virtualize = Vm.ShownSongs.Count > 40;
        if (virtualize == _virtualizing) return;
        _virtualizing = virtualize;
        VirtualizingPanel.SetIsVirtualizing(TrackList, virtualize);
    }

    /// <summary>Fresh picks on Home fade up into place instead of popping in.</summary>
    private void OnHomeSectionsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset || !Vm.IsHomeView || !IsVisible) return;
        var ease = Motion.Ease;
        HomeSectionsList.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        if (HomeSectionsList.RenderTransform is not TranslateTransform { IsFrozen: false } move)
            HomeSectionsList.RenderTransform = move = new TranslateTransform();
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(520)) { EasingFunction = ease });
    }

    // ---------------------------------------------------------------- glass backdrop

    /// <summary>How long a new song's colors take to come in (at once on the sleep screen).</summary>
    private Duration SongFade => new(TimeSpan.FromMilliseconds(_idle ? 0 : 800));

    /// <summary>Cross-fades to the new artwork and tints the window with its colors.</summary>
    private async Task UpdateBackdropAsync()
    {
        var url = Vm.BackdropImageUrl;
        if (url == _backdropUrl) return;
        _backdropUrl = url;

        var backdrop = await CoverColors.GetBackdropAsync(url);
        if (url != _backdropUrl) return; // a newer change won

        var duration = SongFade;
        var (show, hide) = _backdropOnA ? (BackB, BackA) : (BackA, BackB);
        _backdropOnA = !_backdropOnA;
        show.Source = backdrop.Image;
        show.BeginAnimation(OpacityProperty, new DoubleAnimation(1, duration));
        hide.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration));

        _washCover = backdrop.Image;
        UpdateWash();
        _coverTint = (backdrop.A, backdrop.B, backdrop.C);
        Vm.SetCoverColors(backdrop.Main ?? Color.FromRgb(0xD6, 0xD6, 0xD2), Theme.Mix(backdrop.B, Colors.Black, 0.55));
        RecolorNotice();
        if (Vm.BackdropMode != "color") AnimateTint(backdrop.A, backdrop.B, backdrop.C, duration);
        UpdateDynamicColor(duration);
    }

    /// <summary>Covers that follow the background (Settings, Covers, Dynamic Color) get its color.</summary>
    private void UpdateDynamicColor(Duration duration) =>
        DynamicTint.Set(Theme.IsHalftone ? Theme.Accent : Vm.BackdropMode == "color" ? Vm.BackdropColorA : _coverTint.A, duration);

    private (Color A, Color B, Color C) _coverTint = (CoverColors.Fallback.A, CoverColors.Fallback.B, CoverColors.Fallback.B);

    private void AnimateTint(Color a, Color b, Color c, Duration duration)
    {
        TintA.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(a, duration));
        TintB.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(b, duration));
        TintC.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(c, duration));
    }

    /// <summary>
    /// Settings, Background: the cover or custom colors, tint strength, brightness, motion. Called at
    /// start and whenever one changes; changes ease in.
    /// </summary>
    private void ApplyBackdropSettings()
    {
        var d = new Duration(TimeSpan.FromMilliseconds(450));
        var custom = Vm.BackdropMode == "color";
        // Cinema and the sleep screen are dark in the light theme too.
        var light = Theme.IsLight && !Vm.IsCinema && !Vm.IsAsleep;
        BackImages.BeginAnimation(OpacityProperty, new DoubleAnimation(custom ? 0 : 1, d));
        TintLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(custom ? 1 : Vm.BackdropTint / 100, d));
        var bright = Vm.BackdropBrightness;
        DimLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(light ? 0 : Math.Clamp((100 - bright) / 50, 0, 1), d));
        DarkLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(!light && bright < 50 ? (50 - bright) / 50 * 0.65 : 0, d));
        LightLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(light ? Math.Clamp(0.6 + (bright - 50) / 50 * 0.3, 0.3, 0.9) : 0, d));
        if (custom)
        {
            var a = Vm.BackdropColorA;
            var b = Vm.BackdropColorB;
            var mid = Color.FromRgb((byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));
            AnimateTint(a, b, mid, d);
        }
        else AnimateTint(_coverTint.A, _coverTint.B, _coverTint.C, d);
        UpdateDynamicColor(d);
        UpdateBackdropMotion();
    }

    // ---------------------------------------------------------------- the look (Settings, Appearance)

    private static readonly Brush FrameBrush = MakeFrameBrush(Color.FromRgb(0x05, 0x06, 0x05)), PaperBrush = MakeFrameBrush(Color.FromRgb(0xEA, 0xEB, 0xE7));
    private ImageSource? _washCover;
    private bool _washOnA;
    private (ImageSource? Cover, Color Accent, bool Light) _washShown;

    private static Brush MakeFrameBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private void OnThemeChanged()
    {
        // The wash is made of both the cover and the accent, which arrive one right after the other.
        Dispatcher.BeginInvoke(ApplyLook, DispatcherPriority.Background);
    }

    /// <summary>What the theme's colors alone can't do: Halftone's black frame over the backdrop, and the wash.</summary>
    private void ApplyLook()
    {
        // (Cinema, the sleep screen and the update screen take the frame away: they show HalftoneBack's wash.)
        Root.Background = Theme.IsHalftone ? Theme.IsLight ? PaperBrush : FrameBrush : null;
        Wash.Visibility = HalftoneBack.Visibility = Theme.IsHalftone ? Visibility.Visible : Visibility.Collapsed;
        // Nothing of the glass backdrop shows under Halftone's: don't have it drawn.
        foreach (var layer in new UIElement[] { BackImages, TintLayer, DimLayer, DarkLayer })
            layer.Visibility = Theme.IsHalftone ? Visibility.Collapsed : Visibility.Visible;
        UpdateWash();
        ApplyBackdropSettings();
        UpdatePageShade();
        RecolorNotice();
        _lyrics.Repaint();
        _cinemaLyrics.Repaint();
    }

    private void UpdateWash()
    {
        if (!Theme.IsHalftone)
        {
            _washShown = default;
            WashA.Background = WashB.Background = BackWashA.Background = BackWashB.Background = null;
            return;
        }
        if (_washShown == (_washCover, Theme.Accent, Theme.IsLight) && (WashA.Background ?? WashB.Background) != null) return;
        _washShown = (_washCover, Theme.Accent, Theme.IsLight);
        var (show, hide) = _washOnA ? (WashB, WashA) : (WashA, WashB);
        _washOnA = !_washOnA;
        Brush Wash(Color accent, bool light)
        {
            var brush = new ImageBrush(CoverColors.Wash(_washCover, accent, light)) { Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            brush.Freeze();
            return brush;
        }
        var (showBack, hideBack) = show == WashA ? (BackWashA, BackWashB) : (BackWashB, BackWashA);
        show.Background = Wash(Theme.Accent, Theme.IsLight);
        // The one behind everything is seen in cinema and on the sleep screen, which stay dark.
        showBack.Background = Theme.IsLight ? Wash(Theme.DarkAccent, false) : show.Background;
        var duration = SongFade;
        foreach (var el in new[] { show, showBack }) el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, duration));
        foreach (var el in new[] { hide, hideBack }) el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration));
    }

    private bool _motionOn;
    private double _motionFps;

    /// <summary>
    /// Motion: the blurred cover slowly turns and drifts (it's a cached bitmap, so moving it is cheap for the
    /// GPU), and the tint's direction swings. Runs at 30 fps; stopped while the window is minimized or hidden.
    /// </summary>
    private void UpdateBackdropMotion()
    {
        var on = Vm.BackdropMotion && IsVisible && WindowState != WindowState.Minimized && !_idle
                 && !Theme.IsHalftone; // its own backdrop covers it
        var fps = Vm.BackdropMotionFps;
        if (on == _motionOn && (!on || fps == _motionFps)) return;
        _motionOn = on;
        _motionFps = fps;
        if (BackImages.RenderTransform is not TransformGroup { Children: [ScaleTransform scale, RotateTransform rotate, TranslateTransform move] })
            return;
        if (!on)
        {
            var settle = new Duration(TimeSpan.FromMilliseconds(900));
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, settle) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, settle) { EasingFunction = ease });
            rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, settle) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, settle) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, settle) { EasingFunction = ease });
            TintBrush.BeginAnimation(LinearGradientBrush.StartPointProperty, null);
            TintBrush.BeginAnimation(LinearGradientBrush.EndPointProperty, null);
            return;
        }
        DoubleAnimation Loop(double from, double to, double seconds)
        {
            var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Timeline.SetDesiredFrameRate(a, (int)fps);
            return a;
        }
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Loop(1.22, 1.34, 17));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Loop(1.22, 1.34, 17));
        rotate.BeginAnimation(RotateTransform.AngleProperty, Loop(-9, 9, 23));
        move.BeginAnimation(TranslateTransform.XProperty, Loop(-70, 70, 29));
        move.BeginAnimation(TranslateTransform.YProperty, Loop(45, -45, 19));
        PointAnimation Swing(Point from, Point to)
        {
            var a = new PointAnimation(from, to, TimeSpan.FromSeconds(21)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
            Timeline.SetDesiredFrameRate(a, (int)fps);
            return a;
        }
        TintBrush.BeginAnimation(LinearGradientBrush.StartPointProperty, Swing(new Point(0, 0), new Point(1, 0)));
        TintBrush.BeginAnimation(LinearGradientBrush.EndPointProperty, Swing(new Point(1, 1), new Point(0, 1)));
    }

    // ---------------------------------------------------------------- right panel

    public static readonly DependencyProperty RightPanelOpenWidthProperty = DependencyProperty.Register(
        nameof(RightPanelOpenWidth), typeof(double), typeof(MainWindow),
        new PropertyMetadata(0.0, (d, e) => ((MainWindow)d).RightColumn.Width = new GridLength((double)e.NewValue)));

    /// <summary>The right panel's column width while it slides (animated; copied into the column).</summary>
    public double RightPanelOpenWidth
    {
        get => (double)GetValue(RightPanelOpenWidthProperty);
        set => SetValue(RightPanelOpenWidthProperty, value);
    }

    private bool _rightSized;
    private bool? _rightOpen;

    /// <summary>
    /// Opens or closes the lyrics / queue panel. It slides in from the right and fades in (or slides out and
    /// fades away). Like the sidebar, the page keeps its final width while the edge moves, and the panel keeps
    /// its own width, so neither is re-laid out on every frame.
    /// </summary>
    private void UpdateRightPanel()
    {
        var open = Vm.IsRightPanelOpen;
        if (open == _rightOpen) return;
        _rightOpen = open;
        var width = Math.Clamp(Vm.RightPanelWidth, 260, 640);
        BeginAnimation(RightPanelOpenWidthProperty, null);
        if (!_rightSized || !IsLoaded)
        {
            // first layout: no animation
            _rightSized = true;
            RightPanel.Visibility = RightSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            RightColumn.MinWidth = open ? 260 : 0;
            RightPanelOpenWidth = open ? width : 0;
            RightPanel.ClearValue(WidthProperty);
            RightPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var d = TimeSpan.FromMilliseconds(open ? 320 : 260);
        var from = RightColumn.ActualWidth;
        var to = open ? width : 0;
        RightColumn.MinWidth = 0;
        RightPanel.Width = width;
        RightPanel.HorizontalAlignment = HorizontalAlignment.Left;
        RightPanel.Visibility = Visibility.Visible;
        RightSplitter.Visibility = Visibility.Visible;
        if (MainPanel.ActualWidth > 0)
        {
            MainContent.Width = Math.Max(0, MainPanel.ActualWidth - MainPanel.BorderThickness.Left - MainPanel.BorderThickness.Right - (to - from));
            MainContent.HorizontalAlignment = HorizontalAlignment.Left;
        }
        if (RightPanel.RenderTransform is not TranslateTransform { IsFrozen: false } slide)
            RightPanel.RenderTransform = slide = new TranslateTransform();
        if (open)
        {
            // Hidden until it's built (the queue can take a moment the first time), then the whole slide plays.
            RightPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.Zero));
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(36, TimeSpan.Zero));
        }

        var grow = new DoubleAnimation(from, to, d) { EasingFunction = ease };
        grow.Completed += (_, _) =>
        {
            if (Vm.IsRightPanelOpen != open) return; // toggled again meanwhile
            BeginAnimation(RightPanelOpenWidthProperty, null);
            RightPanelOpenWidth = to;
            RightColumn.MinWidth = open ? 260 : 0;
            RightPanel.ClearValue(WidthProperty);
            RightPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (!open) RightPanel.Visibility = RightSplitter.Visibility = Visibility.Collapsed;
            MainContent.ClearValue(WidthProperty);
            MainContent.HorizontalAlignment = HorizontalAlignment.Stretch;
        };
        void Run()
        {
            if (Vm.IsRightPanelOpen != open) return;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(open ? 36 : 0, open ? 0 : 36, d) { EasingFunction = Motion.Ease });
            RightPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(open ? 0 : 1, open ? 1 : 0, d));
            BeginAnimation(RightPanelOpenWidthProperty, grow);
        }
        // Loaded priority runs after the next layout and render: the panel is built by then.
        if (open) Dispatcher.BeginInvoke(Run, DispatcherPriority.Loaded);
        else Run();
    }

    /// <summary>Switching between Lyrics and Queue: the pane that appears fades and rises into place.</summary>
    private void EaseInPane()
    {
        if (!Vm.IsRightPanelOpen || RightPanel.Visibility != Visibility.Visible) return;
        FrameworkElement pane = Vm.ShowLyrics ? LyricsPane : QueueScroller;
        var ease = Motion.Ease;
        if (pane.RenderTransform is not TranslateTransform { IsFrozen: false } rise)
            pane.RenderTransform = rise = new TranslateTransform();
        pane.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.Zero));
        // after it's built, so the fade isn't spent while the queue lays itself out
        Dispatcher.BeginInvoke(() =>
        {
            pane.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
            rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        }, DispatcherPriority.Loaded);
    }

    private bool _sideLyricsHidden;

    /// <summary>
    /// The side panel while lyrics load: the lines are built out of sight while the loading dots show (they only
    /// appear if it takes a moment). Once everything is in place the dots fade away first, then the lyrics
    /// (or the "no lyrics" note) rise in.
    /// </summary>
    private void UpdateLyricsLoading()
    {
        var dots = LyricsLoadingDots;
        if (Vm.IsLyricsLoading)
        {
            if (Vm.Lyrics.Count > 0 && !_sideLyricsHidden) return; // refetching what's already showing: it stays
            _sideLyricsHidden = true;
            foreach (var el in new FrameworkElement[] { LyricsScroller, LyricsStatusText }) el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.Zero));
            dots.Visibility = Visibility.Visible;
            dots.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(150) });
            return;
        }
        if (!_sideLyricsHidden) return;
        // Dots out first (quickly if they had barely shown), then the lyrics in.
        var shown = dots.Visibility == Visibility.Visible ? dots.Opacity : 0;
        var fade = new DoubleAnimation(shown, 0, TimeSpan.FromMilliseconds(shown > 0.05 ? 220 : 1));
        fade.Completed += (_, _) =>
        {
            if (Vm.IsLyricsLoading) return; // a new song started meanwhile
            dots.BeginAnimation(OpacityProperty, null);
            dots.Visibility = Visibility.Collapsed;
            // After layout, so the lines are built and scrolled to the line being sung before they show.
            Dispatcher.BeginInvoke(() =>
            {
                if (Vm.IsLyricsLoading || !_sideLyricsHidden) return;
                _sideLyricsHidden = false;
                var ease = Motion.Ease;
                var d = TimeSpan.FromMilliseconds(480);
                foreach (var el in new FrameworkElement[] { LyricsScroller, LyricsStatusText })
                {
                    el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
                    if (el.RenderTransform is not TranslateTransform { IsFrozen: false } rise)
                        el.RenderTransform = rise = new TranslateTransform();
                    rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(22, 0, d) { EasingFunction = ease });
                }
            }, DispatcherPriority.ContextIdle);
        };
        dots.BeginAnimation(OpacityProperty, fade);
    }

    private void RightSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) =>
        Vm.RightPanelWidth = RightColumn.ActualWidth;

    // ---------------------------------------------------------------- keyboard

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        var typing = Keyboard.FocusedElement is TextBox;
        if (key == Key.Escape && CancelLibraryDrag())
        {
            e.Handled = true;
            return;
        }
        if (Vm.IsRecordingShortcut)
        {
            // Settings, Shortcuts: whatever is pressed becomes the shortcut.
            Vm.TakeKeys(key, Keyboard.Modifiers);
            e.Handled = true;
        }
        else if (key == Key.Escape && (Vm.IsSettingsOpen || Vm.IsSearchOpen || Vm.IsUpdateScreenOpen || Vm.IsEditingPlaylist || Vm.IsReviewOpen))
        {
            Vm.CloseReviewCommand.Execute(null);
            Vm.CloseSettingsCommand.Execute(null);
            Vm.CloseSearchCommand.Execute(null);
            Vm.DismissUpdateCommand.Execute(null);
            Vm.CancelEditPlaylistCommand.Execute(null);
            e.Handled = true;
        }
        else if (key == Key.Escape && Vm.IsCinema)
        {
            if (CinemaLookPanel.IsHitTestVisible) ShowCinemaLook(false);
            else if (_fullscreen) SetFullscreen(false);
            else Vm.IsCinema = false;
            e.Handled = true;
        }
        else if (Vm.RunShortcut(new Services.Chord(Keyboard.Modifiers, key), typing)) e.Handled = true;
        else if (key == Key.Enter && !typing && TrackList.SelectedItem is Track t)
        {
            Vm.PlayFromCommand.Execute(t);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>A shortcut for something only this window can do.</summary>
    private void OnWindowAction(string what)
    {
        if (what == "fullscreen") SetFullscreen(!_fullscreen);
    }

    // ---------------------------------------------------------------- where the window was

    /// <summary>The window opens as it was left, if that place still exists (a screen may have been unplugged).</summary>
    private void PutWhereItWas()
    {
        if (Vm.WindowPlace is not { } last) return;
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Width = Math.Clamp(last.At.Width, MinWidth, Math.Max(MinWidth, screens.Width));
        Height = Math.Clamp(last.At.Height, MinHeight, Math.Max(MinHeight, screens.Height));
        // Enough of its top edge to take hold of.
        var grip = Rect.Intersect(screens, new Rect(last.At.X, last.At.Y, Width, 46));
        if (!grip.IsEmpty && grip.Width >= 160 && grip.Height >= 30)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = last.At.X;
            Top = last.At.Y;
        }
        if (last.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Where it is now, for the next one.</summary>
    internal void RememberPlace()
    {
        // (Full screen is for the moment: what's remembered is the window it came from.)
        var maximized = _fullscreen ? _wasMaximized : WindowState == WindowState.Maximized;
        var at = _fullscreen ? _windowedBounds : WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        Vm.SaveWindowPlace(at, maximized);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        RememberPlace();
        base.OnClosing(e);
    }

    // ---------------------------------------------------------------- text boxes in dialogs

    /// <summary>Puts the cursor in a text box as soon as it appears (search, dialogs).</summary>
    private void FocusWhenShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox box)
            Dispatcher.BeginInvoke(() => { Keyboard.Focus(box); box.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void EditorBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => Vm.CancelEditPlaylistCommand.Execute(null);

    private void EditorCover_Click(object sender, MouseButtonEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Choose a cover image"),
            Filter = L.T("Pictures") + "|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp|" + L.T("All files") + "|*.*",
        };
        if (dialog.ShowDialog(this) == true) Vm.SetPickedCover(dialog.FileName);
    }

    // ---------------------------------------------------------------- track list

    private void TrackRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: Track t } && e.ChangedButton == MouseButton.Left) Vm.DoubleClickSong(t);
    }

    // ---------------------------------------------------------------- menus

    private static MenuItem Item(string header, Action onClick, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => onClick();
        return item;
    }

    /// <summary>"Add to Playlist ▸": New Playlist…, then your playlists and imported ones (except the one you're in).</summary>
    private MenuItem AddToPlaylistMenu(string header, Func<List<Track>> tracks) =>
        AddToPlaylistMenu(header, () => Task.FromResult<List<Track>?>(tracks()));

    /// <summary>The same, for songs that may have to be fetched first (an album or artist on Home, an imported playlist).</summary>
    private MenuItem AddToPlaylistMenu(string header, Func<Task<List<Track>?>> tracks)
    {
        // Loads the songs when an entry is clicked; nothing happens if they can't be loaded (the view model says why).
        MenuItem Entry(string text, Action<List<Track>> act) => Item(text, async () =>
        {
            if (await tracks() is { Count: > 0 } songs) act(songs);
        });

        var menu = new MenuItem { Header = header };
        menu.Items.Add(Entry(L.T("New Playlist…"), songs => Vm.BeginNewPlaylist(songs)));
        var targets = Vm.UserPlaylists.Where(p => p != Vm.CurrentUserPlaylist).ToList();
        var imported = Vm.ImportedPlaylists.Where(p => p.Id != Vm.CurrentCollection?.Id).ToList();
        if (targets.Count + imported.Count > 0) menu.Items.Add(new Separator());
        foreach (var p in targets) menu.Items.Add(Entry(p.Name, songs => Vm.AddToPlaylist(p, songs)));
        foreach (var p in imported) menu.Items.Add(Entry(p.Name, songs => _ = Vm.AddToImportedAsync(p, songs)));
        return menu;
    }

    /// <summary>
    /// What every song's menu has, wherever the song is shown (a list, Home, the queue, the player bar):
    /// Play Next, Add to Queue, like, Add to Playlist.
    /// </summary>
    private void AddSongItems(ItemCollection items, Track track)
    {
        items.Add(Item(L.T("Play Next"), () => Vm.PlayNextCommand.Execute(track)));
        items.Add(Item(L.T("Add to Queue"), () => Vm.AddToQueueCommand.Execute(track)));
        items.Add(new Separator());
        items.Add(Item(Vm.IsLiked(track) ? L.T("Remove from Liked Songs") : L.T("Add to Liked Songs"), () => Vm.ToggleLikeCommand.Execute(track)));
        items.Add(AddToPlaylistMenu(L.T("Add to Playlist"), () => [track]));
        if (!track.IsLocal)
            items.Add(Vm.IsDownloaded(track) ? Item(L.T("Remove Download"), () => Vm.RemoveDownloads([track]))
                : Vm.IsDownloading(track) ? Vm.DownloadsPaused ? Item(L.T("Resume Download"), Vm.ResumeDownloads) : Item(L.T("Cancel Download"), () => Vm.CancelDownloads([track]))
                : Item(L.T("Download"), () => Vm.Download([track])));
        items.Add(new Separator());
        items.Add(Item(L.T("Start Radio"), () => Vm.StartRadioCommand.Execute(track)));
        items.Add(Item(L.T("Go to Artist"), () => Vm.GoToArtistCommand.Execute(track), track.Artist.Length > 0));
        items.Add(Item(L.T("Go to Album"), () => Vm.GoToAlbumCommand.Execute(track), MainViewModel.HasAlbum(track)));
        if (MainViewModel.LinkOf(track) is { } link) items.Add(Item(L.T("Copy Link"), () => Vm.CopyLink(link)));
        if (MainViewModel.CanReview([track])) items.Add(Item(L.T("Wrong Song?…"), () => _ = Vm.FindAnotherAsync(track)));
        items.Add(new Separator());
        items.Add(NotInterestedMenu(() => Vm.NotChoices(track), track.Artist));
    }

    // Artist and album names in song rows and the player bar open their pages.
    private Track? LinkTrack(object sender) =>
        (sender as FrameworkElement)?.DataContext as Track ?? Vm.CurrentTrack;

    private void ArtistLink_Click(object sender, MouseButtonEventArgs e)
    {
        if (LinkTrack(sender) is not { } t || t.Artist.Length == 0) return;
        e.Handled = true;
        Vm.GoToArtistCommand.Execute(t);
    }

    private void AlbumLink_Click(object sender, MouseButtonEventArgs e)
    {
        if (LinkTrack(sender) is not { } t || !MainViewModel.HasAlbum(t)) return;
        e.Handled = true;
        Vm.GoToAlbumCommand.Execute(t);
    }

    // The mouse's back and forward buttons, like a browser.
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1 && Vm.CanGoBack)
        {
            Vm.GoBackCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.XButton2 && Vm.CanGoForward)
        {
            Vm.GoForwardCommand.Execute(null);
            e.Handled = true;
        }
        base.OnMouseUp(e);
    }

    /// <summary>
    /// What every collection's menu has (a playlist, album, mix, artist, Liked Songs), opened or not:
    /// Play, Shuffle Play, Play Next, Add to Queue (in order or shuffled), Add to Playlist.
    /// </summary>
    private void AddCollectionItems(ItemCollection items, string name, Func<Task<List<Track>?>> tracks)
    {
        MenuItem Entry(string text, Action<List<Track>> act) => Item(text, async () =>
        {
            if (await tracks() is { Count: > 0 } songs) act(songs);
        });

        items.Add(Entry(L.T("Play"), songs => Vm.PlayTracks(songs, shuffled: false)));
        items.Add(Entry(L.T("Shuffle Play"), songs => Vm.PlayTracks(songs, shuffled: true)));
        items.Add(new Separator());
        items.Add(Entry(L.T("Play Next"), songs => Vm.QueueAll(songs, shuffled: false, name, next: true)));
        items.Add(Entry(L.T("Add to Queue"), songs => Vm.QueueAll(songs, shuffled: false, name)));
        items.Add(Entry(L.T("Add to Queue, Shuffled"), songs => Vm.QueueAll(songs, shuffled: true, name)));
        items.Add(new Separator());
        items.Add(AddToPlaylistMenu(L.T("Add to Playlist"), tracks));
        items.Add(Entry(L.T("Download"), songs => Vm.Download(songs, name)));
    }

    // Right-clicking a song selects it; the menu acts on the selection.
    private void TrackList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (TrackList.SelectedItem is not Track track || TrackList.ContextMenu is not { } menu)
        {
            e.Handled = true; // the header row: no menu
            return;
        }
        menu.Items.Clear();
        FillTrackMenu(menu.Items, track, inList: true);
    }

    /// <summary>Home tiles: a song gets the song menu; a mix, album or artist gets the collection menu.</summary>
    private void HomeTile_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Services.HomeItem item, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        FillTileMenu(menu.Items, item);
        e.Handled = menu.Items.Count == 0;
    }

    private void FillTileMenu(ItemCollection items, HomeItem item)
    {
        if (item.Kind == HomeItemKind.Track)
        {
            if (item.Tracks == null || item.Index >= item.Tracks.Count) return;
            items.Add(Item(L.T("Play"), () => Vm.OpenHomeItemCommand.Execute(item)));
            AddSongItems(items, item.Tracks[item.Index]);
            return;
        }
        items.Add(Item(L.T("Open"), () => Vm.OpenHomeItemCommand.Execute(item)));
        if (item.Kind != HomeItemKind.MusicCategory)
        {
            items.Add(new Separator());
            // Fetched at most once per menu, however many entries are clicked.
            Task<List<Track>?>? loading = null;
            AddCollectionItems(items, item.Title, () => loading ??= Vm.HomeItemTracksAsync(item));
            if (item.Kind == HomeItemKind.MusicArtist && item.Id is { } artistId)
            {
                items.Add(new Separator());
                items.Add(Item(L.T("Start Artist Mix"), () => _ = Vm.StartArtistRadioAsync(artistId, item.Title)));
            }
            if (item.Kind is HomeItemKind.MusicAlbum or HomeItemKind.MusicPlaylist or HomeItemKind.NamedAlbum)
            {
                items.Add(new Separator());
                items.Add(Item(Vm.IsSaved(item) ? L.T("In Your Library") : L.T("Add to Library"), () => _ = Vm.SaveHomeItemAsync(item), !Vm.IsSaved(item)));
            }
            if (MainViewModel.LinkOf(item) is { } link) items.Add(Item(L.T("Copy Link"), () => Vm.CopyLink(link)));
        }
        if (Vm.NotChoices(item).Count == 0) return; // (a mood: there's nothing about it to turn down)
        items.Add(new Separator());
        items.Add(NotInterestedMenu(() => Vm.NotChoices(item), item.Kind is HomeItemKind.Artist or HomeItemKind.MusicArtist ? item.Title : item.By));
    }

    /// <summary>Queue panel rows (Up next and Recently played).</summary>
    private void QueueRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: QueueItem item, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        menu.Items.Add(Item(L.T("Play"), () => Vm.PlayQueueItemCommand.Execute(item)));
        AddSongItems(menu.Items, item.Track);
        if (item.Source is QueueSource.Queued or QueueSource.Context)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("Remove from Queue"), () => TakeFromQueue(item)));
        }
    }

    /// <summary>Songs under Library's tiles (its search, Offline).</summary>
    private void LibrarySong_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Track track, ContextMenu: { } menu }) return;
        menu.Items.Clear();
        FillTrackMenu(menu.Items, track, inList: false);
    }

    /// <summary>The playing song, in the player bar and at the top of the queue.</summary>
    private void NowPlaying_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Vm.CurrentTrack is not { } track || sender is not FrameworkElement { ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        AddSongItems(menu.Items, track);
    }

    /// <summary>"…" on an album / playlist / Liked Songs: everything in it goes somewhere.</summary>
    private void HeaderMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var all = Vm.ShownTracks.ToList();
        if (Vm.ViewIsArtist)
        {
            // An artist: everything they've released, however much of it is on the page yet.
            Task<List<Track>?>? loading = null;
            AddCollectionItems(menu.Items, Vm.ViewTitle, () => loading ??= Vm.ViewAllSongsAsync());
            AddDownloadItems(menu.Items, all);
            if (Vm.ViewLink is { } artistLink) menu.Items.Add(Item(L.T("Copy Link"), () => Vm.CopyLink(artistLink)));
            menu.Items.Add(new Separator());
            var artist = new HomeItem { Kind = HomeItemKind.MusicArtist, Title = Vm.ViewTitle };
            menu.Items.Add(NotInterestedMenu(() => Vm.NotChoices(artist), artist.Title));
            menu.IsOpen = true;
            return;
        }
        menu.Items.Add(Item(L.T("Play Next"), () => Vm.QueueView(shuffled: false, next: true), all.Count > 0));
        menu.Items.Add(Item(L.T("Add to Queue"), () => Vm.QueueView(shuffled: false), all.Count > 0));
        menu.Items.Add(Item(L.T("Add to Queue, Shuffled"), () => Vm.QueueView(shuffled: true), all.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(AddToPlaylistMenu(L.T("Add All to Playlist"), () => all));
        menu.Items.Add(Item(L.T("Copy to New Playlist…"), Vm.CopyViewToNewPlaylist, all.Count > 0));
        if (Vm.ViewLink is { } viewLink) menu.Items.Add(Item(L.T("Copy Link"), () => Vm.CopyLink(viewLink)));
        if (MainViewModel.CanReview(all)) menu.Items.Add(Item(L.T("Check for Wrong Songs"), () => _ = Vm.CheckMatchesAsync(Vm.ViewTitle, all, quietly: false)));
        AddDownloadItems(menu.Items, all);
        if (Vm.CurrentUserPlaylist is { } p)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("Edit Details…"), () => Vm.BeginEditPlaylist(p)));
            menu.Items.Add(ConfirmButton.Entry(L.T("Delete Playlist"), L.T("Sure? It can't be undone"), () => Vm.DeletePlaylist(p)));
        }
        else if (Vm.CurrentCollection is { } imported)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("Edit…"), () => _ = Vm.EditImportedAsync(imported)));
            if (Vm.ViewIsAlbum && all.Count > 0)
            {
                var album = new HomeItem { Kind = HomeItemKind.MusicAlbum, Title = Vm.ViewTitle, Artist = all[0].PrimaryArtist };
                menu.Items.Add(new Separator());
                menu.Items.Add(NotInterestedMenu(() => Vm.NotChoices(album), album.By));
            }
        }
        menu.IsOpen = true;
    }

    /// <summary>The arrow next to Play all: download everything here, pause, go on, or (all there already) remove it.</summary>
    private void HeaderDownload_Click(object sender, RoutedEventArgs e)
    {
        switch (Vm.ViewDownloadState)
        {
            case DownloadState.Busy: Vm.PauseDownloads(); break;
            case DownloadState.Paused: Vm.ResumeDownloads(); break;
            case DownloadState.All: Vm.RemoveDownloads(Vm.ShownTracks); break; // (the button has asked already)
            default: _ = Vm.DownloadViewAsync(); break;
        }
    }

    /// <summary>For songs some of which are downloaded, or on their way: remove those, or call them off.</summary>
    private void AddDownloadItems(ItemCollection items, IReadOnlyList<Track> tracks)
    {
        var kept = tracks.Where(Vm.IsDownloaded).ToList();
        var coming = tracks.Where(Vm.IsDownloading).ToList();
        if (kept.Count + coming.Count == 0) return;
        items.Add(new Separator());
        if (coming.Count > 0)
        {
            items.Add(Vm.DownloadsPaused ? Item(L.T("Resume Download"), Vm.ResumeDownloads) : Item(L.T("Pause Download"), Vm.PauseDownloads));
            items.Add(Item(L.T("Cancel Download"), () => Vm.CancelDownloads(coming)));
        }
        if (kept.Count > 0) items.Add(ConfirmButton.Entry(kept.Count == 1 ? L.T("Remove 1 Download") : L.F($"Remove {kept.Count:N0} Downloads"), L.T("Sure? Click again to remove"), () => Vm.RemoveDownloads(kept)));
    }

    // ---------------------------------------------------------------- library tiles

    private void HomeTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Services.HomeItem item }) Vm.OpenHomeItemCommand.Execute(item);
    }

    private void LibraryTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryItem item }) Vm.OpenLibraryItemCommand.Execute(item);
    }

    private void LibraryTile_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LibraryItem item, ContextMenu: { } menu }) return;
        menu.Items.Clear();
        menu.Items.Add(Item(Vm.IsPinned(item) ? L.T("Unpin") : L.T("Pin to Top"), () => Vm.TogglePin(item)));
        menu.Items.Add(new Separator());
        // Fetched at most once per menu, however many entries are clicked.
        Task<List<Track>?>? loading = null;
        void AddCollection()
        {
            menu.Items.Add(Item(L.T("Open"), () => Vm.OpenLibraryItemCommand.Execute(item)));
            menu.Items.Add(new Separator());
            AddCollectionItems(menu.Items, item.Title, () => loading ??= Vm.LibraryItemTracksAsync(item));
            AddDownloadItems(menu.Items, Vm.KnownTracks(item));
        }
        switch (item.Kind)
        {
            case LibraryItemKind.Liked or LibraryItemKind.Downloads:
                AddCollection();
                break;
            case LibraryItemKind.UserPlaylist when Vm.UserPlaylists.FirstOrDefault(p => p.Id == item.Id) is { } p:
                AddCollection();
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Edit Details…"), () => Vm.BeginEditPlaylist(p)));
                menu.Items.Add(ConfirmButton.Entry(L.T("Delete Playlist"), L.T("Sure? It can't be undone"), () => Vm.DeletePlaylist(p)));
                break;
            case LibraryItemKind.Saved when item.Saved != null:
                AddCollection();
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Edit…"), () => _ = Vm.EditImportedAsync(item.Saved)));
                if (MainViewModel.LinkOf(item.Saved) is { } savedLink) menu.Items.Add(Item(L.T("Copy Link"), () => Vm.CopyLink(savedLink)));
                menu.Items.Add(Item(L.T("Remove from Library"), () => Vm.RemoveSavedCommand.Execute(item.Saved)));
                break;
            case LibraryItemKind.Album:
                menu.Items.Add(Item(L.T("Open Album"), () => Vm.OpenLibraryItemCommand.Execute(item)));
                break;
            default:
                e.Handled = true; // New / Import: nothing to manage
                break;
        }
    }

    // ---------------------------------------------------------------- sidebar

    // GridLength can't be animated directly, so a double property is animated and copied into the column.
    public static readonly DependencyProperty SidebarWidthProperty = DependencyProperty.Register(
        nameof(SidebarWidth), typeof(double), typeof(MainWindow),
        new PropertyMetadata(248.0, (d, e) => ((MainWindow)d).SidebarColumn.Width = new GridLength((double)e.NewValue)));

    public double SidebarWidth
    {
        get => (double)GetValue(SidebarWidthProperty);
        set => SetValue(SidebarWidthProperty, value);
    }

    private bool _sidebarSized;

    /// <summary>Slides the sidebar open or shut (instantly the first time, when the window opens).</summary>
    /// <summary>
    /// The sidebar slides open or shut. While it moves, the page keeps its final width (pinned to the
    /// panel's left edge, the panel clipping it) so it's laid out once instead of re-flowing every frame:
    /// only the panel's edge moves, which is what made the animation choppy before.
    /// </summary>
    private void UpdateSidebarWidth()
    {
        var target = Vm.SidebarCollapsed ? 72.0 : 248.0;
        if (!_sidebarSized)
        {
            _sidebarSized = true;
            SidebarWidth = target;
            SidebarColumn.Width = new GridLength(target);
            return;
        }
        if (MainPanel.ActualWidth > 0)
        {
            MainContent.Width = Math.Max(0, MainPanel.ActualWidth - MainPanel.BorderThickness.Left - MainPanel.BorderThickness.Right - (target - SidebarWidth));
            MainContent.HorizontalAlignment = HorizontalAlignment.Left;
        }
        var slide = new DoubleAnimation(target, TimeSpan.FromMilliseconds(300))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        slide.Completed += (_, _) =>
        {
            MainContent.ClearValue(WidthProperty);
            MainContent.HorizontalAlignment = HorizontalAlignment.Stretch;
        };
        BeginAnimation(SidebarWidthProperty, slide);
    }

    // ---------------------------------------------------------------- library rows

    private readonly BulkObservableCollection<LibraryRowGroup> _libraryRows = new();
    private int _libraryPerRow = -1;

    private void OnLibraryItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RebuildLibraryRows(force: true);

    /// <summary>Cuts the Library's tiles into rows that fit the page (or one per row in list view).</summary>
    private void RebuildLibraryRows(bool force)
    {
        var width = LibraryList.ActualWidth - 24 - 20 - 14; // row margins and the scrollbar
        var per = Vm.LibraryListMode ? 1 : Math.Max(1, (int)(width / 188)); // a tile is 184 + 4
        if (!force && (per == _libraryPerRow || width <= 0)) return;
        _libraryPerRow = per;
        var items = Vm.LibraryItems;
        var rows = new List<LibraryRowGroup>((items.Count + per - 1) / per);
        for (var i = 0; i < items.Count; i += per)
            rows.Add(new LibraryRowGroup(items.Skip(i).Take(per).ToList(), Vm.LibraryListMode));
        _libraryRows.ReplaceAll(rows);
    }
    // ---------------------------------------------------------------- queue panel

    // Up next rows can be dragged to reorder: the row follows the pointer while the others slide out of
    // its way; a press without movement plays the song.

    private QueueItem? _pressed;
    private Point _pressPoint;
    private bool _dragging;
    private int _dragFrom = -1, _dragTarget = -1;
    private double _rowHeight;
    private readonly List<ContentPresenter> _dragRows = [];

    private static QueueItem? ItemAt(object source)
    {
        for (var d = source as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement { DataContext: QueueItem item }) return item;
        return null;
    }

    private void HistoryList_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemAt(e.OriginalSource) is { } item) Vm.PlayQueueItemCommand.Execute(item);
    }

    /// <summary>Puts Now playing at the top of the queue, so Recently played sits above the fold (scroll up for it).</summary>
    private void ScrollQueueToNowPlaying()
    {
        if (!Vm.ShowQueue) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (NowPlayingBlock == null || QueueContent == null || QueueScroller == null) return;
            QueueContent.UpdateLayout();
            var top = NowPlayingBlock.TransformToAncestor(QueueContent).Transform(new Point(0, 0)).Y;
            QueueScroller.ScrollToVerticalOffset(top);
        }));
    }

    private void UpNext_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = ItemAt(e.OriginalSource);
        _pressPoint = e.GetPosition(UpNextList);
    }

    private void UpNext_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(UpNextList);
        if (!_dragging)
        {
            if (Math.Abs(p.Y - _pressPoint.Y) < 5) return;
            BeginDrag();
            if (!_dragging) return;
        }
        UpdateDrag(p);
        AutoScroll(e.GetPosition(QueueScroller).Y);
    }

    private void UpNext_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging) EndDrag(commit: true);
        else if (_pressed != null && ItemAt(e.OriginalSource) == _pressed) Vm.PlayQueueItemCommand.Execute(_pressed);
        _pressed = null;
    }

    private void UpNext_LostCapture(object sender, MouseEventArgs e)
    {
        if (_dragging) EndDrag(commit: true);
    }

    private void BeginDrag()
    {
        _dragFrom = Vm.UpNextView.IndexOf(_pressed!);
        if (_dragFrom < 0) return;
        _dragRows.Clear();
        for (var i = 0; i < Vm.UpNextView.Count; i++)
        {
            if (UpNextList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) return;
            cp.RenderTransform = new TranslateTransform();
            _dragRows.Add(cp);
        }
        _rowHeight = _dragRows[_dragFrom].ActualHeight;
        _dragTarget = _dragFrom;
        _dragging = true;

        // Lift the dragged row above the others.
        var row = _dragRows[_dragFrom];
        Panel.SetZIndex(row, 10);
        row.RenderTransform = new TransformGroup { Children = { new ScaleTransform(1.03, 1.03, row.ActualWidth / 2, _rowHeight / 2), new TranslateTransform() } };
        if (VisualTreeHelper.GetChildrenCount(row) > 0 && VisualTreeHelper.GetChild(row, 0) is Border bd)
            bd.Background = (Brush)FindResource("SelectedBrush");
        UpNextList.CaptureMouse();
    }

    private void UpdateDrag(Point p)
    {
        var dy = p.Y - _pressPoint.Y;
        var dragged = _dragRows[_dragFrom];
        ((TranslateTransform)((TransformGroup)dragged.RenderTransform).Children[1]).Y = dy;

        var target = Math.Clamp(_dragFrom + (int)Math.Round(dy / _rowHeight), 0, _dragRows.Count - 1);
        if (target == _dragTarget) return;
        _dragTarget = target;

        // Rows between the original and the target slide up or down by one row.
        for (var i = 0; i < _dragRows.Count; i++)
        {
            if (i == _dragFrom) continue;
            var shift = i > _dragFrom && i <= target ? -_rowHeight : i < _dragFrom && i >= target ? _rowHeight : 0;
            var anim = new DoubleAnimation(shift, new Duration(TimeSpan.FromMilliseconds(160))) { EasingFunction = Motion.Ease };
            ((TranslateTransform)_dragRows[i].RenderTransform).BeginAnimation(TranslateTransform.YProperty, anim);
        }
    }

    private void AutoScroll(double y)
    {
        const double edge = 36;
        if (y < edge) QueueScroller.ScrollToVerticalOffset(QueueScroller.VerticalOffset - 8);
        else if (y > QueueScroller.ActualHeight - edge) QueueScroller.ScrollToVerticalOffset(QueueScroller.VerticalOffset + 8);
    }

    private void EndDrag(bool commit)
    {
        _dragging = false;
        if (UpNextList.IsMouseCaptured) UpNextList.ReleaseMouseCapture();
        var from = _dragFrom;
        var to = _dragTarget;

        // Settle the dragged row into its slot, then apply the new order (which rebuilds the rows).
        if (from >= 0 && from < _dragRows.Count &&
            _dragRows[from].RenderTransform is TransformGroup { Children: [ScaleTransform scale, TranslateTransform move] })
        {
            var settle = new DoubleAnimation((to - from) * _rowHeight, new Duration(TimeSpan.FromMilliseconds(140))) { EasingFunction = Motion.Ease };
            settle.Completed += (_, _) =>
            {
                ResetRows();
                if (commit && to != from) Vm.MoveQueueItem(from, to);
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, settle.Duration));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, settle.Duration));
            move.BeginAnimation(TranslateTransform.YProperty, settle);
        }
        else
        {
            ResetRows();
        }
    }

    private void ResetRows()
    {
        foreach (var row in _dragRows)
        {
            row.RenderTransform = Transform.Identity;
            Panel.SetZIndex(row, 0);
            if (VisualTreeHelper.GetChildrenCount(row) > 0 && VisualTreeHelper.GetChild(row, 0) is Border bd) bd.ClearValue(Border.BackgroundProperty);
        }
        _dragRows.Clear();
    }

    // ---------------------------------------------------------------- seek bar

    private void SeekBar_MouseDown(object sender, MouseButtonEventArgs e) => Vm.IsSeeking = true;

    private void SeekBar_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // Let the slider update its value first.
        Dispatcher.BeginInvoke(() =>
        {
            Vm.SeekTo(sender is Slider s ? s.Value : SeekBar.Value);
            Vm.IsSeeking = false;
        });
    }

    // ---------------------------------------------------------------- lyrics

    private void Lyric_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LyricLine line }) return;
        _lyrics.Resync(); // jumping to a line follows the song again
        _cinemaLyrics.Resync();
        Vm.SeekToLyric(line);
    }
    /// <summary>
    /// The lyrics fade out at the top and bottom edges of the view. A relative gradient would be stretched
    /// over all the lyrics (the whole song's height), so the first and last lines sat in the fade; this one
    /// is measured in pixels of what's on screen.
    /// </summary>
    private void LyricsScroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroller) return;
        var h = e.NewSize.Height;
        if (h <= 0) return;
        var cinema = scroller == CinemaLyricsScroller;
        double top = Math.Min(cinema ? 56 : 28, h * 0.08), bottom = Math.Min(cinema ? 130 : 90, h * 0.16);
        var mask = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, h) };
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
        mask.GradientStops.Add(new GradientStop(Colors.Black, top / h));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 1 - bottom / h));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        mask.Freeze();
        scroller.OpacityMask = mask;
    }

    // ---------------------------------------------------------------- cinema

    /// <summary>
    /// Cinema mode: the app's panels fade away and the now-playing view rises over the artwork backdrop
    /// (fade + a slight zoom settling in); leaving does the reverse.
    /// </summary>
    private void UpdateCinema()
    {
        var on = Vm.IsCinema;
        var ease = Motion.Ease;
        var d = new Duration(TimeSpan.FromMilliseconds(on ? 420 : 300));
        if (Cinema.RenderTransform is not ScaleTransform { IsFrozen: false } zoom)
            Cinema.RenderTransform = zoom = new ScaleTransform(1, 1);
        Cinema.RenderTransformOrigin = new Point(0.5, 0.5);

        ApplyBackdropSettings();
        if (on) WakeFromIdle(); // opened some other way (a hotkey) while asleep
        ShowCinemaChrome(true); // buttons start visible, then fade once the mouse rests
        if (!on) SetFullscreen(false);
        if (!on) ShowCinemaLook(false);
        if (on)
        {
            Dispatcher.BeginInvoke(() => UpdateCinemaPlace(animate: false), DispatcherPriority.Loaded);
            Cinema.Visibility = Visibility.Visible;
            Cinema.IsHitTestVisible = true;
            Root.IsHitTestVisible = false;
            Cinema.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.04, 1, d) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.04, 1, d) { EasingFunction = ease });
            var hide = new DoubleAnimation(0, d) { EasingFunction = ease };
            hide.Completed += (_, _) => { if (Vm.IsCinema) Root.Visibility = Visibility.Hidden; };
            Root.BeginAnimation(OpacityProperty, hide);
        }
        else
        {
            Root.Visibility = Visibility.Visible;
            Root.IsHitTestVisible = true;
            Cinema.IsHitTestVisible = false;
            ScrollQueueToNowPlaying(); // skipped while cinema was up
            _cinemaLyricsHidden = false;
            CinemaLyricsPane.BeginAnimation(OpacityProperty, null);
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.03, d) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.03, d) { EasingFunction = ease });
            var fade = new DoubleAnimation(0, d) { EasingFunction = ease };
            fade.Completed += (_, _) => { if (!Vm.IsCinema) Cinema.Visibility = Visibility.Collapsed; };
            Cinema.BeginAnimation(OpacityProperty, fade);
        }
    }

    // ---------------------------------------------------------------- Home's visualizer

    private void HomeScroller_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateHomeWave();

    /// <summary>The dots on Home stop once they're scrolled out of sight.</summary>
    private void UpdateHomeWave()
    {
        Wave.IsActive = HomeScroller.VerticalOffset < HomeHero.Height && WindowState != WindowState.Minimized && !_shadeShown;
        IdleDots.IsActive = WindowState != WindowState.Minimized;
    }

    // ---------------------------------------------------------------- cinema: changing songs

    private Brush? _cinemaCoverShown;
    private bool _cinemaLyricsHidden;

    /// <summary>
    /// The big cover swaps in place once the new one is ready; the old one stays on top and fades out, so
    /// skipping cross-fades the artwork instead of cutting.
    /// </summary>
    private void CrossfadeCinemaCover()
    {
        var old = _cinemaCoverShown;
        _cinemaCoverShown = CinemaCover.Background;
        if (old == null || !Vm.IsCinema || ReferenceEquals(old, CinemaCover.Background)) return;
        CinemaCoverOld.Background = old;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(460)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        fade.Completed += (_, _) => { if (CinemaCoverOld.Background == old) CinemaCoverOld.Background = null; };
        CinemaCoverOld.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// A new song in cinema: its title slides in. Its lyrics (see <see cref="HideCinemaLyrics"/>) are
    /// built out of sight and rise into view once they're all there (see <see cref="RevealCinemaLyrics"/>),
    /// instead of popping in a few lines at a time.
    /// </summary>
    private void CinemaSongChanged()
    {
        var ease = Motion.Ease;
        var d = TimeSpan.FromMilliseconds(420);
        CinemaSongTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, d) { EasingFunction = ease });
        if (CinemaSongTitle.RenderTransform is TranslateTransform { IsFrozen: false } slide)
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(16, 0, d) { EasingFunction = ease });
        else
        {
            CinemaSongTitle.RenderTransform = slide = new TranslateTransform();
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(16, 0, d) { EasingFunction = ease });
        }
    }

    /// <summary>The old song's lyrics step aside (not for the same song again: its lyrics stay).</summary>
    private void HideCinemaLyrics()
    {
        _cinemaLyricsHidden = true;
        CinemaLyricsPane.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(Vm.IsCinema ? 140 : 0)));
    }

    /// <summary>The new song's lyrics are built (and scrolled to the line being sung): they rise into view.</summary>
    private void RevealCinemaLyrics()
    {
        if (!_cinemaLyricsHidden) return;
        // After layout, so the lines are built and in place before anything shows.
        Dispatcher.BeginInvoke(() =>
        {
            if (!_cinemaLyricsHidden || Vm.IsLyricsLoading) return;
            _cinemaLyricsHidden = false;
            var ease = Motion.Ease;
            var d = TimeSpan.FromMilliseconds(520);
            CinemaLyricsPane.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            if (CinemaLyricsPane.RenderTransform is not TranslateTransform { IsFrozen: false } rise)
                CinemaLyricsPane.RenderTransform = rise = new TranslateTransform();
            rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(28, 0, d) { EasingFunction = ease });
        }, DispatcherPriority.ContextIdle);
    }

    // ---------------------------------------------------------------- taskbar thumbnail buttons

    private System.Windows.Shell.ThumbButtonInfo? _thumbPlay, _thumbMute;

    /// <summary>
    /// Like Spotify: hovering Yesify's taskbar icon shows Previous, Play / Pause, Next and Mute under the
    /// window's preview.
    /// </summary>
    private void SetUpTaskbarButtons()
    {
        System.Windows.Shell.ThumbButtonInfo Button(char glyph, string tip, Action click)
        {
            var b = new System.Windows.Shell.ThumbButtonInfo { ImageSource = Yesify.Icon.ToImage(glyph, Brushes.White), Description = tip, DismissWhenClicked = false };
            b.Click += (_, _) => click();
            return b;
        }
        _thumbPlay = Button('\uE768', L.T("Play"), () => Vm.TogglePlayCommand.Execute(null));
        _thumbMute = Button('\uE767', L.T("Mute"), () => Vm.ToggleMuteCommand.Execute(null));
        TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo
        {
            ThumbButtonInfos =
            {
                Button('\uE892', L.T("Previous"), () => Vm.PreviousCommand.Execute(null)),
                _thumbPlay,
                Button('\uE893', L.T("Next"), () => Vm.NextCommand.Execute(null)),
                _thumbMute,
            },
        };
        UpdateTaskbarButtons();
    }

    private void UpdateTaskbarButtons()
    {
        if (_thumbPlay == null || _thumbMute == null) return;
        _thumbPlay.ImageSource = Yesify.Icon.ToImage(Vm.IsPlaying ? '\uE769' : '\uE768', Brushes.White);
        _thumbPlay.Description = Vm.IsPlaying ? L.T("Pause") : L.T("Play");
        _thumbMute.ImageSource = Yesify.Icon.ToImage(Vm.IsMuted ? '\uE74F' : '\uE767', Brushes.White);
        _thumbMute.Description = Vm.IsMuted ? L.T("Unmute") : L.T("Mute");
    }

    // ---------------------------------------------------------------- warm songs under the pointer

    private DispatcherTimer? _warmTimer;
    private Track? _warmCandidate;

    /// <summary>
    /// Resting the pointer on a song for a moment starts finding its audio in the background (the slow
    /// part of starting a song), so a click on it plays almost at once.
    /// </summary>
    private void TrackRow_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Track track }) RestOn(track);
    }

    /// <summary>The pointer is on this song (null: it has left): after a moment its audio is looked up.</summary>
    private void RestOn(Track? track)
    {
        _warmCandidate = track;
        if (track == null)
        {
            _warmTimer?.Stop();
            return;
        }
        _warmTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(280), DispatcherPriority.Background, (_, _) =>
        {
            _warmTimer!.Stop();
            Vm.WarmTrack(_warmCandidate);
        }, Dispatcher);
        _warmTimer.Stop();
        _warmTimer.Start();
    }

    private void TrackRow_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Track track } && ReferenceEquals(track, _warmCandidate)) RestOn(null);
    }

    // ---------------------------------------------------------------- cinema: buttons fade when the mouse rests

    // ---------------------------------------------------------------- cinema: full screen

    private bool _fullscreen;
    private bool _wasMaximized;
    private Rect _windowedBounds;

    private void CinemaFullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);

    /// <summary>
    /// Full screen (cinema only), the plain WPF way: the window is placed over the whole screen it's on
    /// (taskbar area included) and kept on top; leaving puts it back where it was (normal or maximized).
    /// Nothing about the window's frame or style is changed, so Windows never redraws an old-style frame.
    /// </summary>
    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        _fullscreen = on;
        if (on)
        {
            _wasMaximized = WindowState == WindowState.Maximized;
            _windowedBounds = _wasMaximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
            // The screen the window is on, in device pixels, then in WPF units.
            var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
            GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref info);
            var m = info.Monitor;
            var toWpf = target.TransformFromDevice;
            var topLeft = toWpf.Transform(new Point(m.Left, m.Top));
            var bottomRight = toWpf.Transform(new Point(m.Right, m.Bottom));
            if (_wasMaximized) WindowState = WindowState.Normal;
            Topmost = true;
            Left = topLeft.X;
            Top = topLeft.Y;
            Width = bottomRight.X - topLeft.X;
            Height = bottomRight.Y - topLeft.Y;
            SetCorners(hwnd, 1); // square corners at the screen's edges
        }
        else
        {
            Topmost = false;
            SetCorners(hwnd, 2);
            Left = _windowedBounds.Left;
            Top = _windowedBounds.Top;
            Width = _windowedBounds.Width;
            Height = _windowedBounds.Height;
            if (_wasMaximized) WindowState = WindowState.Maximized;
        }
        CinemaFullButton.Content = on ? "\uE73F" : "\uE740";
        CinemaFullButton.ToolTip = on ? L.T("Exit full screen (Esc)") : L.T("Full screen (F11)");
        UpdateMaximizedState();
    }

    private static void SetCorners(IntPtr hwnd, int preference) =>
        DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref preference, sizeof(int));

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private DispatcherTimer? _cinemaIdle;
    private Point _cinemaMouse;

    private void Cinema_MouseMove(object sender, MouseEventArgs e)
    {
        // Ignore the tiny "moves" Windows reports without the mouse moving (e.g. when something redraws).
        var at = e.GetPosition(this);
        if ((at - _cinemaMouse).Length < 2) return;
        _cinemaMouse = at;
        ShowCinemaChrome(true);
    }

    /// <summary>
    /// Cinema's top buttons (and the pointer) show while the mouse moves and fade out after 2.5 s of rest,
    /// unless the pointer is on them.
    /// </summary>
    private void ShowCinemaChrome(bool show)
    {
        _cinemaIdle ??= new DispatcherTimer(TimeSpan.FromSeconds(2.5), DispatcherPriority.Background, (_, _) =>
        {
            _cinemaIdle!.Stop();
            if (Vm.IsCinema && !CinemaChrome.IsMouseOver && !CinemaLookPanel.IsHitTestVisible) ShowCinemaChrome(false);
        }, Dispatcher);
        _cinemaIdle.Stop();
        if (show && Vm.IsCinema) _cinemaIdle.Start();

        var visible = show || !Vm.IsCinema;
        if (CinemaChrome.IsHitTestVisible == visible && CinemaChrome.Tag is not null) return;
        CinemaChrome.Tag = true;
        CinemaChrome.IsHitTestVisible = visible;
        CinemaChrome.BeginAnimation(OpacityProperty, new DoubleAnimation(visible ? 1 : 0, TimeSpan.FromMilliseconds(visible ? 180 : 450)));
        Cinema.Cursor = visible ? null : Cursors.None;
    }

    private void SettingsCard_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true; // clicks inside the playlist editor don't close it

    // ---------------------------------------------------------------- window chrome

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateMaximizedState()
    {
        var max = WindowState == WindowState.Maximized;
        // A maximized borderless window overhangs the screen by the resize border.
        Root.Margin = max ? new Thickness(7) : new Thickness(0);
        Backdrop.Margin = Root.Margin;
        Cinema.Margin = Root.Margin; // cinema's buttons sit where the normal title bar's do
        CinemaMaxButton.Content = max ? "" : ""; // restore / maximize
        CinemaMaxButton.ToolTip = max ? L.T("Restore") : L.T("Maximize");
        MaxButton.Content = max ? "" : "";
    }
}
