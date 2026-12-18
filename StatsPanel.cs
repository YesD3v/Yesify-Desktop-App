// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Stats for nerds: a small panel of numbers about the playing song, in a corner of the window. It can be
/// dragged out of the way. While it isn't showing it does nothing at all.
/// </summary>
public sealed class StatsPanel : Border
{
    private readonly Grid _rows = new();
    private readonly List<(TextBlock Name, TextBlock Value)> _lines = [];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly TranslateTransform _place = new();
    private readonly Stopwatch _clock = new();
    private int _frames;
    private Point _grip;

    public StatsPanel()
    {
        Width = 430;
        Padding = new Thickness(16, 12, 14, 14);
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Cursor = Cursors.SizeAll;
        RenderTransform = _place;
        SetResourceReference(BackgroundProperty, "SheetBrush");
        SetResourceReference(BorderBrushProperty, "ButtonBorderBrush");

        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 82 });
        _rows.ColumnDefinitions.Add(new ColumnDefinition());
        var head = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        head.Children.Add(new TextBlock { Text = L.T("Stats for nerds"), FontSize = 13.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        var close = new Button { Content = "", FontSize = 9, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, -2, -4, -2), Cursor = Cursors.Hand };
        close.SetResourceReference(StyleProperty, "IconButton");
        close.Click += (_, _) => { if (DataContext is MainViewModel vm) vm.ShowStats = false; };
        head.Children.Add(close);
        Child = new StackPanel { Children = { head, _rows } };

        _timer.Tick += (_, _) => Read();
        IsVisibleChanged += (_, e) =>
        {
            CompositionTarget.Rendering -= OnFrame;
            _timer.Stop();
            if (e.NewValue is not true) return;
            _frames = 0;
            _clock.Restart();
            CompositionTarget.Rendering += OnFrame;
            _timer.Start();
            Read();
        };
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e) => _frames++;

    private void Read()
    {
        if (DataContext is not MainViewModel vm) return;
        var fps = _clock.Elapsed.TotalSeconds > 0.2 ? _frames / _clock.Elapsed.TotalSeconds : 0;
        _frames = 0;
        _clock.Restart();
        var stats = vm.Stats().Append((L.T("Drawing"), fps > 0 ? L.F($"{fps:0} frames a second") : "…")).ToList();
        while (_lines.Count < stats.Count) AddLine();
        for (var i = 0; i < _lines.Count; i++)
        {
            var (name, value) = _lines[i];
            var on = i < stats.Count;
            name.Visibility = value.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) continue;
            if (name.Text != stats[i].Item1) name.Text = stats[i].Item1;
            if (value.Text != stats[i].Item2) value.Text = stats[i].Item2;
        }
    }

    private void AddLine()
    {
        _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        TextBlock Cell(int column)
        {
            var t = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, LineHeight = 19, TextWrapping = column == 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, Margin = new Thickness(0, 0, column == 0 ? 12 : 0, 0) };
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            if (column == 0) t.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
            Grid.SetRow(t, _rows.RowDefinitions.Count - 1);
            Grid.SetColumn(t, column);
            _rows.Children.Add(t);
            return t;
        }
        _lines.Add((Cell(0), Cell(1)));
    }

    // Dragged by any part of it.

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Parent is not UIElement parent) return;
        _grip = e.GetPosition(parent) - new Vector(_place.X, _place.Y);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured || Parent is not FrameworkElement parent) return;
        var to = e.GetPosition(parent) - _grip;
        // It stays inside the window.
        var home = TranslatePoint(default, parent) - new Vector(_place.X, _place.Y);
        _place.X = Math.Clamp(to.X, -home.X, Math.Max(-home.X, parent.ActualWidth - ActualWidth - home.X));
        _place.Y = Math.Clamp(to.Y, -home.Y, Math.Max(-home.Y, parent.ActualHeight - ActualHeight - home.Y));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }
}
