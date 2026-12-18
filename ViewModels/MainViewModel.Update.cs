// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>Where an update is.</summary>
public enum UpdateStep
{
    /// <summary>There's none, or it was skipped.</summary>
    None,
    Found,
    /// <summary>Downloading (or building, for a copy made from source).</summary>
    Getting,
    Paused,
    /// <summary>The connection is gone; it carries on by itself.</summary>
    Waiting,
    Checking,
    /// <summary>It goes in the next time Yesify starts, or now.</summary>
    Ready,
    /// <summary>It has gone in: what's new in the version that's running.</summary>
    Installed,
}

/// <summary>
/// Updates (see <see cref="Updater"/>). Yesify looks for a newer version when it starts and every few hours.
/// Getting it goes on behind whatever you do and can be paused, like a song's download. Nothing restarts unless
/// you say so: a finished update goes in the next time Yesify starts.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Close, put the update in and start again.</summary>
    public event Action? RestartForUpdateRequested;

    [ObservableProperty] private UpdateInfo? _availableUpdate;
    [ObservableProperty] private bool _isUpdateScreenOpen;
    [ObservableProperty] private UpdateStep _updateStep;
    [ObservableProperty] private double? _updateFraction;
    [ObservableProperty] private string _updateDetail = "";
    [ObservableProperty] private string? _updateError;
    /// <summary>What Settings says about it.</summary>
    [ObservableProperty] private string _updateStatus = L.T("Looks for a newer version when it starts, and every few hours");

    private CancellationTokenSource? _updateCts;
    private Task _updateWork = Task.CompletedTask;
    private bool _updateQuiet, _checkingUpdates; // quiet: started by itself, so no pill
    private Notice? _updating;
    private DispatcherTimer? _updateTimer;
    private DateTime _updatesChecked;

    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    partial void OnAvailableUpdateChanged(UpdateInfo? value) => UpdateChanged();
    partial void OnUpdateStepChanged(UpdateStep value) => UpdateChanged();
    partial void OnUpdateFractionChanged(double? value) => UpdateChanged();
    partial void OnUpdateDetailChanged(string value) => UpdateChanged();
    partial void OnUpdateErrorChanged(string? value) => UpdateChanged();
    partial void OnIsUpdateScreenOpenChanged(bool value) => ShowUpdatePill();

    private static readonly string[] FromUpdate =
    [
        nameof(ShowUpdateButton), nameof(IsUpdateWaiting), nameof(UpdateNavText), nameof(UpdateMark), nameof(UpdateDone), nameof(UpdatePart),
        nameof(UpdateLine), nameof(UpdateHint), nameof(UpdateMainText), nameof(UpdateOtherText), nameof(UpdateLinkText), nameof(UpdateCheckText),
    ];

    private void UpdateChanged()
    {
        foreach (var name in FromUpdate) OnPropertyChanged(name);
    }

    // ---------------------------------------------------------------- what it looks like

    private bool UpdateCanPause => AvailableUpdate?.Kind == UpdateKind.Release;

    public bool ShowUpdateButton => AvailableUpdate != null && UpdateStep is not (UpdateStep.None or UpdateStep.Installed);
    public bool IsUpdateWaiting => UpdateStep == UpdateStep.Found;
    public string VersionText => "Yesify " + Updater.Version;

    /// <summary>The mark's circle: it turns while the update comes in, and stands still when it doesn't.</summary>
    public DownloadState UpdateMark => UpdateStep switch
    {
        UpdateStep.Getting or UpdateStep.Checking => DownloadState.Busy,
        UpdateStep.Paused or UpdateStep.Waiting => DownloadState.Paused,
        _ => DownloadState.None,
    };
    public bool UpdateDone => UpdateStep is UpdateStep.Ready or UpdateStep.Installed;
    public double UpdatePart => UpdateStep is UpdateStep.Getting or UpdateStep.Paused or UpdateStep.Waiting && UpdateFraction is { } f ? f : double.NaN;

    /// <summary>The sidebar entry.</summary>
    public string UpdateNavText => UpdateStep switch
    {
        UpdateStep.Getting => UpdateFraction is { } f ? L.F($"Updating {f * 100:0}%") : L.T("Updating"),
        UpdateStep.Paused => L.T("Update paused"),
        UpdateStep.Waiting => L.T("No connection"),
        UpdateStep.Checking => L.T("Checking update"),
        UpdateStep.Ready => L.T("Restart to update"),
        _ => L.T("Update"),
    };

    /// <summary>Under the title: the facts about it, then how far along it is.</summary>
    public string UpdateLine => UpdateStep switch
    {
        UpdateStep.Found when AvailableUpdate is { } u => string.Join("  ·  ", Facts(u)),
        UpdateStep.Ready => L.T("Downloaded and checked"),
        UpdateStep.Installed => L.T("You're on it now"),
        _ => UpdateDetail,
    };

    private static IEnumerable<string> Facts(UpdateInfo u)
    {
        yield return u.Kind == UpdateKind.Release ? L.F($"Released {Ago(u.PublishedAt)}") : L.F($"Pushed {Ago(u.PublishedAt)}");
        if (u.SizeBytes > 0) yield return Updater.FormatMb(u.SizeBytes);
        if (Updater.Simulate) yield return "Simulation";
        else if (u.Kind != UpdateKind.Release) yield return L.T("Rebuilt from source here");
        else if (u.CommitCount > 1) yield return L.F($"{u.CommitCount} versions since yours");
    }

    public string? UpdateHint => UpdateStep switch
    {
        UpdateStep.Found => L.T("Your library, playlists and settings stay as they are."),
        UpdateStep.Getting or UpdateStep.Paused or UpdateStep.Waiting or UpdateStep.Checking =>
            UpdateCanPause ? L.T("Hide this and keep listening. If it's cut off, it picks up where it was.") : L.T("Hide this and keep listening."),
        UpdateStep.Ready => L.T("It goes in the next time Yesify starts. Restart now and your song carries on."),
        _ => null,
    };

    public string? UpdateMainText => UpdateStep switch
    {
        UpdateStep.Found => UpdateError != null ? L.T("Try again") : UpdateCanPause ? L.T("Download") : L.T("Pull and rebuild"),
        UpdateStep.Getting or UpdateStep.Waiting => UpdateCanPause ? L.T("Pause") : null,
        UpdateStep.Paused => L.T("Carry on"),
        UpdateStep.Ready => L.T("Restart now"),
        UpdateStep.Installed => L.T("Close"),
        _ => null,
    };
    public string? UpdateOtherText => UpdateStep switch
    {
        UpdateStep.Found => L.T("Not now"),
        UpdateStep.Ready => L.T("Later"),
        UpdateStep.None or UpdateStep.Installed => null,
        _ => L.T("Hide"),
    };
    public string? UpdateLinkText => UpdateStep switch
    {
        UpdateStep.Found => L.T("Skip this version"),
        UpdateStep.Getting or UpdateStep.Paused or UpdateStep.Waiting => L.T("Cancel"),
        _ => null,
    };

    /// <summary>The button in Settings.</summary>
    public string UpdateCheckText => ShowUpdateButton ? L.T("Open") : L.T("Check now");

    /// <summary>Settings: get new versions without asking; they still only go in at a start.</summary>
    public bool UpdatesAuto
    {
        get => _settings.UpdatesAuto;
        set
        {
            if (_settings.UpdatesAuto == value) return;
            _settings.UpdatesAuto = value;
            SaveSettings();
            OnPropertyChanged();
            if (value && UpdateStep == UpdateStep.Found) GetUpdate(quietly: true);
        }
    }

    /// <summary>While the screen is closed, the pill says how it's going.</summary>
    private void ShowUpdatePill()
    {
        var going = UpdateStep is UpdateStep.Getting or UpdateStep.Waiting or UpdateStep.Checking;
        _updating = going && !_updateQuiet && !IsUpdateScreenOpen
            ? new Notice(_updating?.Id ?? ++_noticeId, NoticeKind.Busy,
                UpdateStep == UpdateStep.Waiting ? L.T("Update: waiting for a connection") : UpdateStep == UpdateStep.Checking ? L.T("Checking the update")
                    : UpdateFraction is { } f ? L.F($"Downloading the update {f * 100:0}%") : L.T("Getting the update"),
                UpdateFraction, ShowUpdate, L.T("See the details"))
            : null;
        ShowNotice();
    }

    // ---------------------------------------------------------------- looking for one

    /// <summary>Called by the app once it's up.</summary>
    public async Task StartUpdatesAsync()
    {
        Updater.GiveWay = () => IsResolving;
        if (Updater.TakeUpdated() is { } now)
        {
            AvailableUpdate = now;
            UpdateStep = UpdateStep.Installed;
            Offer(L.F($"{now.Title} is in"), ShowUpdate, L.T("See what's new"));
        }
        _updateTimer = new DispatcherTimer(TimeSpan.FromMinutes(30), DispatcherPriority.Background,
            (_, _) => { if (DateTime.UtcNow - _updatesChecked > TimeSpan.FromHours(6)) _ = CheckForUpdatesAsync(); }, Dispatcher.CurrentDispatcher);
        _updateTimer.Start();
        await Task.Delay(TimeSpan.FromSeconds(3)); // out of the way of starting up
        await CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync(bool asked = false)
    {
        if (_checkingUpdates || UpdateStep is UpdateStep.Getting or UpdateStep.Paused or UpdateStep.Waiting or UpdateStep.Checking or UpdateStep.Ready) return;
        _checkingUpdates = true;
        if (asked) UpdateStatus = L.T("Looking for a newer version");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var update = await Updater.CheckAsync(cts.Token);
            _updatesChecked = DateTime.UtcNow;
            if (update == null)
            {
                UpdateStatus = L.F($"You have the newest version. Checked at {DateTime.Now.ToString("t")}");
                return;
            }
            if (!asked && _settings.SkippedUpdate == KeyOf(update))
            {
                UpdateStatus = L.F($"{update.Title} is out. You skipped it");
                return;
            }
            UpdateStatus = L.F($"{update.Title} is out");
            if (UpdateStep == UpdateStep.Found && AvailableUpdate?.PublishedAt == update.PublishedAt)
            {
                if (asked) ShowUpdate();
                return;
            }
            AvailableUpdate = update;
            UpdateError = null;
            UpdateFraction = null;

            // Part of it (or all) may be here from last time.
            var kept = Updater.Kept is { } k && k.Update.PublishedAt == update.PublishedAt ? k : null;
            if (kept != null && Updater.IsReady) UpdateStep = UpdateStep.Ready;
            else if (kept is { Paused: true })
            {
                UpdateFraction = Updater.PartThere(update);
                UpdateDetail = PausedText();
                UpdateStep = UpdateStep.Paused;
            }
            else
            {
                UpdateStep = UpdateStep.Found;
                if (kept != null || UpdatesAuto) GetUpdate(quietly: true);
                else if (!asked) Offer(L.F($"{update.Title} is out"), ShowUpdate, L.T("See what's new"));
            }
            if (asked) ShowUpdate();
        }
        catch (Exception e)
        {
            // Offline, GitHub's rate limit, ...: the timer tries again.
            if (!asked) return;
            UpdateStatus = L.T("Couldn't reach GitHub");
            Fail(L.T("Couldn't look for updates"), e, "update");
        }
        finally { _checkingUpdates = false; }
    }

    private static string KeyOf(UpdateInfo u) => u.PublishedAt.ToString("O");

    /// <summary>For the test harness: shows the update screen with the given update.</summary>
    internal void OfferUpdate(UpdateInfo update)
    {
        (AvailableUpdate, UpdateError, UpdateStep) = (update, null, UpdateStep.Found);
        IsUpdateScreenOpen = true;
    }

    // ---------------------------------------------------------------- the buttons

    [RelayCommand]
    private void ShowUpdate()
    {
        if (AvailableUpdate == null) return;
        IsCinema = false;
        IsUpdateScreenOpen = true;
        IsSettingsOpen = IsSearchOpen = false;
    }

    [RelayCommand] private void DismissUpdate() => IsUpdateScreenOpen = false; // whatever is going on goes on

    /// <summary>Settings: look for one now, or open the one there is.</summary>
    [RelayCommand]
    private async Task CheckNow()
    {
        if (ShowUpdateButton) ShowUpdate();
        else await CheckForUpdatesAsync(asked: true);
    }

    /// <summary>The main button, and the mark itself: download, pause, carry on, restart.</summary>
    [RelayCommand]
    private void UpdateMain()
    {
        switch (UpdateStep)
        {
            case UpdateStep.Found or UpdateStep.Paused: GetUpdate(); break;
            case UpdateStep.Getting or UpdateStep.Waiting when UpdateCanPause: PauseUpdate(); break;
            case UpdateStep.Ready: RestartForUpdateRequested?.Invoke(); break;
            case UpdateStep.Installed: DismissUpdate(); break;
        }
    }

    [RelayCommand]
    private async Task UpdateLink()
    {
        if (UpdateStep == UpdateStep.Found)
        {
            if (AvailableUpdate is not { } update) return;
            _settings.SkippedUpdate = KeyOf(update);
            SaveSettings();
            UpdateStatus = L.F($"{update.Title} is out. You skipped it");
            IsUpdateScreenOpen = false;
            UpdateStep = UpdateStep.None;
            return;
        }
        // Called off: what's there of it goes, once it has let go of it.
        var cts = _updateCts;
        _updateCts = null;
        UpdateStep = UpdateStep.Found;
        UpdateFraction = null;
        ShowUpdatePill();
        cts?.Cancel();
        await _updateWork;
        if (_updateCts == null) Updater.Discard();
    }

    private void PauseUpdate()
    {
        var cts = _updateCts;
        _updateCts = null;
        UpdateDetail = PausedText();
        UpdateStep = UpdateStep.Paused;
        Updater.SetPaused(true);
        cts?.Cancel();
        ShowUpdatePill();
    }

    private string PausedText() => UpdateFraction is { } f && AvailableUpdate is { SizeBytes: > 0 } u
        ? L.F($"Paused at {Updater.FormatMb((long)(f * u.SizeBytes))} of {Updater.FormatMb(u.SizeBytes)}") : L.T("Paused");

    private void GetUpdate(bool quietly = false)
    {
        if (AvailableUpdate is not { } update || _updateCts != null) return;
        _updateQuiet = quietly;
        UpdateError = null;
        UpdateDetail = L.T("Getting ready");
        UpdateStep = UpdateStep.Getting;
        ShowUpdatePill();
        _updateWork = GetUpdateAsync(update, _updateWork, _updateCts = new CancellationTokenSource());
    }

    private async Task GetUpdateAsync(UpdateInfo update, Task before, CancellationTokenSource cts)
    {
        await before; // one that was just paused still has the file open
        // The PC stays awake (the screen doesn't) while it comes in.
        SetThreadExecutionState(EsContinuous | EsSystemRequired);
        var progress = new Progress<UpdateProgress>(p =>
        {
            if (_updateCts != cts) return; // a late report
            UpdateFraction = p.Fraction;
            UpdateDetail = update.Kind == UpdateKind.Release ? L.T(p.Detail) : Because(L.T(p.Stage), L.T(p.Detail));
            UpdateStep = p.Stage switch { "Waiting" => UpdateStep.Waiting, "Checking" => UpdateStep.Checking, _ => UpdateStep.Getting };
            ShowUpdatePill();
        });
        try
        {
            cts.Token.ThrowIfCancellationRequested();
            await Updater.PrepareAsync(update, progress, cts.Token);
            if (cts.IsCancellationRequested) return;
            var pill = _updating?.Id ?? ++_noticeId;
            UpdateStep = UpdateStep.Ready;
            UpdateStatus = L.F($"{update.Title} goes in the next time Yesify starts");
            _updating = null;
            if (!IsUpdateScreenOpen) Flash(new Notice(pill, NoticeKind.Done, L.T("Update ready"), Click: ShowUpdate, Tip: L.T("Restart now, or let it go in next time")), 6);
        }
        catch (Exception) when (cts.IsCancellationRequested) { } // paused or called off, and that's been said
        catch (Exception e)
        {
            UpdateStep = UpdateStep.Found;
            UpdateFraction = null;
            UpdateError = e is System.Net.Http.HttpRequestException ? L.T("GitHub didn't give out the update. Try again in a moment.") : e.Message;
            _updating = null;
            if (IsUpdateScreenOpen) Log.Error("update", "couldn't get the update", e);
            else Fail(L.T("Couldn't get the update"), e, "update");
        }
        finally
        {
            SetThreadExecutionState(EsContinuous);
            if (_updateCts == cts) _updateCts = null;
            cts.Dispose();
        }
    }

    private static string Ago(DateTimeOffset when)
    {
        var span = DateTimeOffset.UtcNow - when;
        if (span < TimeSpan.FromHours(1)) return L.T("just now");
        if (span < TimeSpan.FromDays(1)) return L.F($"{(int)span.TotalHours} h ago");
        if (span < TimeSpan.FromDays(2)) return L.T("yesterday");
        if (span < TimeSpan.FromDays(30)) return L.F($"{(int)span.TotalDays} days ago");
        return L.F($"on {when.ToLocalTime():MMM d, yyyy}");
    }
}
