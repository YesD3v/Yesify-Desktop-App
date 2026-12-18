// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Media;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Yesify's two looks (Settings, Appearance), each dark or light:
/// <list type="bullet">
/// <item><b>Liquid glass</b>: translucent panels over the blurred artwork background, drawn by the GPU.</item>
/// <item><b>Halftone</b>: near-black (or paper white) panels, one accent color (from the playing cover, or picked),
/// a wash of the cover in that color behind the page, and the cover as moving dots on Home.</item>
/// </list>
/// Cinema, the sleep screen and the miniplayer sit on the cover's own colors and stay dark in either: they carry
/// <see cref="Dark"/>, the dark palette, with them (<see cref="KeepDark"/>).
/// </summary>
public static class Theme
{
    /// <summary>The look on screen right now.</summary>
    public static bool IsHalftone { get; private set; }
    public static bool IsLight { get; private set; }

    /// <summary>The accent color on screen right now (in liquid glass white, or nearly black on light).</summary>
    public static Color Accent { get; private set; } = Colors.White;

    /// <summary>The same for what stays dark in the light theme.</summary>
    public static Color DarkAccent { get; private set; } = Colors.White;

    /// <summary>Raised when the look or its accent color changed.</summary>
    public static event Action? Changed;

    /// <summary>The dark palette of the look in use.</summary>
    public static ResourceDictionary Dark { get; } = [];

