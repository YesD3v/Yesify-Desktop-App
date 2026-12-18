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
/// Idle screen: after a while with nothing touched in this window (Settings, Screen saver; never in cinema),
/// the app's panels are taken out of the window altogether and its memory given back to Windows (re-trimmed
/// every 30 s; with music playing, collected and handed back after each song instead, see App.ReleaseAsleep), the backdrop stops moving and the UI refresh stops; what's left is the time, or the playing
/// song, or the dots (Settings, Sleep screen), in the look's colors. The window itself stays exactly as it is.
/// <para>Asleep, Yesify does next to nothing: the clock is looked at twice a minute, covers are let go of, a new
/// song is swapped in without a fade, and the dots (if picked) only move while music plays. Any input wakes it: a short "waking up" shows while the app is laid out again, then everything fades back in.</para>
/// </summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _idleTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _lastInput = DateTime.UtcNow;
    private DateTime _idleSince;
    private Point? _lastMouse;
    private bool _idle;
    private bool _waking;
    private Panel? _rootHost;
    private int _rootIndex;
    private DateTime _lastIdleTrim, _lastIdleRelease;
    private string? _releasedFor; // the song playing at the last release, asleep

    private void InitIdle()
    {
        AddHandler(PreviewMouseMoveEvent, new MouseEventHandler(Idle_MouseMove), true);
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(Idle_Input), true);
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(Idle_Input), true);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(Idle_Input), true);
        AddHandler(PreviewStylusDownEvent, new StylusDownEventHandler(Idle_Input), true);
        AddHandler(PreviewTouchDownEvent, new EventHandler<TouchEventArgs>(Idle_Input), true);
        Activated += (_, _) => NoteActivity();
        _idleTimer.Tick += (_, _) => IdleTick();
        _idleTimer.Start();
    }

    private void Idle_Input(object sender, RoutedEventArgs e)
    {
        // The key or click that wakes the idle screen does only that (Esc shouldn't also leave something).
        if (_idle) e.Handled = true;
        NoteActivity();
    }

    private void Idle_MouseMove(object sender, MouseEventArgs e)
    {
        // WPF also raises mouse moves when things move under a still mouse (the layout changing, the window
        // going full screen): only a real move of the pointer on screen counts.
        Point at;
        try { at = PointToScreen(e.GetPosition(this)); } catch (InvalidOperationException) { return; }
        var moved = _lastMouse is not { } last || Math.Abs(at.X - last.X) + Math.Abs(at.Y - last.Y) > 6;
        _lastMouse = at;
        if (moved) NoteActivity();
    }

    private void NoteActivity()
    {
        _lastInput = DateTime.UtcNow;
        // A moment's grace after dozing off, so the input that happened to land then doesn't wake it at once.
        if (_idle && !_waking && DateTime.UtcNow - _idleSince > TimeSpan.FromMilliseconds(700)) WakeFromIdle();
    }

    private void IdleTick()
    {
        if (_idle)
        {
            UpdateIdleClock();
            PaceIdleTimer();
            if (_rootHost != null && DateTime.UtcNow - _lastIdleTrim > TimeSpan.FromSeconds(30))
            {
                // Song changes and downloads touch new memory; the idle screen itself needs very little.
                _lastIdleTrim = DateTime.UtcNow;
                App.TrimWorkingSet(); // (not while music plays)
            }
            // With music, what the last song left behind is let go of once it has changed, and every few minutes.
            if (_rootHost != null && App.AudioPlaying() &&
                (Vm.CurrentTrack?.Key != _releasedFor || DateTime.UtcNow - _lastIdleRelease > TimeSpan.FromMinutes(4)))
                ReleaseAsleep();
            return;
        }
        var seconds = Vm.IdleSeconds;
        // Never doze off over the update screen.
        if (seconds <= 0 || Vm.IsCinema || Vm.IsUpdateScreenOpen || !IsLoaded) { _lastInput = DateTime.UtcNow; return; }
        if (DateTime.UtcNow - _lastInput >= TimeSpan.FromSeconds(seconds)) EnterIdle();
    }

    /// <summary>Asleep, the timer only comes round when the clock changes (and halfway, to give memory back).</summary>
    private void PaceIdleTimer()
    {
        var left = 60.05 - DateTime.Now.TimeOfDay.TotalSeconds % 60;
        _idleTimer.Interval = TimeSpan.FromSeconds(left > 31 ? left - 30 : left);
    }

    private void UpdateIdleClock()
    {
        var now = DateTime.Now;
        // "10:12" big, "PM" small beside it (nothing where the clock runs to 24).
        var mark = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat is { } f && f.ShortTimePattern.Contains('t')
            ? now.Hour < 12 ? f.AMDesignator : f.PMDesignator : "";
        var time = now.ToShortTimeString();
        IdleClock.Text = mark.Length > 0 ? time.Replace(mark, "").Trim() : time;
        IdleHalf.Text = mark;
        IdleTime.Text = time;
        IdleDate.Text = L.F($"{now:dddd, MMMM d}");
    }

    /// <summary>For the test harness: go idle now.</summary>
    internal void EnterIdleNow() => EnterIdle();

    private void EnterIdle()
    {
        if (_idle) return;
        _idle = true;
        _waking = false;
        _idleSince = DateTime.UtcNow;
        Vm.CloseSettingsCommand.Execute(null);
        Vm.CloseSearchCommand.Execute(null);
        Vm.IsAsleep = true;
        ApplyBackdropSettings();
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };

        UpdateIdleClock();
        PaceIdleTimer();
        IdleSleep.Visibility = Visibility.Visible;
        IdleSleep.BeginAnimation(OpacityProperty, null);
        IdleSleep.Opacity = 1;
        IdleWake.BeginAnimation(OpacityProperty, null);
        IdleWake.Opacity = 0;
        IdleWake.Visibility = Visibility.Collapsed;
        IdleScreen.Visibility = Visibility.Visible;
        IdleScreen.IsHitTestVisible = true;
        IdleScreen.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(900)) { EasingFunction = ease });

        // The app fades away, then is taken out of the layout altogether while nobody's looking.
        Root.IsHitTestVisible = false;
        var hide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(700)) { EasingFunction = ease };
        hide.Completed += (_, _) =>
        {
            if (!_idle || _waking) return;
            // Out of the window altogether, so the graphics side drops everything it holds for the panels too.
            Root.Visibility = Visibility.Collapsed;
            if (Root.Parent is Panel host)
            {
                _rootHost = host;
                _rootIndex = host.Children.IndexOf(Root);
                host.Children.Remove(Root);
            }
            Vm.SetUiVisible(false);
            AsyncImage.Release(Root);
            UpdateBackdropMotion();
            _lyrics.Refresh();
            _cinemaLyrics.Refresh();
            // Give the memory back now, and again once finalizers have let go of images and handles (with music
            // playing too, the safe way: see App.ReleaseAsleep).
            Dispatcher.BeginInvoke(ReleaseAsleep, DispatcherPriority.ApplicationIdle);
            _lastIdleTrim = DateTime.UtcNow;
            var again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            again.Tick += (_, _) => { again.Stop(); if (_idle && !_waking) ReleaseAsleep(); };
            again.Start();
        };
        Root.BeginAnimation(OpacityProperty, hide);
    }

    private void ReleaseAsleep()
    {
        _lastIdleRelease = DateTime.UtcNow;
        _releasedFor = Vm.CurrentTrack?.Key;
        App.ReleaseAsleep();
    }

    /// <summary>For the test harness: wake now.</summary>
    internal void WakeFromIdleNow() => WakeFromIdle();

    private async void WakeFromIdle()
    {
        if (!_idle || _waking) return;
        _waking = true;
        var started = DateTime.UtcNow;
        var ease = Motion.Ease;

        // "Waking up…" while the app is put back and laid out behind the overlay.
        var sleepOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
        sleepOut.Completed += (_, _) => { if (_waking) IdleSleep.Visibility = Visibility.Collapsed; };
        IdleSleep.BeginAnimation(OpacityProperty, sleepOut);
        IdleWake.Visibility = Visibility.Visible;
        IdleWake.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(120), EasingFunction = ease });

        _idleTimer.Interval = TimeSpan.FromSeconds(1);
        if (_rootHost != null)
        {
            _rootHost.Children.Insert(Math.Min(_rootIndex, _rootHost.Children.Count), Root);
            _rootHost = null;
            AsyncImage.Restore(Root);
        }
        Vm.SetUiVisible(true);
        Root.BeginAnimation(OpacityProperty, null);
        Root.Opacity = 0;
        Root.Visibility = Visibility.Visible;
        RepaintAll();
        _lyrics.Refresh();
        _cinemaLyrics.Refresh();

        // Let every tab lay itself out and render once, and show the loader at least briefly so it doesn't flash.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        var left = TimeSpan.FromMilliseconds(750) - (DateTime.UtcNow - started);
        if (left > TimeSpan.Zero) await Task.Delay(left);
        if (!_idle) return;

        ScrollQueueToNowPlaying();
        var d = TimeSpan.FromMilliseconds(420);
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
        var overlayOut = new DoubleAnimation(0, d) { EasingFunction = ease };
        overlayOut.Completed += (_, _) =>
        {
            if (_idle) return; // dozed off again meanwhile
            IdleScreen.Visibility = Visibility.Collapsed;
        };
        IdleScreen.IsHitTestVisible = false;
        Root.IsHitTestVisible = !Vm.IsCinema;
        _idle = false;
        _waking = false;
        Vm.IsAsleep = false;
        _lastInput = DateTime.UtcNow;
        ApplyBackdropSettings();
        IdleScreen.BeginAnimation(OpacityProperty, overlayOut);
    }
}
