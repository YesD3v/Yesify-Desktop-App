// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Yesify.Models;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Freely resizable little player, on top of everything unless that's switched off. The layout follows the
/// window's shape: wide windows put the cover on the left with the info beside it, tall/square ones put the
/// cover on top. Controls, times and the line being sung appear when there's room. What it looks like and how
/// it behaves is in Settings, Miniplayer.
/// </summary>
public partial class MiniPlayerWindow : Window, IFrostSource
{
    public IEnumerable<Visual> FrostLayers => [Root];

    private readonly MainViewModel _vm;
    private const double EdgeGap = 14; // between it and the edge of the screen it snaps to
    private Track? _colorTrack;
    private IntPtr _hwnd;

    public MiniPlayerWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Theme.KeepDark(this); // it sits on the cover's colors, in the light theme too
        if (vm.MiniSeeThrough) MakeSeeThrough();
        Press.Enable();

        var b = vm.MiniBounds;
        Width = Math.Clamp(b.Width, MinWidth, MaxWidth);
        Height = Math.Clamp(b.Height, MinHeight, MaxHeight);
        var area = SystemParameters.WorkArea;
        if (b.Left is { } l && b.Top is { } t &&
            l >= SystemParameters.VirtualScreenLeft && t >= SystemParameters.VirtualScreenTop &&
            l + Width <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            t + Height <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        {
            Left = l;
            Top = t;
        }
        else
        {
            Left = area.Right - Width - EdgeGap;
            Top = area.Bottom - Height - EdgeGap;
        }

        SizeChanged += (_, _) => ApplyLayout();
        // Clicking another app shouldn't push it behind anything: re-pin it above all windows.
        Deactivated += (_, _) => PinOnTop();
        MouseEnter += (_, _) => ShowHovered();
        MouseLeave += (_, _) => ShowHovered();
        MouseWheel += (_, e) =>
        {
            _vm.Volume = Math.Clamp(Math.Round(_vm.Volume + Math.Sign(e.Delta) * 0.05, 2), 0, 1);
            ShowVolume();
        };
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.MiniOptionsChanged += ApplyOptions;
        Theme.Changed += OnThemeChanged;
        WatchTrack(_vm.CurrentTrack);
        ApplyOptions();
    }

