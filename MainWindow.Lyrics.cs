// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// How lyrics are set in the side panel and in cinema (size, distance, blur), and where cinema's cover stands:
/// beside the lyrics, or in the middle of the window while there are none.
/// </summary>
public partial class MainWindow
{
    // ---------------------------------------------------------------- size, distance, blur

    private void ApplyLyricsLook()
    {
        Set(LyricsList, Vm.SideLook, main: 27, second: 18, translated: 15.5, gap: 9);
        Set(CinemaLyricsList, Vm.CinemaLook, main: 40, second: 25, translated: 22, gap: 14);
        _lyrics.BlurScale = 0.7 * Vm.SideLook.Blur / 100;
        _cinemaLyrics.BlurScale = Vm.CinemaLook.Blur / 100;
        _lyrics.Reflow();
        _cinemaLyrics.Reflow();
        _lyrics.Refresh(); // (nudged while paused: nothing else would show it)
        _cinemaLyrics.Refresh();

        // The line templates read these, so every line follows at once.
        static void Set(FrameworkElement list, LyricsLookView look, double main, double second, double translated, double gap)
        {
            var k = look.Size / 100;
            Put(list, "LyricSize", main * k);
            Put(list, "LyricSecondSize", second * k);
            Put(list, "LyricTranslatedSize", translated * k);
            Put(list, "LyricGap", new Thickness(0, gap * look.Gap / 100, 0, gap * look.Gap / 100));
        }

        static void Put(FrameworkElement list, string key, object value)
        {
            if (!Equals(list.Resources[key], value)) list.Resources[key] = value;
        }
    }

    // ---------------------------------------------------------------- where cinema's cover stands

    private bool? _cinemaCentered;
    private DispatcherTimer? _centerSoon;

    /// <summary>
    /// No lyrics (or they're still on their way): the cover and the player move to the middle. Once lyrics are
    /// there they ease back to the left and the lyrics rise in beside them. Lyrics that arrive within a moment
    /// don't move anything.
    /// </summary>
    private void UpdateCinemaPlace(bool animate)
    {
        _centerSoon?.Stop();
        if (Vm.IsLyricsLoading && animate && _cinemaCentered != true)
        {
            _centerSoon ??= new DispatcherTimer(TimeSpan.FromMilliseconds(260), DispatcherPriority.Normal, (_, _) =>
            {
                _centerSoon!.Stop();
                if (Vm.IsLyricsLoading) PlaceCinema(center: true, animate: true);
            }, Dispatcher);
            _centerSoon.Stop();
            _centerSoon.Start();
            return;
        }
        PlaceCinema(Vm.IsLyricsLoading || Vm.NoLyrics, animate);
    }

    private void PlaceCinema(bool center, bool animate)
    {
        var moved = _cinemaCentered != center;
        _cinemaCentered = center;
        if (CinemaSong.RenderTransform is not TranslateTransform { IsFrozen: false } shift) CinemaSong.RenderTransform = shift = new TranslateTransform();
        // From the middle of its own column to the middle of the window.
        var own = CinemaBody.Margin.Left + VisualTreeHelper.GetOffset(CinemaSong).X + CinemaSong.ActualWidth / 2;
        var to = center ? Cinema.ActualWidth / 2 - own : 0;
        if (!animate || !Vm.IsCinema || Cinema.ActualWidth < 1)
        {
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = to;
            return;
        }
        if (!moved && Math.Abs(shift.X - to) < 0.5) return;
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(780)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
    }

    private void Cinema_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_cinemaCentered is { } center) Dispatcher.BeginInvoke(() => PlaceCinema(center, animate: false), DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- cinema's lyrics settings

    private void CinemaLook_Click(object sender, RoutedEventArgs e) => ShowCinemaLook(CinemaLookPanel.Visibility != Visibility.Visible || !CinemaLookPanel.IsHitTestVisible);

    private void ShowCinemaLook(bool on)
    {
        CinemaLookButton.Tag = on;
        ShowPanel(CinemaLookPanel, on, fromTop: false);
        if (on) ShowCinemaChrome(true);
    }

    // ---------------------------------------------------------------- where the lyrics come from

    private bool _findingLyrics;

    /// <summary>The places this song's lyrics were found at, to pick from.</summary>
    private async void LyricsFrom_Click(object sender, RoutedEventArgs e)
    {
        if (_findingLyrics) return;
        _findingLyrics = true;
        try { await SettingsPanel.ShowLyricsSourcesAsync((UIElement)sender, Vm); }
        finally { _findingLyrics = false; }
    }

    /// <summary>A click anywhere else in cinema closes it.</summary>
    private void Cinema_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (CinemaLookPanel.IsHitTestVisible && !CinemaLookPanel.IsMouseOver && !CinemaLookButton.IsMouseOver) ShowCinemaLook(false);
    }
}
