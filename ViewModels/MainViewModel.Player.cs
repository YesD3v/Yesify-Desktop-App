// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.Input;
using Yesify.Models;

namespace Yesify.ViewModels;

/// <summary>The queue as a whole (saving it, clearing it), what a double-click does, the miniplayer's options and where the window was.</summary>
public sealed partial class MainViewModel
{
    // ================================================================ the queue

    /// <summary>The playing song and everything after it becomes a playlist: the editor opens for its name.</summary>
    [RelayCommand]
    private void SaveQueue()
    {
        var songs = new List<Track>();
        if (CurrentTrack != null) songs.Add(CurrentTrack);
        songs.AddRange(_upNext);
        for (var p = _orderPos + 1; p < _order.Count; p++) songs.Add(_context[_order[p]]);
        songs = songs.DistinctBy(t => t.Key).ToList();
        if (songs.Count == 0) return;
        BeginNewPlaylist(songs, L.F($"Queue, {DateTime.Now:MMMM d}"));
    }

    /// <summary>Nothing comes after the playing song any more. It can be put back for a while.</summary>
    [RelayCommand]
    private void ClearQueue()
    {
        var queued = _upNext.ToList();
        var coming = _order.Skip(_orderPos + 1).ToList();
        var (context, at) = (_context, _orderPos);
        if (queued.Count + coming.Count == 0) return;
        _contextFillCts?.Cancel(); // (a long playlist still filling it up)
        _upNext.Clear();
        if (_orderPos + 1 < _order.Count) _order.RemoveRange(_orderPos + 1, _order.Count - _orderPos - 1);
        _radioExhausted = true; // it was cleared: nothing is added by itself, until something else is played
        RefreshQueue();
        var count = queued.Count + coming.Count;
        Offer(count == 1 ? L.T("1 song cleared from the queue. Undo?") : L.F($"{count:N0} songs cleared from the queue. Undo?"), () =>
        {
            if (!ReferenceEquals(context, _context) || _orderPos != at) return; // something else plays by now
            _upNext.InsertRange(0, queued);
            _order.AddRange(coming);
            _radioExhausted = false;
            RefreshQueue();
            _youtube.Prefetch(PeekNext());
        }, L.T("Click to put them back"));
    }

    // ================================================================ a double-click on a song

    /// <summary>"play" (and on from there), "only", "next" or "queue".</summary>
    public string DoubleClick => _settings.DoubleClick;

    [RelayCommand]
    private void SetDoubleClick(string? what)
    {
        if (what is not ("play" or "only" or "next" or "queue")) return;
        _settings.DoubleClick = what;
        SaveSettings();
        OnPropertyChanged(nameof(DoubleClick));
    }

    public void DoubleClickSong(Track track)
    {
        switch (DoubleClick)
        {
            case "only": PlayTracks([track], shuffled: false); break;
            case "next": PlayNext(track); break;
            case "queue": AddToQueue(track); break;
            default: PlayFrom(track); break;
        }
    }

    // ================================================================ the miniplayer

    /// <summary>Raised when one of its options changed.</summary>
    public event Action? MiniOptionsChanged;

    public bool MiniOnTop { get => _settings.MiniOnTop; set => SetMini(_settings.MiniOnTop, value, v => _settings.MiniOnTop = v); }
    /// <summary>Percent, while the pointer isn't on it.</summary>
    public double MiniOpacity { get => _settings.MiniOpacity; set => SetMini(_settings.MiniOpacity, Math.Round(Math.Clamp(value, 20, 100)), v => _settings.MiniOpacity = v); }
    public bool MiniLyrics { get => _settings.MiniLyrics; set => SetMini(_settings.MiniLyrics, value, v => _settings.MiniLyrics = v); }
    public bool MiniQuiet { get => _settings.MiniQuiet; set => SetMini(_settings.MiniQuiet, value, v => _settings.MiniQuiet = v); }
    public bool MiniSnap { get => _settings.MiniSnap; set => SetMini(_settings.MiniSnap, value, v => _settings.MiniSnap = v); }
    public bool MiniTaskbar { get => _settings.MiniTaskbar; set => SetMini(_settings.MiniTaskbar, value, v => _settings.MiniTaskbar = v); }
    public bool MiniAuto { get => _settings.MiniAuto; set => SetMini(_settings.MiniAuto, value, v => _settings.MiniAuto = v); }

    /// <summary>"colors", "cover" or "plain".</summary>
    public string MiniBack => _settings.MiniBack;

    [RelayCommand]
    private void SetMiniBack(string? back)
    {
        if (back is "colors" or "cover" or "plain") SetMini(_settings.MiniBack, back, v => _settings.MiniBack = v, nameof(MiniBack));
    }

    /// <summary>When clicks go through it to what's under it: "never", "games" (while something full screen is in front) or "always".</summary>
    public string MiniClicks => _settings.MiniClicks;

    /// <summary>Home's visualizer: "circle", "bars" or "wave".</summary>
    public string HomeVisual => _settings.HomeVisual;

    [RelayCommand]
    private void SetHomeVisual(string? mode)
    {
        if (mode is not ("circle" or "bars" or "wave") || mode == _settings.HomeVisual) return;
        _settings.HomeVisual = mode;
        SaveSettingsSoon();
        OnPropertyChanged(nameof(HomeVisual));
    }

    /// <summary>It has to be a see-through window: for clicks to pass through it, or to be less than solid.</summary>
    public bool MiniSeeThrough => _settings.MiniClicks != "never" || _settings.MiniOpacity < 100;

    /// <summary>The miniplayer has to be made again (see-through or not): App puts a new one in its place.</summary>
    public event Action? MiniRebuildRequested;

    public void RebuildMiniPlayer() => MiniRebuildRequested?.Invoke();

    [RelayCommand]
    private void SetMiniClicks(string? when)
    {
        if (when is "never" or "games" or "always") SetMini(_settings.MiniClicks, when, v => _settings.MiniClicks = v, nameof(MiniClicks));
    }

    private void SetMini<T>(T was, T now, Action<T> store, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(was, now)) return;
        store(now);
        SaveSettingsSoon();
        OnPropertyChanged(name);
        MiniOptionsChanged?.Invoke();
    }

    // ================================================================ where the window was

    /// <summary>Where the window was last time (in its own units), and whether it was maximized; null the first time.</summary>
    public (System.Windows.Rect At, bool Maximized)? WindowPlace => _settings.WindowPlace is [var x, var y, var w, var h] ? (new System.Windows.Rect(x, y, Math.Max(0, w), Math.Max(0, h)), _settings.WindowMaximized) : null;

    public void SaveWindowPlace(System.Windows.Rect at, bool maximized)
    {
        if (at.IsEmpty || double.IsNaN(at.X + at.Y + at.Width + at.Height) || double.IsInfinity(at.X + at.Y)) return;
        _settings.WindowPlace = [at.X, at.Y, at.Width, at.Height];
        _settings.WindowMaximized = maximized;
        SaveSettings();
    }
}
