// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;

namespace Yesify;

/// <summary>
/// The icon in front of a button's words (the pill buttons' template draws it). While what the button does is
/// under way (<see cref="Icon.BusyProperty"/>), a turning line takes its place, so nothing moves.
/// </summary>
public static class ButtonIcon
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(ButtonIcon), new PropertyMetadata(null));

    public static string? GetGlyph(DependencyObject d) => (string?)d.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject d, string? value) => d.SetValue(GlyphProperty, value);
}
