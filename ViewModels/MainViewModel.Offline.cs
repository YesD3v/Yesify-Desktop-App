// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections;
using System.Net.NetworkInformation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Models;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>
/// Offline mode: only what's on this PC (downloads, your own files, songs still in the cache), and nothing is
/// asked of the internet. And where all of that is kept.
/// </summary>
public sealed partial class MainViewModel
{
    private bool _noNetwork;

    private void StartOffline()
    {
        Net.IsOff = _settings.OfflineMode;
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        void Say(bool connected) => ui.BeginInvoke(() =>
        {
            if (_noNetwork == !connected) return;
            _noNetwork = !connected;
            ShowOffline();
        });
        // (Windows takes its time to answer: the window doesn't wait for it.)
        Task.Run(() =>
        {
            try
            {
                NetworkChange.NetworkAvailabilityChanged += (_, e) => Say(e.IsAvailable);
                Say(NetworkInterface.GetIsNetworkAvailable());
            }
            catch { /* can't say */ }
        });
        _lyrics.KeepFor = t => t.IsLocal || _youtube.Offline.Has(t);
    }

    public bool OfflineMode
    {
        get => _settings.OfflineMode;
        set
        {
            if (_settings.OfflineMode == value) return;
            _settings.OfflineMode = value;
            Net.IsOff = value;
            SaveSettings();
            ShowOffline();
            MarkAway(Tracks);
            MarkAway(LibrarySongs);
            RefreshLibrary();
            RefreshQueue();
            if (value)
            {
                PauseDownloads();
                // What these two show has to be fetched. What's here is in Library.
                if (IsHomeView || IsExploreView)
                {
                    ShowLibrary();
                    LibraryFilter = "Offline";
                }
            }
            else if (LibraryFilter == "Offline") LibraryFilter = "All";
            Note(value ? L.T("Offline mode: only what’s on this PC") : L.T("Offline mode is off"));
        }
    }

    [RelayCommand]
    private void LeaveOffline() => OfflineMode = false;

    /// <summary>Offline by choice, or there's no network at all: said in the title bar.</summary>
    public bool IsOffline => OfflineMode || _noNetwork;
    public string OfflineText => OfflineMode ? L.T("Offline mode") : L.T("No internet");
    public string OfflineTip => OfflineMode ? L.T("Only what’s on this PC plays. Click to go online again") : L.T("This PC isn’t connected. Downloads, your files and cached songs still play");

    private void ShowOffline()
    {
        OnPropertyChanged(nameof(OfflineMode));
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(OfflineText));
        OnPropertyChanged(nameof(OfflineTip));
    }

    /// <summary>In offline mode, songs that aren't on this PC are shown faded.</summary>
    private void MarkAway(IEnumerable? tracks)
    {
        if (tracks == null) return;
        if (!OfflineMode)
        {
            foreach (Track t in tracks) t.IsAway = false;
            return;
        }
        var here = _youtube.WhatIsHere();
        foreach (Track t in tracks) t.IsAway = !here(t);
    }

    /// <summary>In offline mode, a song that isn't here gives way to the next one that is.</summary>
    private async Task PlayHereInsteadAsync(Track away)
    {
        if (TakeNextHere() is { } here)
        {
            Note(L.F($"“{away.Title}” isn’t on this PC, so on to the next one that is"));
            await PlayTrackAsync(here);
            return;
        }
        _player.Stop();
        AudioGuard.Set(false);
        IsPlaying = false;
        Offer(L.F($"“{away.Title}” isn’t on this PC. Go online to play it?"), () =>
        {
            OfflineMode = false;
            _ = PlayTrackAsync(away);
        }, L.T("Click to switch offline mode off"));
    }

    // ---------------------------------------------------------------- where it's kept

    public string StorageDir => StoragePlace.Dir ?? Storage.AppDataDir;
    public bool IsStorageMoved => StoragePlace.Dir != null;
    public string StorageDirText => StoragePlace.IsMissing ? L.F($"{StoragePlace.Dir} isn't connected right now") : StorageDir;

    [ObservableProperty] private bool _isMovingStorage;
    private CancellationTokenSource? _moveCts;

    /// <param name="dir">The folder to keep downloads, your files and the cache in; null for the usual places.</param>
    public async Task MoveStorageAsync(string? dir)
    {
        if (IsMovingStorage || string.Equals(dir, StoragePlace.Dir, StringComparison.OrdinalIgnoreCase)) return;
        if (_downloading != null && !DownloadsPaused)
        {
            Fail(L.T("Pause your downloads first"));
            return;
        }
        if (await Task.Run(() => StoragePlace.Problem(dir)) is { } problem)
        {
            Fail(problem);
            return;
        }
        IsMovingStorage = true;
        var cts = _moveCts = new CancellationTokenSource();
        Working(L.T("Moving your music"), 0, cts.Cancel, L.T("Click to cancel"));
        try
        {
            var running = true;
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                if (running) Working(L.F($"Moving your music: {FormatSize(p.Done)} of {FormatSize(p.Total)}"), p.Total > 0 ? p.Done / (double)p.Total : 1, cts.Cancel, L.T("Click to cancel"));
            });
            await StoragePlace.CopyAsync(dir, progress, cts.Token);
            running = false;
            WorkDone(L.T("Moved. Yesify starts again to use the new folder"));
            await Task.Delay(1800);
            RestartForUpdateRequested?.Invoke(); // (the song goes on where it was)
        }
        catch (OperationCanceledException)
        {
            WorkCancelled();
            Note(L.T("Nothing was moved"));
        }
        catch (Exception e) { Fail(L.T("Couldn't move your music, so it stays where it was"), e, "storage"); }
        finally { IsMovingStorage = false; }
    }
}
