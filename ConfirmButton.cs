// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Yesify;

/// <summary>
/// A button for something that can't be undone: the first click turns it red and asks, the second one does it.
/// It changes its mind when the pointer leaves, or after a few seconds.
/// </summary>
public sealed class ConfirmButton : Button
{
    /// <summary>What it asks.</summary>
    public static readonly DependencyProperty SureProperty = DependencyProperty.Register(nameof(Sure), typeof(string), typeof(ConfirmButton), new PropertyMetadata("Sure?"));

    /// <summary>Whether it asks at all (a button that does several things only asks for one of them).</summary>
    public static readonly DependencyProperty AsksProperty = DependencyProperty.Register(nameof(Asks), typeof(bool), typeof(ConfirmButton), new PropertyMetadata(true));

    public string Sure { get => (string)GetValue(SureProperty); set => SetValue(SureProperty, value); }
    public bool Asks { get => (bool)GetValue(AsksProperty); set => SetValue(AsksProperty, value); }

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(4);
    private DispatcherTimer? _timer;
    private Style? _style;
    private object? _content;
    private bool _asking;

    protected override void OnClick()
    {
        if (!Asks || _asking)
        {
            Settle();
            base.OnClick();
            return;
        }
        Ask();
    }

    internal bool IsAsking => _asking;

    private void Ask()
    {
        _asking = true;
        (_style, _content) = (Style, Content);
        var from = ActualWidth;
        Height = ActualHeight;
        Style = (Style)FindResource("SureButton");
        Content = L.T(Sure);
        Grow(from);
        _timer ??= new DispatcherTimer(Patience, DispatcherPriority.Background, (_, _) => Settle(), Dispatcher);
        _timer.Stop();
        _timer.Start();
    }

    private void Settle()
    {
        if (!_asking) return;
        _asking = false;
        _timer?.Stop();
        var from = ActualWidth;
        Content = _content;
        Style = _style;
        ClearValue(HeightProperty);
        Grow(from);
    }

    /// <summary>From the width it had to the width it needs now.</summary>
    private void Grow(double from)
    {
        BeginAnimation(WidthProperty, null);
        if (!IsVisible) return;
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var to = DesiredSize.Width - Margin.Left - Margin.Right;
        if (Math.Abs(to - from) < 1) return;
        var grow = Motion.Between(from, to, 240);
        grow.FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop;
        BeginAnimation(WidthProperty, grow);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Settle();
    }

    /// <summary>The same for a menu: the entry asks in place, and the menu stays open for the answer.</summary>
    public static MenuItem Entry(string header, string sure, Action act)
    {
        var item = new MenuItem { Header = header, StaysOpenOnClick = true };
        var asked = false;
        item.Click += (_, _) =>
        {
            if (asked)
            {
                (item.Parent as ContextMenu)?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
                act();
                return;
            }
            asked = true;
            item.Header = sure;
            item.Foreground = new SolidColorBrush(Theme.IsLight ? Color.FromRgb(0xC5, 0x22, 0x1F) : Color.FromRgb(0xFF, 0x7B, 0x7B));
        };
        item.MouseLeave += (_, _) =>
        {
            asked = false;
            item.Header = header;
            item.ClearValue(ForegroundProperty);
        };
        return item;
    }
}
