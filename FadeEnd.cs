// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Yesify;

/// <summary>
/// Round a line of text that may not fit: instead of ending in "…" it fades out at the edge, and resting the
/// pointer on it slides the rest into view. Text that fits is left alone.
/// </summary>
public sealed class FadeEnd : Decorator
{
    private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
        "Offset", typeof(double), typeof(FadeEnd), new PropertyMetadata(0.0, (d, _) => ((FadeEnd)d).Moved()));

    private const double Edge = 22;       // px the text fades over
    private const double PerSecond = 42;  // px, sliding
    private double _natural;
    private readonly TranslateTransform _shift = new();

    private double Extra => Math.Max(0, _natural - RenderSize.Width);

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child == null) return default;
        Child.Measure(new Size(double.PositiveInfinity, constraint.Height));
        _natural = Child.DesiredSize.Width;
        return new Size(Math.Min(_natural, constraint.Width), Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Child == null) return arrangeSize;
        if (Child.RenderTransform != _shift) Child.RenderTransform = _shift;
        Child.Arrange(new Rect(0, 0, Math.Max(_natural, arrangeSize.Width), arrangeSize.Height));
        return arrangeSize;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Rest();
    }

    // The text itself may change without the size changing (both too long).
    protected override void OnChildDesiredSizeChanged(UIElement child)
    {
        base.OnChildDesiredSizeChanged(child);
        Dispatcher.BeginInvoke(Rest, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Rest()
    {
        BeginAnimation(OffsetProperty, null);
        Moved();
    }

    private void Moved()
    {
        double width = RenderSize.Width, offset = (double)GetValue(OffsetProperty), extra = Extra;
        _shift.X = -offset;
        var fades = extra > 1 && width > Edge * 2;
        ClipToBounds = extra > 1;
        if (!fades)
        {
            OpacityMask = null;
            return;
        }
        // Faded on the side there's more on, and not at an end that's reached.
        byte Alpha(double beyond) => (byte)(255 * (1 - Math.Clamp(beyond / Edge, 0, 1)));
        var mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(width, 0),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(Alpha(offset), 0, 0, 0), 0), new GradientStop(Colors.Black, Edge / width),
                new GradientStop(Colors.Black, 1 - Edge / width), new GradientStop(Color.FromArgb(Alpha(extra - offset), 0, 0, 0), 1),
            ],
        };
        mask.Freeze();
        OpacityMask = mask;
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        SlideOn();
    }

    internal void SlideOn()
    {
        var extra = Extra;
        if (extra <= 1) return;
        // After a moment's rest, at reading speed; it waits at the end until the pointer leaves.
        BeginAnimation(OffsetProperty, new DoubleAnimation(extra, TimeSpan.FromSeconds(Math.Max(0.6, extra / PerSecond)))
        {
            BeginTime = TimeSpan.FromMilliseconds(380), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if ((double)GetValue(OffsetProperty) > 0) BeginAnimation(OffsetProperty, Motion.To(0, 420));
        else BeginAnimation(OffsetProperty, null);
    }
}