    /// <summary>Inherited: this part of the window is dark whatever the theme (for what draws itself in code).</summary>
    public static readonly DependencyProperty OnDarkProperty = DependencyProperty.RegisterAttached("OnDark", typeof(bool), typeof(Theme),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetOnDark(DependencyObject d) => (bool)d.GetValue(OnDarkProperty);
    public static void SetOnDark(DependencyObject d, bool value) => d.SetValue(OnDarkProperty, value);

    public static void KeepDark(FrameworkElement el)
    {
        el.Resources.MergedDictionaries.Add(Dark);
        SetOnDark(el, true);
    }

    /// <summary>Whether something is drawn on a light ground.</summary>
    public static bool IsLightAt(DependencyObject d) => IsLight && !GetOnDark(d);

    // ---------------------------------------------------------------- putting one on

    private static bool _applied;

    /// <param name="accent">Halftone's color, on dark; and <paramref name="ink"/> is the one on light.</param>
    public static void Apply(ResourceDictionary resources, bool halftone, bool light, Color accent, Color ink)
    {
        if (!halftone) (accent, ink) = (Colors.White, Color.FromRgb(0x17, 0x17, 0x1B));
        var now = light ? ink : accent;
        var restyle = !_applied || halftone != IsHalftone || light != IsLight;
        if (!restyle && now == Accent && accent == DarkAccent) return;
        _applied = true;
        (IsHalftone, IsLight, Accent, DarkAccent) = (halftone, light, now, accent);
        Frost.IsGlass = !halftone;
        if (restyle) // the parts that don't depend on the color
        {
            Paint(resources, halftone, light);
            Paint(Dark, halftone, false);
        }
        // Each of these makes every element using it redraw, so a song change only touches what it must.
        Tint(resources, halftone, light, now);
        Tint(Dark, halftone, false, accent);
        Changed?.Invoke();
    }

    private static void Tint(ResourceDictionary to, bool halftone, bool light, Color accent)
    {
        to["AccentBrush"] = Solid(accent);
        to["AccentHoverBrush"] = halftone ? Solid(Mix(accent, light ? Colors.Black : Colors.White, light ? 0.22 : 0.35)) : Solid(Color.FromArgb(light ? (byte)0xD6 : (byte)0xE6, accent.R, accent.G, accent.B));
        to["PlayButtonBrush"] = halftone || light ? Solid(accent) : Solid(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
        if (!halftone) return;
        to["SelectedBrush"] = Solid(Color.FromArgb(light ? (byte)0x26 : (byte)0x30, accent.R, accent.G, accent.B));
        to["LikedTileBrush"] = Frozen(light
            ? new LinearGradientBrush(Mix(accent, Colors.White, 0.3), Mix(accent, Colors.Black, 0.25), 45)
            : new LinearGradientBrush(Mix(accent, Colors.Black, 0.25), Mix(accent, Colors.Black, 0.8), 45));
    }

    // ---------------------------------------------------------------- colors from covers and themes

    /// <summary>A cover's main color as an accent: light enough to read on black, soft rather than neon.</summary>
    public static Color AccentFromCover(Color? main)
    {
        if (main is not { } c) return Color.FromRgb(0xEC, 0xEC, 0xE8); // a black and white cover
        var (h, s, _) = CoverColors.ToHsl(c);
        return CoverColors.FromHsl(h, Math.Clamp(s * 1.2, 0.45, 0.88), 0.81);
    }

    /// <summary>The same as ink: deep enough to read on white.</summary>
    public static Color InkFromCover(Color? main)
    {
        if (main is not { } c) return Color.FromRgb(0x2C, 0x2D, 0x2B);
        var (h, s, _) = CoverColors.ToHsl(c);
        // Yellows and greens look lighter than they are.
        return CoverColors.FromHsl(h, Math.Clamp(s * 1.15, 0.45, 0.8), h is > 40 and < 190 ? 0.29 : 0.4);
    }

    /// <summary>A picked color as an accent: as picked, unless it's too dark to read on black.</summary>
    public static Color AccentFromChoice(Color c)
    {
        var (h, s, l) = CoverColors.ToHsl(c);
        return l >= 0.62 ? c : CoverColors.FromHsl(h, s, 0.62);
    }

    /// <summary>The same as ink: as picked, unless it's too light to read on white.</summary>
    public static Color InkFromChoice(Color c)
    {
        var (h, s, l) = CoverColors.ToHsl(c);
        var deepest = h is > 40 and < 190 ? 0.3 : 0.42;
        return l <= deepest ? c : s < 0.12 ? Color.FromRgb(0x3A, 0x3B, 0x39) : CoverColors.FromHsl(h, Math.Clamp(s, 0.4, 0.82), deepest);
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    // ---------------------------------------------------------------- the palettes

    // Liquid glass is made of see-through white (or black, on light): slabs over a vivid cover, chips, and edges lit
    // from the top like a pane of glass. Its accent is white or nearly black. Halftone is flat: no glass edges, solid
    // pop-ups, and a frame (sidebar, title bar) a shade away from the page.
    private static readonly (string Key, string GlassDark, string GlassLight, string FlatDark, string FlatLight)[] Palette =
    [
        ("WindowBrush", "#FF0A0A0C", "#FFF1F1F4", "#FF0A0A0C", "#FFEDEEEA"),
        // words and icons
        ("TextBrush", "#FFF2F2F5", "#FF17171B", "#FFF2F2F5", "#FF171816"),
        ("SubtleTextBrush", "#B3FFFFFF", "#A6000000", "#9EFFFFFF", "#9E000000"),
        ("FaintTextBrush", "#80FFFFFF", "#78000000", "#70FFFFFF", "#75000000"),
        ("InactiveIconBrush", "#73FFFFFF", "#80000000", "#8CFFFFFF", "#80000000"),
        ("GhostTextBrush", "#1FFFFFFF", "#17000000", "#12FFFFFF", "#12000000"),
        ("WarnBrush", "#FFFFC46B", "#FF9C5B00", "#FFFFC46B", "#FF9C5B00"),
        ("ErrorTextBrush", "#FFFF9A8A", "#FFC5221F", "#FFFF9A8A", "#FFC5221F"),
        ("LogoBrush", "#40FFFFFF", "#33000000", "#24FFFFFF", "#24000000"),
        ("LogoForegroundBrush", "#FFFFFFFF", "#FF17171B", "#FFFFFFFF", "#FF17171B"),
        // on the accent
        ("OnAccentBrush", "#FF0A0A0C", "#FFFFFFFF", "#FF0A0A0C", "#FFFFFFFF"),
        ("PlayGlyphBrush", "#FF0A0A0E", "#FFFFFFFF", "#FF0A0B0A", "#FFFFFFFF"),
        ("PlayButtonBorderBrush", "#00FFFFFF", "#00FFFFFF", "#00FFFFFF", "#00FFFFFF"),
        ("SwitchKnobOnBrush", "#FF101016", "#FFFFFFFF", "#FF101016", "#FFFFFFFF"),
        // the page and what's round it
        ("PanelBrush", "#4D06070C", "#70FFFFFF", "#FF0D0E0D", "#FFF7F8F5"),
        ("MainPanelBrush", "#2606070C", "#57FFFFFF", "#FF0C0D0C", "#FFFBFBF9"),
        ("PlayerBarBrush", "#5906070C", "#80FFFFFF", "#FF0D0E0D", "#FFF7F8F5"),
        // what's on it
        ("RaisedBrush", "#17FFFFFF", "#14000000", "#17FFFFFF", "#12000000"),
        ("HoverBrush", "#29FFFFFF", "#1C000000", "#26FFFFFF", "#19000000"),
        ("SelectedBrush", "#38FFFFFF", "#24000000", "#30FFFFFF", "#24000000"), // (Halftone's follows its accent)
        ("ButtonBrush", "#1CFFFFFF", "#14000000", "#14FFFFFF", "#10000000"),   // a quiet button, and its edge
        ("ButtonBorderBrush", "#17FFFFFF", "#0F000000", "#12FFFFFF", "#0D000000"),
        ("GlassChipBrush", "#17FFFFFF", "#80FFFFFF", "#1AFFFFFF", "#10000000"),
        ("DividerBrush", "#1AFFFFFF", "#17000000", "#14FFFFFF", "#14000000"),
        ("RailBrush", "#5AFFFFFF", "#2E000000", "#5AFFFFFF", "#2B000000"),     // a slider's
        ("KnobBrush", "#FFFFFFFF", "#FF17171B", "#FFFFFFFF", "#FF171816"),     // its knob
        ("SwitchBrush", "#33FFFFFF", "#2E000000", "#33FFFFFF", "#2B000000"),   // a switch that's off, and its edge
        ("SwitchEdgeBrush", "#33FFFFFF", "#0A000000", "#33FFFFFF", "#0A000000"),
        ("SwitchEdgeHoverBrush", "#59FFFFFF", "#38000000", "#59FFFFFF", "#38000000"),
        ("ScrollThumbBrush", "#2EFFFFFF", "#33000000", "#2EFFFFFF", "#33000000"),
        ("ScrollThumbHoverBrush", "#59FFFFFF", "#61000000", "#59FFFFFF", "#61000000"),
        ("ScrollThumbBorderBrush", "#33FFFFFF", "#00000000", "#33FFFFFF", "#00000000"),
        // pop-ups: over the frost (or the floor), menus, tips, small things that float
        ("SettingsCardBrush", "#80141418", "#B0F7F7FA", "#FF131413", "#FFF4F5F2"),
        ("FloorBrush", "#FF131317", "#FFF6F6F9", "#FF131317", "#FFF4F5F2"),
        ("MenuBrush", "#8C16161C", "#B8F9F9FB", "#FF1A1B1A", "#FFFDFDFB"),
        ("SheetBrush", "#F21A1A20", "#F7FDFDFE", "#FF1C1D1C", "#FFFFFFFF"),
        ("SheetHoverBrush", "#FF34343D", "#FFE9E9EE", "#FF2C2D2C", "#FFEBECE8"),
        ("SheetBorderBrush", "#30FFFFFF", "#1F000000", "#24FFFFFF", "#1C000000"),
        ("ToastBrush", "#99101016", "#F2FFFFFF", "#FF1C1D1C", "#FFFFFFFF"),
        ("TooltipBrush", "#F21A1A20", "#F7FFFFFF", "#FF1C1D1C", "#FFFFFFFF"),
        ("TooltipBorderBrush", "#33FFFFFF", "#1F000000", "#00FFFFFF", "#1C000000"),
        ("OverlayBrush", "#73000000", "#33000000", "#73000000", "#2E000000"),
        ("IdleShadeBrush", "#8C000000", "#8C000000", "#00000000", "#00000000"),
        // Settings: its cards, the groups of pages on the left, and the open page
        ("CardBrush", "#17FFFFFF", "#8CFFFFFF", "#FF1C1D1C", "#FFFFFFFF"),
        ("GroupBrush", "#17FFFFFF", "#0E000000", "#0AFFFFFF", "#0B000000"),
        ("TabBrush", "#38FFFFFF", "#D9FFFFFF", "#21FFFFFF", "#FFFFFFFF"),
    ];

    private static void Paint(ResourceDictionary to, bool halftone, bool light)
    {
        foreach (var (key, glassDark, glassLight, flatDark, flatLight) in Palette)
            to[key] = Solid((Color)ColorConverter.ConvertFromString(halftone ? light ? flatLight : flatDark : light ? glassLight : glassDark));
        to["HaloColor"] = light ? Colors.White : Colors.Black; // round big words on a photo

        var none = Solid(Color.FromArgb(0, 0xFF, 0xFF, 0xFF));
        if (halftone)
        {
            to["PanelBorderBrush"] = light ? Solid(Color.FromArgb(0x12, 0, 0, 0)) : none;
            to["CardBorderBrush"] = light ? Solid(Color.FromArgb(0x10, 0, 0, 0)) : none;
        }
        else
        {
            var edge = Frozen(light
                ? new LinearGradientBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF), 90)
                : new LinearGradientBrush(
                    [new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 0), new GradientStop(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF), 0.35),
                     new GradientStop(Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 1)],
                    new Point(0, 0), new Point(0, 1)));
            to["PanelBorderBrush"] = to["CardBorderBrush"] = edge;
            // Liked Songs: a frosted tile with a big white heart.
            to["LikedTileBrush"] = Frozen(light
                ? new LinearGradientBrush(Color.FromRgb(0x8A, 0x8A, 0x96), Color.FromRgb(0x4A, 0x4A, 0x55), 45)
                : new LinearGradientBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF), 45));
        }
        // A page's color is strongest at its top, and nearly gone behind its songs.
        GradientStop Shade(byte alpha, double at) => new(light ? Color.FromArgb(alpha, 0xFC, 0xFC, 0xFD) : Color.FromArgb(alpha, 0x06, 0x06, 0x08), at);
        to["PageShadeBrush"] = Frozen(new LinearGradientBrush([Shade(0, 0), Shade(0x26, 0.2), Shade(light ? (byte)0x8C : (byte)0xA6, 0.52), Shade(light ? (byte)0xA6 : (byte)0xCC, 1)], new Point(0, 0), new Point(0, 1)));
    }

    private static SolidColorBrush Solid(Color c) => Frozen(new SolidColorBrush(c));

    private static T Frozen<T>(T brush) where T : Freezable
    {
        brush.Freeze();
        return brush;
    }

    // ---------------------------------------------------------------- what Windows uses

    /// <summary>Windows' own apps are light (Windows Settings, Personalization, Colors).</summary>
    public static bool WindowsIsLight()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1; }
        catch { return false; }
    }
}

