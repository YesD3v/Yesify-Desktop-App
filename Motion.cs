// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Yesify;

/// <summary>How things move in Yesify: off quickly, then a long soft landing. Everything that arrives uses this curve.</summary>
internal static class Motion
{
    public static readonly IEasingFunction Ease = Make();

    private static QuarticEase Make()
    {
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    public static DoubleAnimation To(double to, double ms, double delay = 0) =>
        new(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Ease, BeginTime = TimeSpan.FromMilliseconds(delay) };

    public static DoubleAnimation Between(double from, double to, double ms, double delay = 0) =>
        new(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Ease, BeginTime = TimeSpan.FromMilliseconds(delay) };
}

/// <summary>Menus: as tall as the screen allows, then they scroll.</summary>
public static class Menus
{
    public static double MaxHeight => Math.Max(240, SystemParameters.WorkArea.Height - 40);
}

/// <summary>
/// The press: whatever you click gives in a little and springs back, the same everywhere (buttons, tabs, chips,
/// tiles, song rows). It shrinks by a few pixels rather than by a percentage, so a wide row and a small icon
/// feel alike.
/// </summary>
internal static class Press
{
    private static bool _on;
    private static readonly ConditionalWeakTable<FrameworkElement, ScaleTransform> Scales = [];
    private static FrameworkElement? _pressed;

    /// <summary>Switches it on for the whole app (once).</summary>
    public static void Enable()
    {
        if (_on) return;
        _on = true;
        foreach (var type in new[] { typeof(ButtonBase), typeof(ListBoxItem) })
        {
            EventManager.RegisterClassHandler(type, UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), true);
            EventManager.RegisterClassHandler(type, UIElement.MouseLeaveEvent, new MouseEventHandler((s, _) => { if (s == _pressed) Release(); }), true);
            EventManager.RegisterClassHandler(type, UIElement.LostMouseCaptureEvent, new MouseEventHandler((s, _) => { if (s == _pressed) Release(); }), true);
        }
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => Release()), true);
    }

    private static bool Counts(DependencyObject d) => d switch
    {
        ToggleButton or RepeatButton => false, // switches slide, scrollbars scroll
        ButtonBase => true,
        ListBoxItem { DataContext: Models.Track } => true,
        _ => false,
    };

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        // Only the innermost thing under the pointer: a heart in a row doesn't press the row.
        for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ToggleButton) return;
            if (!Counts(d)) continue;
            if (d == sender) Down((FrameworkElement)d);
            return;
        }
    }

    internal static void Down(FrameworkElement el)
    {
        Release();
        if (!Scales.TryGetValue(el, out var scale) || el.RenderTransform != scale)
        {
            if (el.RenderTransform is { } own && own != Transform.Identity && !own.Value.IsIdentity) return; // it's being moved by something else
            scale = new ScaleTransform(1, 1);
            Scales.AddOrUpdate(el, scale);
            el.RenderTransform = scale;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        _pressed = el;
        Move(scale, Math.Clamp(1 - 5 / Math.Max(1, Math.Max(el.ActualWidth, el.ActualHeight)), 0.9, 0.994), 90);
    }

    /// <summary>A heart that's just been filled: it swells, then settles back with a little bounce.</summary>
    internal static void Pop(FrameworkElement el)
    {
        if (!Scales.TryGetValue(el, out var scale) || el.RenderTransform != scale)
        {
            if (el.RenderTransform is { } own && own != Transform.Identity && !own.Value.IsIdentity) return; // it's being moved by something else
            scale = new ScaleTransform(1, 1);
            Scales.AddOrUpdate(el, scale);
            el.RenderTransform = scale;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        var pop = new DoubleAnimationUsingKeyFrames();
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(440)), new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    internal static void Release()
    {
        if (_pressed is not { } el) return;
        _pressed = null;
        if (Scales.TryGetValue(el, out var scale)) Move(scale, 1, 320);
    }

    private static void Move(ScaleTransform scale, double to, double ms)
    {
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion.To(to, ms));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion.To(to, ms));
    }
}
