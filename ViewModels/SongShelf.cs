// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using Yesify.Models;

namespace Yesify.ViewModels;

/// <summary>A song in a shelf: its place in the list, and the line under its name.</summary>
public sealed class ShelfSong(SongShelf shelf, Track track, int number, string note)
{
    public SongShelf Shelf => shelf;
    public Track Track => track;
    public int Number => number;
    public string Note => note;
}

/// <summary>A few songs, one under the other.</summary>
public sealed record SongColumn(IReadOnlyList<ShelfSong> Songs);

/// <summary>
/// A list of songs laid out in columns side by side (an artist's songs, a list in Explore), for a row that goes
/// on sideways: a dozen are in sight at once, and the rest are a flick away. Playing one plays on through the list.
/// </summary>
/// <param name="note">The line under a song's name.</param>
public sealed class SongShelf(Func<Track, string> note)
{
    public const int Rows = 4;

    public ObservableCollection<SongColumn> Columns { get; } = [];
    public List<Track> Tracks { get; } = [];

    /// <summary>The whole list is here; there's no more to ask for.</summary>
    public bool IsWhole { get; set; }

    public void Show(IEnumerable<Track> tracks)
    {
        Tracks.Clear();
        Columns.Clear();
        IsWhole = false;
        Add(tracks);
    }

    /// <summary>Adds the ones that aren't in it yet at the end.</summary>
    public void Add(IEnumerable<Track> more)
    {
        var have = Tracks.Select(t => t.YouTubeId ?? t.Key).ToHashSet();
        var from = Tracks.Count;
        Tracks.AddRange(more.Where(t => have.Add(t.YouTubeId ?? t.Key)));
        if (Tracks.Count == from) return;
        // The last column may have had room left.
        for (var c = from / Rows; c * Rows < Tracks.Count; c++)
        {
            var start = c * Rows;
            var column = new SongColumn(Tracks.Skip(start).Take(Rows).Select((t, i) => new ShelfSong(this, t, start + i + 1, note(t))).ToList());
            if (c < Columns.Count) Columns[c] = column;
            else Columns.Add(column);
        }
    }

    public void Clear()
    {
        Tracks.Clear();
        Columns.Clear();
    }
}
