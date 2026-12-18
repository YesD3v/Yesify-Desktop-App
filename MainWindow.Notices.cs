// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// The notification pill, top middle. It swipes down with a turning circle while a job runs; when the job is
/// done the circle becomes a check mark and the pill swipes back up. Errors are red and open the log when
/// clicked. Its color follows the background: the cover's, or the theme's.
/// </summary>
public partial class MainWindow
{
    private readonly SolidColorBrush _noticeBack = new(Color.FromRgb(0x24, 0x24, 0x2B));
    private Notice? _notice;
    private bool _noticeUp;
    private int _noticeMove;

    private static readonly Color ErrorRed = Color.FromRgb(0xD4, 0x2F, 0x37);

    private void InitNotices()
    {
        NoticePill.Background = _noticeBack;
        NoticePill.Visibility = Visibility.Collapsed;
        if (Vm.CurrentNotice != null) Loaded += (_, _) => ShowNotice();
    }

    /// <summary>The pill's color: the background's own, deep enough for white text.</summary>
    private Color NoticeColor()
    {
        if (_notice?.Kind == NoticeKind.Error) return ErrorRed;
        if (Theme.IsHalftone) return Theme.Mix(Theme.DarkAccent, Colors.Black, 0.74);
        var from = Vm.BackdropMode == "color" ? Vm.BackdropColorA : _coverTint.A;
        var (h, s, l) = Services.CoverColors.ToHsl(from);
        return Services.CoverColors.FromHsl(h, s * 0.8, Math.Clamp(l * 0.8, 0.13, 0.27));
    }

    /// <summary>The song or theme changed while a pill shows: it changes along.</summary>
    private void RecolorNotice()
    {
        RecolorSticky();
        if (_notice != null) _noticeBack.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(NoticeColor(), TimeSpan.FromMilliseconds(400)));
    }

    private void ShowNotice()
    {
        var next = Vm.CurrentNotice;
        var last = _notice;
        _notice = next;
        if (next == null)
        {
            SwipeNoticeUp();
            return;
        }

        var same = last != null && last.Id == next.Id && _noticeUp;
        NoticePill.Cursor = next.Click != null ? Cursors.Hand : Cursors.Arrow;
        NoticePill.ToolTip = next.Tip;
        NoticeMark.Show(next.Kind, next.Progress, same);
        _noticeBack.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(NoticeColor(), TimeSpan.FromMilliseconds(_noticeUp ? 280 : 0)));

        if (!_noticeUp)
        {
            NoticeText.Text = next.Text;
            NoticeTextOld.Text = "";
            NoticePill.BeginAnimation(WidthProperty, null);
            NoticePill.Width = double.NaN;
            SwipeNoticeDown();
            return;
        }
        if (next.Text == last?.Text) return;

        // Another text: the two cross over and the pill grows or shrinks to fit. Numbers ticking up in the same
        // job ("12 of 80") just change.
        var ticking = same && next.Kind == NoticeKind.Busy && last!.Kind == NoticeKind.Busy && next.Progress != null && last.Progress != null;
        var from = NoticePill.ActualWidth;
        if (!ticking)
        {
            var ease = Motion.Ease;
            NoticeTextOld.Text = NoticeText.Text;
            NoticeTextOld.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140)));
            NoticeText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { BeginTime = TimeSpan.FromMilliseconds(70), EasingFunction = ease });
            ((TranslateTransform)NoticeText.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(50), EasingFunction = ease });
        }
        NoticeText.Text = next.Text;
        NoticePill.BeginAnimation(WidthProperty, null);
        NoticePill.Width = double.NaN;
        NoticePill.Measure(new Size(NoticePill.MaxWidth, 60));
        var to = NoticePill.DesiredSize.Width - NoticePill.Margin.Left - NoticePill.Margin.Right;
        if (from < 1 || Math.Abs(to - from) < 1) return;
        var fit = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ticking ? 120 : 260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
        NoticePill.BeginAnimation(WidthProperty, fit);
    }

    private void SwipeNoticeDown()
    {
        _noticeUp = true;
        _noticeMove++;
        NoticePill.Visibility = Visibility.Visible;
        NoticePill.IsHitTestVisible = true;
        NoticeText.BeginAnimation(OpacityProperty, null);
        NoticeText.Opacity = 1;
        var slide = (TranslateTransform)NoticePill.RenderTransform;
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(slide.Y < -1 ? slide.Y : -64, 0, TimeSpan.FromMilliseconds(460)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });
        NoticePill.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
    }

    private void SwipeNoticeUp()
    {
        if (!_noticeUp) return;
        _noticeUp = false;
        NoticePill.IsHitTestVisible = false;
        var move = ++_noticeMove;
        var up = new DoubleAnimation(-64, TimeSpan.FromMilliseconds(340)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        up.Completed += (_, _) => { if (move == _noticeMove) NoticePill.Visibility = Visibility.Collapsed; };
        ((TranslateTransform)NoticePill.RenderTransform).BeginAnimation(TranslateTransform.YProperty, up);
        NoticePill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { BeginTime = TimeSpan.FromMilliseconds(150) });
    }

    private void Notice_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm.ClickNoticeCommand.Execute(null);
    }
}
