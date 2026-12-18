// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Yesify;

/// <summary>
/// Pointer handling for the flat sliders (their template has no Track/Thumb): press or drag anywhere sets the
/// value under the pointer, edge to edge, and the mouse wheel steps by <see cref="WheelStepProperty"/>.
/// <para>What's drawn is <see cref="ShownProperty"/>, not the value: it follows the pointer freely while the
/// value moves in steps (<see cref="StepProperty"/>), and when you let go it eases onto the step. Changes from
/// elsewhere (the wheel, a reset) glide too.</para>
/// Values are set with SetCurrentValue so one-way bindings (the seek bar) keep working.
/// </summary>
public static class SliderDrag
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SliderDrag), new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>Wheel step in value units; 0 disables the wheel (the seek bar).</summary>
    public static readonly DependencyProperty WheelStepProperty = DependencyProperty.RegisterAttached(
        "WheelStep", typeof(double), typeof(SliderDrag), new PropertyMetadata(0.0));

    /// <summary>The value moves in steps of this; 0 for any value.</summary>
    public static readonly DependencyProperty StepProperty = DependencyProperty.RegisterAttached(
        "Step", typeof(double), typeof(SliderDrag), new PropertyMetadata(0.0));

    /// <summary>The value as drawn (see the class).</summary>
    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(double), typeof(SliderDrag), new PropertyMetadata(0.0));

    private static readonly DependencyProperty GlideProperty = DependencyProperty.RegisterAttached(
        "Glide", typeof(Glide), typeof(SliderDrag));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);
    public static double GetWheelStep(DependencyObject d) => (double)d.GetValue(WheelStepProperty);
    public static void SetWheelStep(DependencyObject d, double value) => d.SetValue(WheelStepProperty, value);
    public static double GetStep(DependencyObject d) => (double)d.GetValue(StepProperty);
    public static void SetStep(DependencyObject d, double value) => d.SetValue(StepProperty, value);
    public static double GetShown(DependencyObject d) => (double)d.GetValue(ShownProperty);
    public static void SetShown(DependencyObject d, double value) => d.SetValue(ShownProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider s) return;
        if ((bool)e.NewValue)
        {
            s.SetValue(GlideProperty, new Glide(s));
            s.MouseLeftButtonDown += OnDown;
            s.MouseMove += OnMove;
            s.MouseLeftButtonUp += OnUp;
            s.LostMouseCapture += OnLost;
            s.MouseWheel += OnWheel;
        }
        else
        {
            (s.GetValue(GlideProperty) as Glide)?.Dispose();
            s.ClearValue(GlideProperty);
            s.MouseLeftButtonDown -= OnDown;
            s.MouseMove -= OnMove;
            s.MouseLeftButtonUp -= OnUp;
            s.LostMouseCapture -= OnLost;
            s.MouseWheel -= OnWheel;
        }
    }

    private static Glide Of(Slider s) => (Glide)s.GetValue(GlideProperty);

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        var s = (Slider)sender;
        s.CaptureMouse();
        Of(s).Dragging = true;
        SetFromPointer(s, e);
        e.Handled = true; // don't start a window drag (miniplayer)
    }

    private static void OnMove(object sender, MouseEventArgs e)
    {
        var s = (Slider)sender;
        if (s.IsMouseCaptured) SetFromPointer(s, e);
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        var s = (Slider)sender;
        if (!s.IsMouseCaptured) return;
        SetFromPointer(s, e);
        s.ReleaseMouseCapture();
    }

    private static void OnLost(object sender, MouseEventArgs e)
    {
        var s = (Slider)sender;
        Of(s).Dragging = false;
        Of(s).To(s.Value); // onto the step
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var s = (Slider)sender;
        var step = GetWheelStep(s);
        if (step <= 0) return;
        var v = Math.Clamp(s.Value + Math.Sign(e.Delta) * step, s.Minimum, s.Maximum);
        s.SetCurrentValue(RangeBase.ValueProperty, Math.Clamp(Math.Round(v / step) * step, s.Minimum, s.Maximum));
        e.Handled = true;
    }

    private static void SetFromPointer(Slider s, MouseEventArgs e)
    {
        if (s.ActualWidth <= 0) return;
        var fraction = Math.Clamp(e.GetPosition(s).X / s.ActualWidth, 0, 1);
        var at = s.Minimum + fraction * (s.Maximum - s.Minimum);
        Of(s).To(at);
        var step = GetStep(s);
        var value = step > 0 ? Math.Clamp(Math.Round(at / step) * step, s.Minimum, s.Maximum) : at;
        if (value != s.Value) s.SetCurrentValue(RangeBase.ValueProperty, value);
    }

    /// <summary>Moves what's drawn toward where it should be, frame by frame, and stops when it's there.</summary>
    private sealed class Glide : IDisposable
    {
        private readonly Slider _s;
        private readonly Stopwatch _clock = new();
        private double _target;
        private bool _running;

        public bool Dragging { get; set; }

        public Glide(Slider s)
        {
            _s = s;
            _target = s.Value;
            SetShown(s, s.Value);
            s.ValueChanged += OnValue;
            s.Unloaded += OnGone;
        }

        private void OnValue(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!Dragging) To(e.NewValue);
        }

        public void To(double target)
        {
            _target = target;
            var range = _s.Maximum - _s.Minimum;
            // Not seen, or less than a pixel or two (the seek bar ticking along): straight there.
            var pixels = range > 0 ? Math.Abs(target - GetShown(_s)) / range * _s.ActualWidth : 0;
            if (!_s.IsVisible || !_s.IsLoaded || !_running && !Dragging && pixels < 2)
            {
                Stop();
                SetShown(_s, target);
                return;
            }
            if (_running) return;
            _running = true;
            _clock.Restart();
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var dt = Math.Min(0.05, _clock.Elapsed.TotalSeconds);
            _clock.Restart();
            var shown = GetShown(_s);
            shown += (_target - shown) * (1 - Math.Exp(-dt * (Dragging ? 30 : 13)));
            var range = Math.Max(1e-9, _s.Maximum - _s.Minimum);
            if (Math.Abs(_target - shown) / range * Math.Max(1, _s.ActualWidth) < 0.25)
            {
                shown = _target;
                Stop();
            }
            SetShown(_s, shown);
        }

        private void Stop()
        {
            if (!_running) return;
            _running = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        private void OnGone(object sender, RoutedEventArgs e) => Stop();

        public void Dispose()
        {
            Stop();
            _s.ValueChanged -= OnValue;
            _s.Unloaded -= OnGone;
        }
    }
}
