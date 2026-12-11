// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Yesify;

/// <summary>
/// A heading in two tones: <c>local:TwoTone.Text</c> on a TextBlock writes the text with its last word (the
/// last two of a longer heading) in the accent color. In liquid glass the accent is white, so it's all white.
/// </summary>
public static class TwoTone
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TwoTone), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        block.Inlines.Clear();
        var words = ((string?)e.NewValue ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;
        var accent = words.Length >= 4 ? 2 : words.Length >= 2 ? 1 : 0;
        block.Inlines.Add(new Run(string.Join(' ', words[..^accent]) + (accent > 0 ? " " : "")));
        if (accent == 0) return;
        var tail = new Run(string.Join(' ', words[^accent..]));
        tail.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        block.Inlines.Add(tail);
    }
}
