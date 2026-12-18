// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

namespace Yesify.Services;

/// <summary>
/// How Yesify picks music for you (Settings, Recommendations): what it goes by, how far it strays from what you
/// know, and what it puts on Home. As it comes, everything is the way it always worked.
/// </summary>
public sealed class TasteSettings
{
    // ---- how it picks

    /// <summary>0: only songs you know ... 50: a bit of both ... 100: only new ones.</summary>
    public double Fresh { get; set; } = 50;

    /// <summary>0: an artist's biggest hits, by the biggest artists ... 100: songs and artists fewer people play.</summary>
    public double Depth { get; set; } = 50;

    /// <summary>How far past your own artists it looks: "close", "normal" or "far".</summary>
    public string Reach { get; set; } = "normal";

    /// <summary>How much of one artist a mix may hold: "little", "normal" or "lots" (of each artist it finds for you).</summary>
    public string Repeats { get; set; } = "normal";

    /// <summary>How quickly it follows a change of taste: "slow", "normal" or "quick".</summary>
    public string Pace { get; set; } = "normal";

    public bool Explicit { get; set; } = true;

    /// <summary>Songs in a mix.</summary>
    public int MixLength { get; set; } = 30;

    // ---- what it goes by

    public bool UsePlays { get; set; } = true;
    /// <summary>A song skipped early counts against its artist.</summary>
    public bool UseSkips { get; set; } = true;
    public bool UseLiked { get; set; } = true;
    public bool UsePlaylists { get; set; } = true;

    /// <summary>Types of music to play more or less of: style → "more" or "less". (None at all is in <see cref="NotInterestedService"/>.)</summary>
    public Dictionary<string, string> Styles { get; set; } = [];

    // ---- Home, Explore and what plays next

    /// <summary>Rows of Home that are switched off, by name.</summary>
    public List<string> HiddenRows { get; set; } = [];

    /// <summary>When Home gets new picks: "daily", "start" or "asked".</summary>
    public string NewPicks { get; set; } = "daily";

    /// <summary>Whose charts Explore shows: a country ("us"), or "" for this PC's.</summary>
    public string Charts { get; set; } = "";

    /// <summary>When the queue runs out, songs picked for you go on.</summary>
    public bool KeepPlaying { get; set; } = true;

    /// <summary>Shuffle puts songs you haven't heard lately first. Off: pure chance.</summary>
    public bool FreshShuffle { get; set; } = true;

    /// <summary>The shuffle button has a third step that mixes in songs like the ones in the list.</summary>
    public bool SmartShuffle { get; set; } = true;

    /// <summary>Smart shuffle puts a song in after every this many of the list's own (2: one in three).</summary>
    public int SmartEvery { get; set; } = 2;

    public TasteSettings Copy()
    {
        var copy = (TasteSettings)MemberwiseClone();
        copy.Styles = new(Styles);
        copy.HiddenRows = [.. HiddenRows];
        return copy;
    }

    /// <summary>What changes which songs are picked (the rest only changes what's shown): when it's different, Home's mixes are made again.</summary>
    public string PicksBy => string.Join('|', Fresh, Depth, Reach, Repeats, Pace, Explicit, MixLength, UsePlays, UseSkips, UseLiked, UsePlaylists,
        string.Join(',', Styles.OrderBy(s => s.Key).Select(s => s.Key + s.Value)));
}

/// <summary>The same settings as numbers for the recommender, with what was turned down. Made once per build; any thread may use it.</summary>
public sealed class TasteRules(TasteSettings s, NotInterestedService.Rules not, Func<string, string?> styleOf)
{
    public TasteSettings Settings { get; } = s;
    public NotInterestedService.Rules Not { get; } = not;

    /// <summary>The part of a mix that's new to you: 40% as it comes.</summary>
    public double FreshShare { get; } = s.Fresh <= 50 ? s.Fresh / 50 * 0.4 : 0.4 + (s.Fresh - 50) / 50 * 0.6;

    /// <summary>The chance a walk through similar artists turns back at each step: lower goes further.</summary>
    public double StopChance { get; } = s.Reach switch { "close" => 0.62, "far" => 0.16, _ => 0.35 };

    /// <summary>How much the closest of an artist's similar artists are preferred.</summary>
    public double Nearness { get; } = s.Reach switch { "close" => 0.6, "far" => 0.1, _ => 0.3 };

    /// <summary>Artists looked up per build (the ones already known are free).</summary>
    public int FetchBudget { get; } = s.Reach switch { "close" => 24, "far" => 60, _ => 40 };

    public double HalfLifeDays { get; } = s.Pace switch { "slow" => 75, "quick" => 6, _ => 21 };

    /// <summary>New songs taken per artist for the discovery mix.</summary>
    public int PerNewArtist { get; } = s.Repeats switch { "little" => 1, "lots" => 5, _ => 2 };

    /// <summary>The most songs by one artist in a mix of <paramref name="size"/> (a mix named after an artist is about them).</summary>
    public int PerArtist(int size) => Settings.Repeats switch { "little" => Math.Max(2, size / 8), _ => int.MaxValue };

    /// <summary>How much a song counts for its place in an artist's most played ones (0 is the top one).</summary>
    public double Popularity(int rank)
    {
        var usual = 1.0 / (1 + 0.35 * rank);
        // Towards the hits it gets steeper; towards the deep cuts flat, then the other way round.
        var bend = Settings.Depth <= 50 ? 1 + (50 - Settings.Depth) / 50 * 1.3 : 1 - (Settings.Depth - 50) / 50 * 1.7;
        return Math.Pow(usual, bend);
    }

    /// <summary>The same for how many people play an artist each month.</summary>
    public double Fame(long listeners) =>
        Settings.Depth == 50 || listeners <= 0 ? 1 : Math.Clamp(Math.Pow(listeners / 2_000_000.0, (50 - Settings.Depth) / 50 * 0.35), 0.15, 6);

    /// <summary>More, less or as usual of an artist, by the type of music they make; 0 if that or the artist was turned down.</summary>
    public double Weight(string artist) => Not.Artist(artist) ? 0 : StyleWeight(styleOf(artist));

    public double StyleWeight(string? style) =>
        style == null ? 1 : Not.Style(style) ? 0 : Settings.Styles.GetValueOrDefault(style) switch { "more" => 3, "less" => 0.3, _ => 1 };

    /// <summary>Whether any type of music is asked for more or less, or not at all: only then do the artists' have to be known.</summary>
    public bool ByStyle => Settings.Styles.Count > 0 || Not.HasStyles;

    /// <summary>Fit to be picked: nothing about it was turned down, and it isn't explicit if those are off.</summary>
    public bool Allows(Models.Track t) => (Settings.Explicit || t.IsExplicit != true) && !Not.Rejects(t);
}
