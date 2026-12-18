// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Yesify.Services;

namespace Yesify;

/// <summary>
/// Dynamic Color (Settings, Covers): mix covers and genre cards in the background's color. They're drawn in
/// grey, and the graphics card colors them where they're shown, so a new song changes them all together, in
/// step with the background, without drawing a single one again. Every cover shares this one effect.
/// </summary>
public sealed class DynamicTint : ShaderEffect
{
    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(DynamicTint), 0);
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(Color), typeof(DynamicTint), new UIPropertyMetadata(Colors.Gray, PixelShaderConstantCallback(0)));

    public Color Color { get => (Color)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

    private static DynamicTint? _shared;
    private static Color _color = Colors.Gray;

    private DynamicTint()
    {
        PixelShader = new PixelShader { UriSource = new Uri("pack://application:,,,/Yesify;component/Shaders/DynamicTint.ps") };
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(ColorProperty);
    }

    /// <summary>Colors an element if the cover it shows follows the background, and stops when it doesn't.</summary>
    public static void Follow(DependencyObject d, string? url)
    {
        if (d is not UIElement el) return;
        if (url == null || !MixCovers.IsDynamic(url))
        {
            if (el.Effect is DynamicTint) el.Effect = null;
            return;
        }
        el.Effect = _shared ??= new DynamicTint { Color = _color };
    }

    /// <summary>The background has a new color.</summary>
    public static void Set(Color background, Duration duration)
    {
        // The color at its purest; its lighter and darker shades are made from it. A grey stays grey, and
        // Halftone's softer background gets softer covers.
        var (h, s, _) = CoverColors.ToHsl(background);
        _color = CoverColors.FromHsl(h, s < 0.12 ? s * 0.5 : Math.Clamp(s, 0.42, Theme.IsHalftone ? 0.56 : 0.8), 0.5);
        _shared?.BeginAnimation(ColorProperty, new ColorAnimation(_color, duration));
    }
}
