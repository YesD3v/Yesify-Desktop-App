// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Media;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Yesify's two looks (Settings, Appearance):
/// <list type="bullet">
/// <item><b>Liquid glass</b>: translucent panels over the blurred artwork background, drawn by the GPU.</item>
/// <item><b>Halftone</b>: near-black panels, one accent color (from the playing cover, or picked), a wash of
/// the cover in that color behind the page, and the cover as moving dots on Home.</item>
/// </list>
/// </summary>
public static class Theme
{
    /// <summary>The look on screen right now.</summary>
    public static bool IsHalftone { get; private set; }

    /// <summary>The accent color on screen right now (white in liquid glass).</summary>
    public static Color Accent { get; private set; } = Colors.White;

    /// <summary>Raised when the look or its accent color changed.</summary>
    public static event Action? Changed;

    /// <summary>Liquid glass.</summary>
    public static void Apply(ResourceDictionary resources)
    {
        IsHalftone = false;
        Accent = Colors.White;
        Glass(resources);
        Changed?.Invoke();
    }

    /// <summary>Halftone, in this accent color.</summary>
    public static void ApplyHalftone(ResourceDictionary resources, Color accent)
    {
        if (IsHalftone && Accent == accent) return;
        if (!IsHalftone) Halftone(resources); // the parts that don't depend on the color
        IsHalftone = true;
        Accent = accent;
        // Each of these makes every element using it redraw, so a song change only touches what it must.
        resources["AccentBrush"] = Solid(accent);
        resources["AccentHoverBrush"] = Solid(Mix(accent, Colors.White, 0.35));
        resources["PlayButtonBrush"] = Solid(accent);
        resources["SelectedBrush"] = Solid(Color.FromArgb(0x30, accent.R, accent.G, accent.B));
        resources["LoadingRingBrush"] = Comet(accent);
        resources["LikedTileBrush"] = Frozen(new LinearGradientBrush(Mix(accent, Colors.Black, 0.25), Mix(accent, Colors.Black, 0.8), 45));
        Changed?.Invoke();
    }

    /// <summary>A cover's main color as an accent: light enough to read on black, soft rather than neon.</summary>
    public static Color AccentFromCover(Color? main)
    {
        if (main is not { } c) return Color.FromRgb(0xEC, 0xEC, 0xE8); // a black and white cover
        var (h, s, _) = CoverColors.ToHsl(c);
        return CoverColors.FromHsl(h, Math.Clamp(s * 1.2, 0.45, 0.88), 0.81);
    }