    /// <summary>How loud it is now, for a moment, while the wheel turns it.</summary>
    private void ShowVolume()
    {
        VolumeText.Text = L.F($"Volume {Math.Round(_vm.Volume * 100)}%");
        VolumeNote.BeginAnimation(OpacityProperty, Motion.To(1, 120));
        _volumeTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.1), DispatcherPriority.Background, (_, _) =>
        {
            _volumeTimer!.Stop();
            VolumeNote.BeginAnimation(OpacityProperty, Motion.To(0, 320));
        }, Dispatcher);
        _volumeTimer.Stop();
        _volumeTimer.Start();
    }

    private DispatcherTimer? _volumeTimer;

    // ---------------------------------------------------------------- Settings, Miniplayer

    private void ApplyOptions()
    {
        if (AllowsTransparency != _vm.MiniSeeThrough && IsLoaded)
        {
            _vm.RebuildMiniPlayer(); // (a window can't become see-through once it's made: a new one takes its place)
            return;
        }
        Topmost = _vm.MiniOnTop;
        ShowInTaskbar = _vm.MiniTaskbar;
        if (_vm.MiniOnTop) PinOnTop();
        ApplyLayout();
        ShowHovered();
        UpdatePassThrough();
        _ = UpdateColorsAsync(_colorTrack);
    }

    public static readonly DependencyProperty SolidityProperty = DependencyProperty.Register(nameof(Solidity), typeof(double), typeof(MiniPlayerWindow),
        new PropertyMetadata(1.0, (d, e) => ((MiniPlayerWindow)d).SetSolidity((double)e.NewValue)));

    /// <summary>How see-through the whole window is (1: not at all).</summary>
    public double Solidity { get => (double)GetValue(SolidityProperty); set => SetValue(SolidityProperty, value); }

    /// <summary>The pointer came or went: solid with its buttons while it's here, as set in Settings while it isn't.</summary>
    private void ShowHovered()
    {
        if (_ghost) return; // clicks pass through it, and the pointer is over it: see-through (CheckPassThrough)
        var here = IsMouseOver;
        BeginAnimation(SolidityProperty, Motion.To(here ? 1 : _vm.MiniOpacity / 100, here ? 140 : 420));
        var buttons = here || !_vm.MiniQuiet;
        foreach (var el in new UIElement[] { Controls, Times, SeekBar }) el.BeginAnimation(OpacityProperty, Motion.To(buttons ? 1 : 0, buttons ? 140 : 320));
    }

    /// <summary>Only a see-through window can be (WPF keeps an ordinary one solid); it's one when it needs to be.</summary>
    private void SetSolidity(double value)
    {
        if (AllowsTransparency) Opacity = Math.Clamp(value, 0.1, 1);
    }

    /// <summary>
    /// Made see-through (before it's shown): for its opacity setting, and so clicks can pass through it. It draws
    /// its own rounded corners then, and Windows' shadow goes. Otherwise it stays an ordinary window, which costs
    /// nothing extra to show.
    /// </summary>
    private void MakeSeeThrough()
    {
        AllowsTransparency = true;
        var back = Background;
        Background = Brushes.Transparent;
        Root.Background = back;
        Root.SizeChanged += (_, _) => Root.Clip = new RectangleGeometry(new Rect(Root.RenderSize), 8, 8);
    }

    // ---------------------------------------------------------------- clicks that pass through

    // Over a game (or always, as set in Settings) clicks go through it to what's under it, so it never takes the
    // game out of focus. With the pointer over it, it turns see-through; holding Ctrl over it makes it usable.
    // Windows says nothing while clicks pass, so a light check every 120 ms keeps up with the pointer and with
    // what's in front.

    private DispatcherTimer? _passTimer;
    private bool _passing; // clicks go through it now
    private bool _held;    // Ctrl was held over it: usable until the pointer leaves
    private bool _ghost;   // see-through, because the pointer is over it while clicks pass

    private void UpdatePassThrough()
    {
        if (_vm.MiniClicks == "never")
        {
            _passTimer?.Stop();
            _held = false;
            SetPassing(false);
            SetGhost(false, over: false);
            return;
        }
        _passTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => CheckPassThrough(), Dispatcher);
        _passTimer.Start();
        CheckPassThrough();
    }

    private void CheckPassThrough()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        var pass = _vm.MiniClicks == "always" || _vm.MiniClicks == "games" && FullScreenInFront();
        var over = GetCursorPos(out var p) && GetWindowRect(_hwnd, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        if (!over) _held = false;
        else if (pass && (GetAsyncKeyState(0x11 /* Ctrl */) & 0x8000) != 0) _held = true;
        SetPassing(pass && !_held);
        SetGhost(_passing && over, over);
    }

    private void SetPassing(bool on)
    {
        // (Clicks only pass through a see-through window: it's made one when this is on.)
        if (on == _passing || _hwnd == IntPtr.Zero || !AllowsTransparency) return;
        _passing = on;
        const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20;
        var style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, on ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT);
    }

    private void SetGhost(bool on, bool over)
    {
        if (on == _ghost) return;
        _ghost = on;
        if (on)
        {
            BeginAnimation(SolidityProperty, Motion.To(0.28, 180));
            VolumeText.Text = L.T("Hold Ctrl to use it");
            VolumeNote.BeginAnimation(OpacityProperty, Motion.To(1, 160));
        }
        else
        {
            VolumeNote.BeginAnimation(OpacityProperty, Motion.To(0, over ? 120 : 260));
            ShowHovered();
        }
    }

    /// <summary>A game or video fills the screen of the window in front (not Yesify, not the desktop).</summary>
    private bool FullScreenInFront()
    {
        // 2: something full screen, 3: a game drawing straight to the screen, 4: presenting
        if (SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4) return true;
        var front = GetForegroundWindow();
        if (front == IntPtr.Zero || front == _hwnd) return false;
        GetWindowThreadProcessId(front, out var pid);
        if (pid == Environment.ProcessId) return false;
        var name = new System.Text.StringBuilder(64);
        GetClassName(front, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(front, out var r) || !GetMonitorInfo(MonitorFromWindow(front, 2 /* nearest */), ref info)) return false;
        return r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
    }

    // ---------------------------------------------------------------- layout

    private void ApplyLayout()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var wide = w > h * 1.25;
        var pad = Math.Min(w, h) < 200 ? 10.0 : 16.0;
        Body.Margin = new Thickness(pad);

        bool showControls, showTimes, showLine;
        if (wide)
        {
            // [cover] [title / artist / progress / controls]
            CoverColumn.Width = new GridLength(Math.Max(0, h - 2 * pad));
            InfoColumn.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(Info, 0);
            Grid.SetColumn(Info, 1);
            Grid.SetRowSpan(CoverHost, 2);
            Info.Margin = new Thickness(pad, 0, 0, 0);
            Info.VerticalAlignment = VerticalAlignment.Center;
            TitleText.HorizontalAlignment = ArtistText.HorizontalAlignment = LineText.HorizontalAlignment = HorizontalAlignment.Left;
            LineText.TextAlignment = TextAlignment.Left;
            TitleText.Margin = new Thickness(0);
            TitleText.FontSize = Math.Clamp(h / 8, 13, 22);
            ArtistText.FontSize = Math.Clamp(h / 11, 11, 16);
            LineText.FontSize = Math.Clamp(h / 10, 11.5, 17);
            // With the line being sung, the times make room for it.
            var line = _vm.MiniLyrics;
            showControls = h >= (line ? 182 : 150) && w >= 360;
            showTimes = h >= (line ? 208 : 120);
            showLine = h >= 110;
        }
        else
        {
            // cover on top, info underneath
            CoverColumn.Width = new GridLength(1, GridUnitType.Star);
            InfoColumn.Width = new GridLength(0);
            Grid.SetRow(Info, 1);
            Grid.SetColumn(Info, 0);
            Grid.SetRowSpan(CoverHost, 1);
            Info.Margin = new Thickness(0);
            Info.VerticalAlignment = VerticalAlignment.Bottom;
            TitleText.HorizontalAlignment = ArtistText.HorizontalAlignment = LineText.HorizontalAlignment = HorizontalAlignment.Center;
            LineText.TextAlignment = TextAlignment.Center;
            TitleText.Margin = new Thickness(0, w < 260 ? 8 : 14, 0, 0);
            TitleText.FontSize = Math.Clamp(w / 17, 12, 24);
            ArtistText.FontSize = Math.Clamp(w / 24, 11, 16);
            LineText.FontSize = Math.Clamp(w / 21, 11.5, 19);
            showControls = w >= 250 && h >= 300;
            showTimes = h >= 260;
            showLine = h >= 230;
        }

        Controls.Visibility = showControls ? Visibility.Visible : Visibility.Collapsed;
        Times.Visibility = showTimes ? Visibility.Visible : Visibility.Collapsed;
        _roomForLine = showLine;
        // Two lines' room, so nothing moves when a long line follows a short one.
        LineText.TextWrapping = wide ? TextWrapping.NoWrap : TextWrapping.Wrap;
        LineBox.Height = LineText.FontSize * (wide ? 1.45 : 2.6);
        ShowLine();
    }

    private void CoverHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var side = Math.Max(0, Math.Min(CoverHost.ActualWidth, CoverHost.ActualHeight));
        Cover.Width = Cover.Height = side;
        // Too little room for a useful cover (very short tall window): show just the info.
        Cover.Visibility = side < 36 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------------------------------------------------------- the line being sung

    private bool _roomForLine;

    private void ShowLine()
    {
        var on = _vm.MiniLyrics && _roomForLine && !_vm.NoLyrics && _vm.Lyrics.Any(l => l.Time != null);
        LineBox.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        var text = _vm.CurrentLyric is { IsBreak: false } line ? line.Text : "";
        if (LineText.Text == text) return;
        LineText.Text = text;
        LineText.BeginAnimation(OpacityProperty, Motion.Between(0, 1, 260));
        if (LineText.RenderTransform is TranslateTransform { IsFrozen: false } rise) rise.BeginAnimation(TranslateTransform.YProperty, Motion.Between(7, 0, 320));
    }

    // ---------------------------------------------------------------- background

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.CurrentTrack): WatchTrack(_vm.CurrentTrack); break;
            case nameof(MainViewModel.CurrentLyric) or nameof(MainViewModel.NoLyrics) or nameof(MainViewModel.IsLyricsLoading): ShowLine(); break;
        }
    }

    // Covers can arrive after the track starts (playlist covers load lazily), so follow ImageUrl too.
    private void WatchTrack(Track? track)
    {
        if (_colorTrack != null) _colorTrack.PropertyChanged -= OnTrackPropertyChanged;
        _colorTrack = track;
        if (track != null) track.PropertyChanged += OnTrackPropertyChanged;
        _ = UpdateColorsAsync(track);
    }

    private void OnTrackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Track.ImageUrl)) _ = UpdateColorsAsync(_colorTrack);
    }

    private void OnThemeChanged() => _ = UpdateColorsAsync(_colorTrack);

    private async Task UpdateColorsAsync(Track? track)
    {
        var (a, b) = await CoverColors.GetAsync(track?.ImageUrl);
        var picture = _vm.MiniBack == "cover" ? (await CoverColors.GetBackdropAsync(track?.ImageUrl)).Image : null;
        if (track != _colorTrack) return; // a newer song won the race
        if (Theme.IsHalftone) (a, b) = (Theme.Mix(Theme.DarkAccent, Colors.Black, 0.78), Color.FromRgb(0x07, 0x08, 0x07));
        if (_vm.MiniBack == "plain") a = b = Color.FromRgb(0x12, 0x12, 0x15);
        var duration = TimeSpan.FromMilliseconds(700);
        StopA.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(a, duration));
        StopB.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(b, duration));
        if (picture != null) Blurred.Source = picture;
        Blurred.BeginAnimation(OpacityProperty, new DoubleAnimation(picture != null ? 0.85 : 0, duration));
        Veil.BeginAnimation(OpacityProperty, new DoubleAnimation(picture != null ? 1 : 0, duration));
    }

    // ---------------------------------------------------------------- input

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        var (left, top) = (Left, Top);
        DragMove(); // (until it's let go of)
        // Only where it was dragged to: a plain click (or a double one) leaves it where it is.
        if (_vm.MiniSnap && (Math.Abs(Left - left) > 1 || Math.Abs(Top - top) > 1)) SnapToEdges();
    }

    /// <summary>Let go near an edge of the screen, it slides up to it.</summary>
    private void SnapToEdges()
    {
        if (_hwnd == IntPtr.Zero || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(_hwnd, 2 /* nearest */), ref info)) return;
        var toWpf = target.TransformFromDevice;
        var area = new Rect(toWpf.Transform(new Point(info.Work.Left, info.Work.Top)), toWpf.Transform(new Point(info.Work.Right, info.Work.Bottom)));
        const double Near = 38, Gap = EdgeGap;
        Glide(LeftProperty, Left, Place(Left, Left + ActualWidth, area.Left, area.Right, ActualWidth));
        Glide(TopProperty, Top, Place(Top, Top + ActualHeight, area.Top, area.Bottom, ActualHeight));

        static double Place(double from, double to, double start, double end, double size) =>
            Math.Abs(from - start) < Near || from < start ? start + Gap : Math.Abs(end - to) < Near || to > end ? end - Gap - size : from;

        void Glide(DependencyProperty side, double from, double to)
        {
            if (Math.Abs(from - to) < 0.5) return;
            var slide = Motion.Between(from, to, 260);
            slide.FillBehavior = FillBehavior.Stop;
            slide.Completed += (_, _) => SetValue(side, to);
            BeginAnimation(side, slide);
        }
    }

    private void Cover_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _vm.TogglePlayCommand.Execute(null);
            e.Handled = true;
        }
        // A single press falls through to Root and drags the window.
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_vm.RunShortcut(new Chord(Keyboard.Modifiers, e.Key == Key.System ? e.SystemKey : e.Key), typing: false)) e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    /// <summary>A right-click has the options that matter while looking at it.</summary>
    private void Root_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Root.ContextMenu!;
        menu.Items.Clear();
        MenuItem Entry(string text, Action click)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
            return item;
        }
        Entry(L.T("Open full player"), () => _vm.OpenFullPlayerCommand.Execute(null));
        Entry(_vm.MiniOnTop ? L.T("Don't stay on top") : L.T("Stay on top"), () => _vm.MiniOnTop = !_vm.MiniOnTop);
        Entry(_vm.MiniLyrics ? L.T("Hide lyrics") : L.T("Show lyrics"), () => _vm.MiniLyrics = !_vm.MiniLyrics);
        Entry(_vm.MiniClicks == "never" ? L.T("Let clicks pass through") : L.T("Stop letting clicks through"), () => _vm.SetMiniClicksCommand.Execute(_vm.MiniClicks == "never" ? "always" : "never"));
        menu.Items.Add(new Separator());
        Entry(L.T("Miniplayer settings"), () =>
        {
            _vm.OpenFullPlayerCommand.Execute(null);
            _vm.OpenSettingsCommand.Execute("mini");
        });
        Entry(L.T("Close"), Close);
    }

    private void SeekBar_MouseDown(object sender, MouseButtonEventArgs e) => _vm.IsSeeking = true;

    private void SeekBar_MouseUp(object sender, MouseButtonEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _vm.SeekTo(SeekBar.Value);
            _vm.IsSeeking = false;
        });
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    internal void RememberPlace() => _vm.SaveMiniBounds(Left, Top, ActualWidth, ActualHeight);

    protected override void OnClosing(CancelEventArgs e)
    {
        _vm.SaveMiniBounds(Left, Top, ActualWidth, ActualHeight);
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _passTimer?.Stop();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.MiniOptionsChanged -= ApplyOptions;
        Theme.Changed -= OnThemeChanged;
        if (_colorTrack != null) _colorTrack.PropertyChanged -= OnTrackPropertyChanged;
        DataContext = null;
        base.OnClosed(e);
    }

    // ---------------------------------------------------------------- native bits

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        // Windows 11 rounded corners (and shadow) without a transparent window.
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(_hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        PinOnTop();
        SetSolidity(Solidity);
        ApplyLayout();
    }

    /// <summary>Moves the window to the top of the always-on-top band without stealing focus.</summary>
    private void PinOnTop()
    {
        if (_hwnd == IntPtr.Zero || !_vm.MiniOnTop) return;
        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
        SetWindowPos(_hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int size);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
}
