// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.ComponentModel;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// Smart shuffle, the shuffle button's third step (when it's on in Settings, Recommendations): the list stays
/// shuffled, and songs like its own come in between, one after every few of the list's (as set there). They come
/// from YouTube Music's radio for a few songs of the list, never ones already in it or turned down, and they're
/// marked in the queue. The mix is made once each time it's switched on, so repeat plays the same mix again.
/// Switching it off takes them out again (the one playing plays on).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Shuffle's third step is on: songs like the list's are mixed in.</summary>
    [ObservableProperty] private bool _smartShuffle;

    /// <summary>What smart shuffle mixed in; they're in the playing list after its own songs.</summary>
    private readonly HashSet<Track> _smartPicks = new(ReferenceEqualityComparer.Instance);

    /// <summary>Counts up each time picks are looked for or taken out, so one on its way knows it's not wanted any more.</summary>
    private int _smartRun;

    public string ShuffleTip => !Shuffle ? L.T("Shuffle (songs you haven't heard lately come first)")
        : SmartShuffle ? L.T("Smart shuffle: songs like these are mixed in. Click to stop shuffling")
        : _settings.Taste.SmartShuffle ? L.T("Shuffle is on. Click again for smart shuffle, which mixes in songs like these")
        : L.T("Shuffle (songs you haven't heard lately come first)");

    partial void OnShuffleChanged(bool value) => OnPropertyChanged(nameof(ShuffleTip));
    partial void OnSmartShuffleChanged(bool value) => OnPropertyChanged(nameof(ShuffleTip));

    /// <summary>Finds songs like the list's (YouTube Music's radio from a few of them) and spreads them through what's to come.</summary>
    private async Task MixInPicksAsync()
    {
        var run = ++_smartRun;
        var context = _context;
        var own = context.Where(t => !_smartPicks.Contains(t)).ToList();
        if (own.Count < 2 || OfflineMode) return;
        var have = new SongSet(own);
        var rules = TasteRules();
        var found = new List<Track>();
        foreach (var seed in own.Where(t => !t.IsLocal).OrderBy(_ => Random.Shared.Next()).Take(4).ToList())
        {
            try
            {
                var id = await _youtube.VideoIdAsync(seed, CancellationToken.None);
                foreach (var t in await _music.RadioAsync(id, null, CancellationToken.None, max: 40))
                    if (!t.IsLocal && !have.Contains(t) && rules.Allows(t))
                    {
                        have.Add(t);
                        found.Add(t);
                    }
            }
            catch (Exception e) { Log.Info("shuffle", $"nothing like \"{seed.Title}\": {Log.Describe(e)}"); }
            if (run != _smartRun || !ReferenceEquals(context, _context) || !SmartShuffle) return; // switched off, or another list plays
            if (found.Count >= 80) break;
        }
        if (found.Count == 0)
        {
            Note(L.T("Smart shuffle found nothing to mix in this time"));
            return;
        }
        // Mixed up, so one song's radio doesn't come all in a row.
        for (var i = found.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (found[i], found[j]) = (found[j], found[i]);
        }
        var added = SpreadPicks(found);
        if (added > 0) Note(added == 1 ? L.T("Smart shuffle mixed in 1 song like these") : L.F($"Smart shuffle mixed in {added} songs like these"));
    }

    /// <summary>
    /// One pick after every few of the list's songs, through what's still to come. Picks already in are spread
    /// out again (the list grew, say); the new ones fill the places left. Returns how many new ones went in.
    /// </summary>
    private int SpreadPicks(IReadOnlyList<Track> fresh)
    {
        if (_orderPos + 1 > _order.Count) return 0;
        var every = Math.Clamp(_settings.Taste.SmartEvery, 1, 8);
        var upcoming = _order.Skip(_orderPos + 1).ToList();
        var own = upcoming.Where(i => !_smartPicks.Contains(_context[i])).ToList();
        var picks = new Queue<int>(upcoming.Where(i => _smartPicks.Contains(_context[i])));
        var room = Math.Min(50, own.Count / every);
        var added = 0;
        foreach (var t in fresh)
        {
            if (picks.Count >= room) break;
            t.IsLiked = _liked.Contains(t);
            t.IsSmartPick = true;
            _smartPicks.Add(t);
            _context.Add(t);
            picks.Enqueue(_context.Count - 1);
            added++;
        }
        var mixed = new List<int>(upcoming.Count + added);
        for (var i = 0; i < own.Count; i++)
        {
            mixed.Add(own[i]);
            if ((i + 1) % every == 0 && picks.Count > 0) mixed.Add(picks.Dequeue());
        }
        mixed.AddRange(picks); // (a short list: the rest at the end)
        _order.RemoveRange(_orderPos + 1, _order.Count - _orderPos - 1);
        _order.AddRange(mixed);
        RefreshQueue();
        _youtube.Prefetch(PeekNext());
        return added;
    }

    /// <summary>
    /// What smart shuffle mixed in leaves the list (the song playing plays on). Returns where in the list it had
    /// got to: the place of the last of its own songs reached, or -1.
    /// </summary>
    private int DropSmartPicks()
    {
        _smartRun++;
        var pos = Math.Min(_orderPos, _order.Count - 1);
        while (pos >= 0 && _smartPicks.Contains(_context[_order[pos]])) pos--;
        var reached = pos >= 0 ? _context[_order[pos]] : null;
        if (_smartPicks.Count > 0)
        {
            var moved = new int[_context.Count];
            for (int i = 0, n = 0; i < _context.Count; i++) moved[i] = _smartPicks.Contains(_context[i]) ? -1 : n++;
            _context.RemoveAll(_smartPicks.Contains);
            _order = _order.Where(i => moved[i] >= 0).Select(i => moved[i]).ToList();
            _smartPicks.Clear();
        }
        var at = reached == null ? -1 : _context.FindIndex(t => ReferenceEquals(t, reached));
        _orderPos = at < 0 ? -1 : _order.IndexOf(at);
        return at;
    }

    /// <summary>Smart shuffle goes, plain shuffle stays.</summary>
    private void StopSmartShuffle()
    {
        DropSmartPicks();
        SmartShuffle = false;
        RefreshQueue();
        _youtube.Prefetch(PeekNext());
        ScheduleSessionSave();
    }
}
