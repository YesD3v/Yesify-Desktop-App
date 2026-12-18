// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Yesify;

/// <summary>One thing that takes up space on this PC. <see cref="Shade"/>: how strongly it's drawn in the accent color.</summary>
public sealed record StoragePart(string Name, string Size, long Bytes, double Shade);

/// <summary>Settings, Storage: everything Yesify keeps, as one bar divided by size. It fills in when it's first seen.</summary>
public sealed class StorageBar : FrameworkElement
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IReadOnlyList<StoragePart>), typeof(StorageBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((StorageBar)d).Fill()));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(StorageBar),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(StorageBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<StoragePart>? Parts { get => (IReadOnlyList<StoragePart>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    private static readonly Brush OnDark = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), OnLight = new SolidColorBrush(Color.FromArgb(0x17, 0, 0, 0));
    private Brush Rail => Theme.IsLightAt(this) ? OnLight : OnDark;
    private const double Gap = 3, Least = 5;

    public StorageBar()
    {
        Height = 12;
        IsVisibleChanged += (_, _) => Fill();
    }

    private void Fill()
    {
        if (IsVisible) BeginAnimation(ShownProperty, Motion.Between(0, 1, 620));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        var parts = Parts?.Where(p => p.Bytes > 0).ToList() ?? [];
        var total = parts.Sum(p => (double)p.Bytes);
        var whole = new RectangleGeometry(new Rect(0, 0, w, h), h / 2, h / 2);
        if (total <= 0 || w <= 0)
        {
            dc.DrawGeometry(Rail, null, whole);
            return;
        }
        dc.PushClip(whole);
        dc.DrawRectangle(Rail, null, new Rect(0, 0, w, h));
        // Every part can be seen, however small; the big ones make room for it.
        var room = w - Gap * (parts.Count - 1);
        var sizes = parts.Select(p => Math.Max(Least, room * p.Bytes / total)).ToList();
        var fit = room / sizes.Sum();
        var shown = (double)GetValue(ShownProperty);
        double x = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            var size = sizes[i] * fit * shown;
            dc.PushOpacity(parts[i].Shade);
            dc.DrawRectangle(Accent, null, new Rect(x, 0, size, h));
            dc.Pop();
            x += size + Gap * shown;
        }
        dc.Pop();
    }
}
