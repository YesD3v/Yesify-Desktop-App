// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// The sign at the left of a notification. While a job runs it's a circle: turning, or filling up when it's
/// known how far along it is. When the job is done the circle closes and its line runs on into a check mark.
/// </summary>
public sealed class TaskMark : FrameworkElement
{
    private static DependencyProperty Animated(string name, double start) => DependencyProperty.Register(
        name, typeof(double), typeof(TaskMark), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty TurnProperty = Animated("Turn", 0);   // where the line starts, in turns
    private static readonly DependencyProperty LengthProperty = Animated("Length", 0.28); // how much of the circle is drawn
    private static readonly DependencyProperty WriteProperty = Animated("Write", 0); // 0 the circle, 1 the check mark
    private static readonly DependencyProperty SignProperty = Animated("Sign", 0);   // the ! or i coming in

    private NoticeKind _kind = NoticeKind.Busy;
    private bool _turning;

    private const double Thick = 2.2;
    private static readonly Pen Line = MakePen(1), Faint = MakePen(0.22);

    private static Pen MakePen(double opacity)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), 255, 255, 255)), Thick)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    public TaskMark()
    {
        Width = Height = 18;
        IsHitTestVisible = false;
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopTurning(); else if (_kind == NoticeKind.Busy && _progress == null) StartTurning(); };
    }

    private double? _progress;

    private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseInOut };

    /// <summary>Shows this state; <paramref name="same"/> when it's the job that was already showing.</summary>
    public void Show(NoticeKind kind, double? progress, bool same)
    {
        var was = _kind;
        _kind = kind;
        _progress = progress;
        if (kind == NoticeKind.Busy)
        {
            Set(WriteProperty, 0);
            Set(SignProperty, 0);
            if (progress is { } p)
            {
                // From wherever the line is to the top, filling up from there.
                if (_turning)
                {
                    StopTurning();
                    var from = (double)GetValue(TurnProperty) % 1;
                    BeginAnimation(TurnProperty, new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(400)) { EasingFunction = Ease });
                }
                else if (!same) Set(TurnProperty, 0);
                BeginAnimation(LengthProperty, new DoubleAnimation(Math.Clamp(p, 0.03, 1), TimeSpan.FromMilliseconds(300)));
            }
            else
            {
                BeginAnimation(LengthProperty, new DoubleAnimation(0.28, TimeSpan.FromMilliseconds(same ? 250 : 0)));
                StartTurning();
            }
            return;
        }

        var circling = same && was == NoticeKind.Busy;
        var turn = (double)GetValue(TurnProperty) % 1;
        StopTurning();
        if (kind == NoticeKind.Done)
        {
            Set(SignProperty, 0);
            // The line ends at the left of the circle, where the check mark begins.
            if (!circling)
            {
                Set(WriteProperty, 0);
                Set(LengthProperty, 0);
                turn = 0.75;
            }
            BeginAnimation(TurnProperty, new DoubleAnimation(turn, turn > 0.75 ? 1.75 : 0.75, TimeSpan.FromMilliseconds(circling ? 360 : 0)) { EasingFunction = Ease });
            BeginAnimation(LengthProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(360)) { EasingFunction = Ease });
            BeginAnimation(WriteProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(440)) { BeginTime = TimeSpan.FromMilliseconds(330), EasingFunction = Ease });
            return;
        }
        Set(TurnProperty, 0);
        Set(WriteProperty, 0);
        BeginAnimation(LengthProperty, new DoubleAnimation(circling ? (double)GetValue(LengthProperty) : 0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = Ease });
        BeginAnimation(SignProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(140), EasingFunction = Ease });
    }

    private void Set(DependencyProperty p, double value)
    {
        BeginAnimation(p, null);
        SetValue(p, value);
    }

    private void StartTurning()
    {
        if (_turning || !IsVisible) return;
        _turning = true;
        var from = (double)GetValue(TurnProperty) % 1;
        BeginAnimation(TurnProperty, new DoubleAnimation(from, from + 1, TimeSpan.FromSeconds(0.95)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void StopTurning()
    {
        if (!_turning) return;
        _turning = false;
        Set(TurnProperty, (double)GetValue(TurnProperty) % 1);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, r = Math.Min(w, ActualHeight) / 2 - Thick / 2;
        var c = new Point(w / 2, ActualHeight / 2);
        double turn = (double)GetValue(TurnProperty), length = (double)GetValue(LengthProperty), write = (double)GetValue(WriteProperty);

        if (_kind == NoticeKind.Busy || write < 1 && _kind == NoticeKind.Done)
        {
            dc.PushOpacity(1 - write);
            dc.DrawEllipse(null, Faint, c, r, r);
            dc.Pop();
        }
        // The circle is used up from its start as the check mark is written from its end.
        if (write < 0.999) Arc(dc, c, r, turn + length * write, turn + length);
        if (write > 0.001) Check(dc, w, write);

        var sign = (double)GetValue(SignProperty);
        if (sign <= 0.01) return;
        // "!" for errors; upside down it's the "i" of information.
        var up = _kind == NoticeKind.Error ? 1 : -1;
        dc.PushOpacity(sign);
        dc.DrawLine(Line, new Point(c.X, c.Y - 3.6 * up), new Point(c.X, c.Y - 3.6 * up + 4.2 * up * sign));
        dc.DrawEllipse(Brushes.White, null, new Point(c.X, c.Y + 3.9 * up), 1.25, 1.25);
        dc.Pop();
    }

    /// <summary>Part of the circle, in turns clockwise from the top.</summary>
    private static void Arc(DrawingContext dc, Point c, double r, double from, double to)
    {
        if (to - from < 0.004) return;
        if (to - from > 0.998)
        {
            dc.DrawEllipse(null, Line, c, r, r);
            return;
        }
        Point At(double t) => new(c.X + r * Math.Sin(t * 2 * Math.PI), c.Y - r * Math.Cos(t * 2 * Math.PI));
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(At(from), false, false);
            s.ArcTo(At(to), new Size(r, r), 0, to - from > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, Line, g);
    }

    private static void Check(DrawingContext dc, double size, double part)
    {
        var k = size / 18;
        Point a = new(2.6 * k, 9.6 * k), b = new(7 * k, 14 * k), d = new(15.6 * k, 4.6 * k);
        double first = (b - a).Length, second = (d - b).Length, reach = part * (first + second);
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(a, false, false);
            s.LineTo(reach < first ? a + (b - a) * (reach / first) : b, true, true);
            if (reach > first) s.LineTo(b + (d - b) * ((reach - first) / second), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, Line, g);
    }
}
