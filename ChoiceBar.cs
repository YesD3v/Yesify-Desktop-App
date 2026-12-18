// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Yesify;

/// <summary>
/// A few choices, one picked: side by side in a track, or (<see cref="Chips"/>) as loose chips that wrap. The
/// highlight slides to whatever is picked. <see cref="Options"/> reads "value=Label|value=Label", in English.
/// </summary>
public sealed class ChoiceBar : Border
{
    private static DependencyProperty Add<T>(string name, T start, PropertyChangedCallback? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(ChoiceBar), new PropertyMetadata(start, changed));

    public static readonly DependencyProperty OptionsProperty = Add(nameof(Options), "", (d, _) => ((ChoiceBar)d).Build());
    public static readonly DependencyProperty SelectedProperty = Add<string?>(nameof(Selected), null, (d, _) => ((ChoiceBar)d).Mark());
    public static readonly DependencyProperty CommandProperty = Add<ICommand?>(nameof(Command), null, (d, _) => ((ChoiceBar)d).Build());
    public static readonly DependencyProperty ChipsProperty = Add(nameof(Chips), false, (d, _) => ((ChoiceBar)d).Build());

    public string Options { get => (string)GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
    public string? Selected { get => (string?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
    /// <summary>Run with the picked value.</summary>
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public bool Chips { get => (bool)GetValue(ChipsProperty); set => SetValue(ChipsProperty, value); }

    private readonly List<(string Value, Button Button)> _buttons = [];

    private void Build()
    {
        _buttons.Clear();
        Panel row = Chips ? new WrapPanel() : new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var option in Options.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = option.IndexOf('=');
            var (value, label) = at < 0 ? (option, option) : (option[..at], option[(at + 1)..]);
            var button = new Button { Content = L.T(label, "choice"), Command = Command, CommandParameter = value };
            button.SetResourceReference(StyleProperty, Chips ? "ChipButton" : "SegmentButton");
            if (Chips)
            {
                button.SetResourceReference(BackgroundProperty, "ButtonBrush"); // (they're on a card, where glass can't be seen)
                button.Height = 30;
                button.Padding = new Thickness(13, 0, 13, 0);
                button.FontSize = 12.5;
                button.Margin = new Thickness(0, 0, 6, 6);
            }
            _buttons.Add((value, button));
            row.Children.Add(button);
        }
        var slide = new HoverSlide { Child = row };
        slide.SetResourceReference(HoverSlide.MarkFillProperty, Chips ? "AccentHoverBrush" : "AccentBrush");
        if (!Chips) SetResourceReference(StyleProperty, "Segments");
        Child = slide;
        Mark();
    }

    private void Mark()
    {
        foreach (var (value, button) in _buttons) button.Tag = value == Selected;
    }
}
