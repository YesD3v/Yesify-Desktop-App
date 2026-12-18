// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows.Input;

namespace Yesify.Services;

/// <summary>Something a shortcut can do, and the keys it comes with ("" for none).</summary>
public sealed record ShortcutAction(string Id, string Name, string Glyph, string Keys, bool IsPlaying = false);

/// <summary>A shortcut as you set it: its keys ("" for none), and whether it works while another app (or a game) is in front.</summary>
public sealed class ShortcutSetting
{
    public string Keys { get; set; } = "";
    public bool Everywhere { get; set; }
}

public static class Shortcuts
{
    public static readonly ShortcutAction[] All =
    [
        new("play", "Play or pause", "", "Space", true),
        new("next", "Next song", "", "Ctrl+Right", true),
        new("previous", "Previous song", "", "Ctrl+Left", true),
        new("forward", "10 seconds forward", "", "Ctrl+Shift+Right", true),
        new("back", "10 seconds back", "", "Ctrl+Shift+Left", true),
        new("louder", "Louder", "", "Ctrl+Up", true),
        new("quieter", "Quieter", "", "Ctrl+Down", true),
        new("mute", "Mute", "", "Ctrl+M", true),
        new("like", "Like this song", "", "Ctrl+L", true),
        new("shuffle", "Shuffle", "", "Ctrl+S", true),
        new("repeat", "Repeat", "", "Ctrl+R", true),
        new("search", "Search", "", "Ctrl+K"),
        new("lyrics", "Lyrics", "", "Ctrl+Shift+L"),
        new("queue", "Queue", "", "Ctrl+Shift+Q"),
        new("cinema", "Cinema", "", "Ctrl+Shift+C"),
        new("fullscreen", "Full screen, in cinema", "", "F11"),
        new("mini", "Miniplayer", "", "Ctrl+Shift+M"),
        new("settings", "Settings", "", "Ctrl+OemComma"),
        new("show", "Show or hide Yesify", "", ""),
        new("offline", "Offline mode", "", ""),
        new("sooner", "Lyrics a bit sooner", "", ""),
        new("later", "Lyrics a bit later", "", ""),
        new("stats", "Stats for nerds", "", "Ctrl+Shift+S"),
    ];
}

/// <summary>Keys pressed together.</summary>
public readonly record struct Chord(ModifierKeys Modifiers, Key Key)
{
    public static Chord? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var mods = ModifierKeys.None;
        var key = Key.None;
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries))
            switch (part)
            {
                case "Ctrl": mods |= ModifierKeys.Control; break;
                case "Shift": mods |= ModifierKeys.Shift; break;
                case "Alt": mods |= ModifierKeys.Alt; break;
                case "Win": mods |= ModifierKeys.Windows; break;
                default:
                    if (!Enum.TryParse(part, out key)) return null;
                    break;
            }
        return key == Key.None ? null : new Chord(mods, key);
    }

    private IEnumerable<string> Parts(string key)
    {
        if (Modifiers.HasFlag(ModifierKeys.Control)) yield return "Ctrl";
        if (Modifiers.HasFlag(ModifierKeys.Alt)) yield return "Alt";
        if (Modifiers.HasFlag(ModifierKeys.Shift)) yield return "Shift";
        if (Modifiers.HasFlag(ModifierKeys.Windows)) yield return "Win";
        yield return key;
    }

    /// <summary>As it's saved.</summary>
    public override string ToString() => string.Join('+', Parts(Key.ToString()));

    /// <summary>As it's shown.</summary>
    public string Text => string.Join(" + ", Parts(NameOf(Key)).Select(k => L.T(k, "key")));

    private static string NameOf(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (key - Key.NumPad0),
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe or Key.OemBackslash => "\\",
        Key.OemTilde => "`",
        Key.Return => "Enter",
        Key.Back => "Backspace",
        Key.Prior => "Page Up",
        Key.Next => "Page Down",
        Key.Capital => "Caps Lock",
        Key.Add => "Num +",
        Key.Subtract => "Num -",
        Key.Multiply => "Num *",
        Key.Divide => "Num /",
        Key.Decimal => "Num .",
        Key.MediaPlayPause => "Play key",
        Key.MediaNextTrack => "Next key",
        Key.MediaPreviousTrack => "Previous key",
        _ => key.ToString(),
    };

    public static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None or Key.DeadCharProcessed;

    /// <summary>
    /// Whether these keys can be taken from every other app: a letter by itself can't, or nobody could type it
    /// any more.
    /// </summary>
    public bool FitsEverywhere => (Modifiers & ~ModifierKeys.Shift) != 0
                                  || Key is >= Key.F1 and <= Key.F24 or >= Key.NumPad0 and <= Key.Divide or Key.Pause or Key.Scroll or Key.Insert
                                      or >= Key.BrowserBack and <= Key.LaunchApplication2;

    /// <summary>Whether these keys mean something in a text box, where they're left alone.</summary>
    public bool IsForTyping => (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && Key is not (>= Key.F1 and <= Key.F24)
                               || Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.Back or Key.Delete or Key.Space or Key.Enter
                                   or Key.A or Key.C or Key.V or Key.X or Key.Y or Key.Z;
}