    /// <summary>A picked color as an accent: as picked, unless it's too dark to read on black.</summary>
    public static Color AccentFromChoice(Color c)
    {
        var (h, s, l) = CoverColors.ToHsl(c);
        return l >= 0.62 ? c : CoverColors.FromHsl(h, s, 0.62);
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static void Glass(ResourceDictionary resources)
    {
        void Set(string key, string color) => resources[key] = Solid((Color)ColorConverter.ConvertFromString(color));

        // No purple in glass: accents are white, secondary text is translucent white.
        Set("AccentBrush", "#FFFFFFFF");
        Set("AccentHoverBrush", "#E6FFFFFF");
        Set("SubtleTextBrush", "#B3FFFFFF");
        Set("FaintTextBrush", "#80FFFFFF");
        Set("InactiveIconBrush", "#73FFFFFF");
        Set("LogoBrush", "#40FFFFFF");
        Set("LogoForegroundBrush", "#FFFFFFFF");
        Set("ToastBrush", "#99101016");
        Set("SettingsCardBrush", "#80141418"); // tint over the frost layer
        // Liner-style: a bold solid white play disc with a dark glyph.
        Set("PlayButtonBrush", "#F2FFFFFF");
        Set("PlayButtonBorderBrush", "#00FFFFFF");
        Set("PlayGlyphBrush", "#FF0A0A0E");
        // Frosted scrollbar pill.
        Set("MenuBrush", "#8C16161C"); // tint over the frost layer
        Set("ScrollThumbBrush", "#2EFFFFFF");
        Set("ScrollThumbHoverBrush", "#59FFFFFF");
        Set("ScrollThumbBorderBrush", "#33FFFFFF");
        Set("SwitchKnobOnBrush", "#FF101016");
        // Liked Songs: the frosted white glass tile with a big heart, a little bolder than before.
        resources["LikedTileBrush"] = Frozen(new LinearGradientBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF), 45));
        // Liner-style liquid glass: dark translucent slabs over a vivid cover backdrop, glass chips at
        // white 9% (hover 16%), and edges lit from the top like a pane of glass.
        Set("PanelBrush", "#4D06070C");
        Set("RaisedBrush", "#17FFFFFF");
        Set("HoverBrush", "#29FFFFFF");
        Set("SelectedBrush", "#38FFFFFF");
        Set("DividerBrush", "#1AFFFFFF");
        Set("MainPanelBrush", "#2606070C");
        Set("GlassChipBrush", "#17FFFFFF");
        Set("PlayerBarBrush", "#5906070C");
        var edge = Frozen(new LinearGradientBrush(
            [new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 0), new GradientStop(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF), 0.35),
             new GradientStop(Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 1)],
            new Point(0, 0), new Point(0, 1)));
        resources["PanelBorderBrush"] = edge;
        // Settings' cards: panes of glass.
        Set("CardBrush", "#17FFFFFF");
        resources["CardBorderBrush"] = edge;
        Set("TooltipBrush", "#F21A1A20");
        Set("TooltipBorderBrush", "#33FFFFFF");
        Set("IdleShadeBrush", "#8C000000");
        resources["LoadingRingBrush"] = Comet(Colors.White);
        Frost.IsGlass = true;
    }

    private static void Halftone(ResourceDictionary resources)
    {
        void Set(string key, string color) => resources[key] = Solid((Color)ColorConverter.ConvertFromString(color));

        Set("SubtleTextBrush", "#9EFFFFFF");
        Set("FaintTextBrush", "#70FFFFFF");
        Set("InactiveIconBrush", "#8CFFFFFF");
        Set("LogoBrush", "#24FFFFFF");
        Set("ToastBrush", "#FF1C1D1C");
        Set("SettingsCardBrush", "#FF131413");
        Set("PlayGlyphBrush", "#FF0A0B0A");
        Set("MenuBrush", "#FF1A1B1A");
        // The frame (sidebar, title bar) is the window's own black; the page and the player sit a shade above
        // it. Everything is flat: no glass edges, and solid pop-ups instead of frosted ones.
        Set("PanelBrush", "#FF0D0E0D");
        Set("MainPanelBrush", "#FF0C0D0C");
        Set("PlayerBarBrush", "#FF0D0E0D");
        Set("RaisedBrush", "#17FFFFFF");
        Set("HoverBrush", "#26FFFFFF");
        Set("DividerBrush", "#14FFFFFF");
        Set("GlassChipBrush", "#1AFFFFFF");
        Set("PanelBorderBrush", "#00FFFFFF");
        Set("CardBrush", "#FF161716");
        Set("CardBorderBrush", "#00FFFFFF");
        Set("TooltipBrush", "#FF1C1D1C");
        Set("TooltipBorderBrush", "#00FFFFFF");
        Set("IdleShadeBrush", "#00000000");
        Frost.IsGlass = false;
    }

    /// <summary>The light that sweeps round a play button while its song loads.</summary>
    private static LinearGradientBrush Comet(Color c) => Frozen(new LinearGradientBrush(
        [new GradientStop(c, 0), new GradientStop(Color.FromArgb(0x99, c.R, c.G, c.B), 0.3), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0.62)],
        new Point(0, 0), new Point(1, 1)));

    private static SolidColorBrush Solid(Color c) => Frozen(new SolidColorBrush(c));

    private static T Frozen<T>(T brush) where T : Freezable
    {
        brush.Freeze();
        return brush;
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
        Theme.Apply(resources);
        vm.LookChanged += () => _ = UpdateAsync();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BackdropImageUrl) && _vm.IsHalftone) _ = UpdateAsync();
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

    private async Task UpdateAsync()
    {
        var ticket = ++_ticket;
        if (!_active) return;
        if (!_vm.IsHalftone)
        {
            if (!Theme.IsHalftone) return;
            Theme.Apply(_resources);
        }
        else if (_vm.LookColorMode == "theme")
            Theme.ApplyHalftone(_resources, Theme.AccentFromChoice(_vm.LookAccent));
        else
        {
            // Until the first cover's color is known: the soft white of a black and white cover.
            if (!Theme.IsHalftone) Theme.ApplyHalftone(_resources, Theme.AccentFromCover(null));
            var cover = await CoverColors.GetBackdropAsync(_vm.BackdropImageUrl);
            if (ticket != _ticket) return; // a newer change won
            Theme.ApplyHalftone(_resources, Theme.AccentFromCover(cover.Main));
        }
        _vm.OnLookApplied();
    }
}