/// <summary>
/// Keeps the look on screen in step with Settings, Appearance and (in Halftone) the playing cover. Lives as
/// long as the app; while no window is open it does nothing and catches up when one opens.
/// </summary>
public sealed class LookController
{
    private readonly MainViewModel _vm;
    private readonly ResourceDictionary _resources;
    private int _ticket;
    private bool _active;

    public LookController(MainViewModel vm, ResourceDictionary resources)
    {
        _vm = vm;
        _resources = resources;
        Put(Theme.AccentFromCover(null), Theme.InkFromCover(null));
        vm.LookChanged += () => _ = UpdateAsync();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BackdropImageUrl) && _vm.IsHalftone) _ = UpdateAsync();
        };
        // "Same as Windows": Windows was switched between light and dark.
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && _vm.LightMode == "windows") ui.BeginInvoke(() => { _vm.OnLightChanged(); _ = UpdateAsync(); });
        };
    }

    /// <summary>A window is open (or about to be).</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            if (value) _ = UpdateAsync();
        }
    }

    private void Put(Color accent, Color ink) => Theme.Apply(_resources, _vm.IsHalftone, _vm.IsLight, accent, ink);

    private async Task UpdateAsync()
    {
        var ticket = ++_ticket;
        if (!_active) return;
        if (!_vm.IsHalftone) Put(Colors.White, Colors.Black);
        else if (_vm.LookColorMode == "theme") Put(Theme.AccentFromChoice(_vm.LookAccent), Theme.InkFromChoice(_vm.LookAccent));
        else
        {
            // Until the first cover's color is known: the soft white (or ink) of a black and white cover.
            if (!Theme.IsHalftone || Theme.IsLight != _vm.IsLight) Put(Theme.AccentFromCover(null), Theme.InkFromCover(null));
            var cover = await CoverColors.GetBackdropAsync(_vm.BackdropImageUrl);
            if (ticket != _ticket) return; // a newer change won
            Put(Theme.AccentFromCover(cover.Main), Theme.InkFromCover(cover.Main));
        }
        _vm.OnLookApplied();
    }
}
