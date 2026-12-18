// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>An imported song YouTube doesn't seem to have, kept so it can be looked for by hand.</summary>
public sealed class MissingSong
{
    public required Track Track { get; init; }
    /// <summary>The playlist or album it came in with.</summary>
    public string From { get; init; } = "";
    public DateTime When { get; init; } = DateTime.Now;

    [JsonIgnore] public string Line => string.Join(" · ", new[] { Track.Artist, From.Length > 0 ? L.F($"from “{From}”") : "" }.Where(x => x.Length > 0));
}

/// <summary>
/// Songs an import couldn't find. Every check (the one after an import, or Check for Wrong Songs) adds the songs
/// it found nothing for and takes away the ones it found after all. Settings, Import lists them, to search for
/// them yourself, look again, or let them go.
/// </summary>
public sealed partial class MainViewModel
{
    private const string MissingFile = "missing-songs.json";
    private const int MostMissing = 300;

    /// <summary>Newest first.</summary>
    public ObservableCollection<MissingSong> MissingSongs { get; } = [];

    public string MissingNote => MissingSongs.Count switch
    {
        0 => L.T("None so far. Songs an import can't find show up here, so you can look for them yourself."),
        1 => L.T("1 song couldn't be found"),
        _ => L.F($"{MissingSongs.Count:N0} songs couldn't be found"),
    };

    /// <summary>After an import, its songs are looked up on YouTube (to find the missing ones and the doubtful ones).</summary>
    public bool ImportCheck
    {
        get => _settings.ImportCheck;
        set
        {
            if (_settings.ImportCheck == value) return;
            _settings.ImportCheck = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    private void LoadMissing()
    {
        foreach (var m in Storage.Load<List<MissingSong>>(MissingFile).Where(m => m.Track != null).Take(MostMissing)) MissingSongs.Add(m);
    }

    private void MissingChanged()
    {
        Storage.SaveInBackground(MissingFile, MissingSongs.ToList());
        OnPropertyChanged(nameof(MissingNote));
    }

    /// <summary>A check looked songs up: the ones it found nothing for are listed, the ones it found leave the list.</summary>
    private void NoteMissing(IReadOnlyList<Track> notFound, IReadOnlyList<Track> found, string from)
    {
        var changed = false;
        foreach (var t in found) changed |= DropMissing(t);
        for (var i = notFound.Count - 1; i >= 0; i--) // (so the list keeps their order)
        {
            var t = notFound[i];
            if (MissingSongs.Any(m => m.Track.Key == t.Key)) continue;
            MissingSongs.Insert(0, new MissingSong { Track = t, From = from });
            changed = true;
        }
        while (MissingSongs.Count > MostMissing) MissingSongs.RemoveAt(MissingSongs.Count - 1);
        if (changed) MissingChanged();
    }

    /// <summary>It was found after all (or picked by hand).</summary>
    private bool DropMissing(Track t)
    {
        if (MissingSongs.FirstOrDefault(m => m.Track.Key == t.Key) is not { } gone) return false;
        MissingSongs.Remove(gone);
        return true;
    }

    [RelayCommand]
    private void ForgetMissing(MissingSong? song)
    {
        if (song != null && MissingSongs.Remove(song)) MissingChanged();
    }

    [RelayCommand]
    private void ClearMissing()
    {
        if (MissingSongs.Count == 0) return;
        MissingSongs.Clear();
        MissingChanged();
    }

    /// <summary>Search, with its name and artist filled in: what turns up can be added to the playlist from its menu.</summary>
    [RelayCommand]
    private void SearchForMissing(MissingSong? song)
    {
        if (song == null) return;
        IsSettingsOpen = false;
        SearchQuery = $"{song.Track.Title} {song.Track.PrimaryArtist}".Trim();
        IsSearchOpen = true;
    }

    /// <summary>Looks again, wider: what comes closest can be listened to and picked.</summary>
    [RelayCommand]
    private Task LookForMissingAgain(MissingSong? song) => song == null ? Task.CompletedTask : FindAnotherAsync(song.Track);
}
