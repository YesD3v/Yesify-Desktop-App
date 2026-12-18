// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Markup;
using Yesify.Services;

namespace Yesify;

/// <summary>
/// What Yesify says, in the language picked in Settings, Appearance. The English text is the key:
/// <c>L.T("Play")</c>, <c>L.F($"{count:N0} songs")</c>, and in XAML <c>{local:T 'Play'}</c>. The other languages
/// are in Languages\*.json, English → theirs, with the same {0} and {1} in them (in any order); what one doesn't
/// have stays in English. Texts are read when they're shown, so a window made after <see cref="Use"/> speaks the
/// new language.
/// <para>What's saved is never translated: it's kept in English (<see cref="Keep"/>) and said when it's shown.</para>
/// </summary>
public static partial class L
{
    /// <summary>The languages there are, in their own words.</summary>
    public static readonly (string Code, string Name)[] Languages =
        [("en", "English"), ("de", "Deutsch"), ("es", "Español"), ("fr", "Français"), ("it", "Italiano"), ("pt", "Português (Brasil)")];

    // As Windows has it, before any of it is changed here.
    private static readonly CultureInfo Windows = CultureInfo.CurrentUICulture, Region = CultureInfo.CurrentCulture;

    private static Dictionary<string, string> _words = [];

    /// <summary>The language in use: "en", "fr"...</summary>
    public static string Code { get; private set; } = "en";

    /// <summary>Its names for months and countries, with the numbers of the region set in Windows.</summary>
    public static CultureInfo Culture { get; private set; } = Region;

    /// <summary>For tests: told about texts the language in use doesn't have.</summary>
    internal static Action<string>? Missing { get; set; }

    /// <param name="language">One of <see cref="Languages"/>; anything else is "same as Windows".</param>
    public static void Use(string? language)
    {
        bool Speaks(string? code) => Languages.Any(l => l.Code == code);
        Code = Speaks(language) ? language! : Speaks(Windows.TwoLetterISOLanguageName) ? Windows.TwoLetterISOLanguageName : "en";
        _words = Code == "en" ? [] : Load(Code);
        if (Region.TwoLetterISOLanguageName == Code) Culture = Region;
        else
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo(Code switch { "de" => "de-DE", "es" => "es-ES", "fr" => "fr-FR", "it" => "it-IT", "pt" => "pt-BR", _ => "en-US" }).Clone();
            culture.NumberFormat = Region.NumberFormat;
            Culture = culture;
        }
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
    }

    private static Dictionary<string, string> Load(string code)
    {
        try
        {
            using var file = typeof(L).Assembly.GetManifestResourceStream($"Languages.{code}.json");
            return file == null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(file) ?? [];
        }
        catch (Exception e)
        {
            Log.Error("language", $"couldn't read {code}", e);
            return [];
        }
    }

    // ---------------------------------------------------------------- saying it

    public static string T(string text)
    {
        if (_words.TryGetValue(text, out var said)) return said;
        if (_words.Count > 0) Missing?.Invoke(text);
        return text;
    }

    /// <summary>A word that's another one in this place ("More" of something, next to "Less"): its key is "place|text".</summary>
    public static string T(string text, string place) => _words.TryGetValue($"{place}|{text}", out var said) ? said : T(text);

    /// <summary>Text with parts in it.</summary>
    public static string F(FormattableString text) => Put(text.Format, text.GetArguments());

    private static string Put(string text, object?[] parts)
    {
        try { return string.Format(Culture, T(text), parts); }
        catch (FormatException) { return string.Format(Culture, text, parts); } // a translation with a part it hasn't got
    }

    /// <summary>"A", "A and B", "A, B and C".</summary>
    public static string And(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => F($"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}"),
    };

    // ---------------------------------------------------------------- text that's saved

    private const char Part = '\u001f', Name = '\u001e';

    /// <summary>Text for something that's saved, like a mix: in English with its parts next to it. <see cref="Show"/> says it.</summary>
    /// <param name="text">A list of names among its parts is joined as the language does ("A, B and C").</param>
    public static string Keep(FormattableString text) =>
        Part + text.Format + string.Concat(text.GetArguments().Select(p => Part + (p is IEnumerable<string> names ? string.Join(Name, names) : Convert.ToString(p, CultureInfo.InvariantCulture))));

    /// <summary>What <see cref="Keep"/> kept; any other text as it is.</summary>
    public static string Show(string text)
    {
        if (text.Length == 0 || text[0] != Part) return text;
        var parts = text.Split(Part); // "", the text, its parts
        return Put(parts[1], [.. parts.Skip(2).Select(p => p.Contains(Name) ? And(p.Split(Name)) : p)]);
    }

    // ---------------------------------------------------------------- what YouTube Music and Spotify say

    private static readonly HashSet<string> Theirs = ["Album", "Single", "EP", "Playlist", "Artist", "Song", "Video", "Episode", "Podcast", "offline", "saved on this PC"];

    [GeneratedRegex(@"^([\d.,]+[KMB]?\+?) (monthly listeners|monthly audience|subscribers|views|plays|songs|tracks|videos|likes)$")]
    private static partial Regex Counted();

    /// <summary>A row's heading: one of ours, or one of the few on YouTube Music's pages.</summary>
    public static string Heading(string text)
    {
        const string by = "Playlists by ";
        return _words.Count > 0 && text.StartsWith(by, StringComparison.Ordinal) ? Put(by + "{0}", [text[by.Length..]]) : T(text);
    }

    /// <summary>A line of facts ("Album · Kanye West · 2007", "73.9M monthly listeners"): its known words are said in the language in use, names stay.</summary>
    public static string Facts(string line)
    {
        if (_words.Count == 0 || line.Length == 0) return line;
        return string.Join(" · ", line.Split(" · ").Select(p => Theirs.Contains(p) ? T(p) : Counted().Match(p) is { Success: true } m ? Put("{0} " + m.Groups[2].Value, [m.Groups[1].Value]) : p));
    }
}

/// <summary><c>{local:T 'Play'}</c>: see <see cref="L"/>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string text) : MarkupExtension
{
    [ConstructorArgument("text")] public string Text { get; set; } = text;

    public override object ProvideValue(IServiceProvider services) => L.T(Text);
}
