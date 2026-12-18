// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Yesify.Services;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Owns everything that outlives the windows: the view model (and with it the player and queue) and the
/// tray icon. The full window and the miniplayer are created on demand and thrown away when closed;
/// with both closed, only the audio keeps running and memory is trimmed.
/// </summary>
public partial class App : Application
{
    private Mutex? _singleInstance;
    private MainViewModel? _vm;
    private LookController? _look;
    private MemoryCare? _memory;
    private MediaSession? _media;
    private DiscordPresence? _discord;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private MiniPlayerWindow? _mini;
    private DispatcherTimer? _trimTimer;
    // Memory upkeep, see Maintain().
    private DispatcherTimer? _maintenance;
    private long _lastTrimTicks;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);


        // `Yesify.exe --exit` asks a running Yesify to save and quit (used by the launcher before updating).
        if (e.Args.Contains("--exit"))
        {
            var running = TrayIcon.FindWindow(null, TrayIcon.WindowTitle);
            if (running != IntPtr.Zero) TrayIcon.PostMessage(running, TrayIcon.WM_EXIT_REQUEST, IntPtr.Zero, IntPtr.Zero);
            Shutdown();
            return;
        }

        // `--updated <pid>`: started by the updater, which is still saving and quitting. Wait for it to be
        // gone (it holds the single-instance lock), then clear away the files it left behind.
        var args = e.Args.ToList();
        Updater.Simulate = args.Remove("--simulate-update");
        var updatedFrom = args.IndexOf("--updated");
        if (updatedFrom >= 0)
        {
            if (updatedFrom + 1 < args.Count && int.TryParse(args[updatedFrom + 1], out var pid))
            {
                try { using var old = System.Diagnostics.Process.GetProcessById(pid); old.WaitForExit(20_000); }
                catch { /* already gone */ }
                args.RemoveAt(updatedFrom + 1);
            }
            args.RemoveAt(updatedFrom);
        }

        // One Yesify at a time: a second launch just brings the running one forward.
        _singleInstance = new Mutex(true, TrayIcon.InstanceName, out var isFirst);
        if (!isFirst)
        {
            var host = TrayIcon.FindWindow(null, TrayIcon.WindowTitle);
            if (host != IntPtr.Zero)
            {
                AllowSetForegroundWindow(-1); // ASFW_ANY: let the running instance take focus
                TrayIcon.PostMessage(host, TrayIcon.WM_SHOW_REQUEST, IntPtr.Zero, IntPtr.Zero);
            }
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        // An update that's ready but didn't go in when Yesify last closed goes in now.
        if (Updater.PutInAtStart() is { } newer)
        {
            _singleInstance.ReleaseMutex();
            _singleInstance.Dispose();
            _singleInstance = null;
            Updater.Start(newer, args);
            Shutdown();
            return;
        }

        L.Use(Storage.Load<Settings>(MainViewModel.SettingsFile).Language); // before anything says a word
        Speak();
        StoragePlace.Finish(); // the songs were moved to another folder: done before anything reads the lists of them

        // The local diagnostic log (Services/Log.cs): crashes, and what the worker threads are doing.
        Log.Info("app", $"started {System.Reflection.Assembly.GetExecutingAssembly().GetName().Version} on {Environment.OSVersion.VersionString}");
        Log.WatchThreads();
        // Start enough shared workers at once for a burst (a page of covers, a song opening): by default .NET
        // adds about one a second past the number of cores, so a burst of waiting jobs took minutes to clear
        // and covers and songs stalled together. Workers are only made when needed and retire when idle.
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 64), io);
        DispatcherUnhandledException += (_, ev) => { Log.Crash("ui", ev.Exception); Log.Flush(); };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => { if (ev.ExceptionObject is Exception ex) Log.Crash("app", ex); Log.Flush(); };
        TaskScheduler.UnobservedTaskException += (_, ev) => Log.Warn("task", "unobserved: " + Log.Describe(ev.Exception));

        _vm = new MainViewModel();
        // Liking a song, wherever its heart is (a row, the player bar, cinema, the miniplayer): the heart pops.
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Button), System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            // (Before the click's command runs: the song isn't liked yet.)
            if (s is System.Windows.Controls.Button { CommandParameter: Models.Track { IsLiked: false } } heart && _vm is { } vm && ReferenceEquals(heart.Command, vm.ToggleLikeCommand))
                Press.Pop(heart);
        }));
        AudioPlaying = () => _vm.IsAudioPlaying || _vm.IsResolving; // or the next song is on its way
        _look = new LookController(_vm, Resources);
        _vm.MiniPlayerRequested += ShowMiniPlayer;
        _vm.MiniRebuildRequested += () => Dispatcher.BeginInvoke(RebuildMiniPlayer);
        _vm.FullPlayerRequested += ShowMainWindow;
        _tray = new TrayIcon { IsPlaying = () => _vm.IsAudioPlaying };
        _tray.ShowRequested += ShowMainWindow;
        _tray.MiniPlayerRequested += ShowMiniPlayer;
        _tray.PlayPauseRequested += () => _vm.TogglePlayCommand.Execute(null);
        _tray.NextRequested += () => _vm.NextCommand.Execute(null);
        _tray.PreviousRequested += () => _vm.PreviousCommand.Execute(null);
        _tray.ExitRequested += ExitApp;
        // Shortcuts that work while another app is in front.
        _tray.HotkeyPressed += id => _vm.RunAction(id);
        _vm.HotkeysChanged += RegisterHotkeys;
        RegisterHotkeys();
        _vm.WindowAction += what =>
        {
            if (what == "show") ShowOrHide();
        };
        _vm.LanguageChanged += SpeakAgain;
        // What's playing shows in Windows' media flyout (and to apps that read media sessions).
        _media = MediaSession.TryCreate(_tray.Handle, _vm);
        _discord = new DiscordPresence(_vm);
        // New music from an artist you follow, while nobody's looking at the window.
        _vm.NewMusicFound += line => { if (_window is not { IsActive: true }) _tray?.ShowBalloon(L.T("New music"), line); };
        _vm.PropertyChanged += (_, a) =>
        {
            if (a.PropertyName == nameof(MainViewModel.CurrentTrack)) UpdateTooltip();
        };
        SessionEnding += (_, _) => ExitApp();

        // `--tray` starts without a window (e.g. for autostart); the rest is a search or link to open.
        var playOn = args.Remove("--play-on");
        var trayOnly = args.Remove("--tray");
        if (!trayOnly) ShowMainWindow();
        else AfterWindowClosed(); // same background mode as after closing the window
        StartMaintenance();
        _memory = new MemoryCare(_vm, () => (Window?)_window ?? _mini);

        // A newer Yesify on GitHub? It never goes in on its own while Yesify runs.
        _vm.RestartForUpdateRequested += () => { _restart = true; _playOn = _vm.IsAudioPlaying; ExitApp(); };
        Task.Run(Updater.CleanUpAfterUpdate);
        _ = _vm.StartUpdatesAsync();
        if (playOn) _vm.TogglePlayCommand.Execute(null); // the song that played when it restarted

        // `Yesify.exe <search or link>` opens straight to it.
        if (args.Count > 0)
        {
            _vm.SearchText = string.Join(" ", args);
            _ = _vm.SearchCommand.ExecuteAsync(null);
        }
    }

    private void RegisterHotkeys()
    {
        foreach (var (id, _, works) in _tray!.SetHotkeys(_vm!.EverywhereShortcuts)) _vm.ShortcutTaken(id, !works);
    }

    // ---------------------------------------------------------------- windows

    /// <summary>The "Show or hide Yesify" shortcut.</summary>
    private void ShowOrHide()
    {
        if (_window is { IsActive: true, WindowState: not WindowState.Minimized }) _window.WindowState = WindowState.Minimized;
        else ShowMainWindow();
    }

    private bool _miniByItself; // it opened because the window was minimized

    /// <summary>Settings, Miniplayer: it can stand in for the window while that's minimized.</summary>
    private void OnMainWindowState()
    {
        if (_window == null || _exiting) return;
        if (_window.WindowState == WindowState.Minimized)
        {
            if (!_vm!.MiniAuto || _mini != null || _vm.CurrentTrack == null) return;
            ShowMiniPlayer(activate: false);
            _miniByItself = true;
        }
        else if (_miniByItself)
        {
            _miniByItself = false;
            _mini?.Close();
        }
    }

    /// <summary>Opens (or focuses) the full player.</summary>
    private void ShowMainWindow()
    {
        if (_vm == null || _exiting) return;
        _trimTimer?.Stop();

        if (_window == null)
        {
            if (_look != null) _look.Active = true;
            _window = new MainWindow(_vm);
            _window.Closed += (w, _) => { if (w == _window) OnMainWindowClosed(); }; // (not one that was replaced)
            _window.StateChanged += (_, _) => OnMainWindowState();
            _window.Show();
            UpdateUiVisible();
        }
        if (_window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(_window); // maximized again, if it was
        _window.Activate();
    }

    /// <summary>The few texts in App.xaml.</summary>
    private void Speak()
    {
        Resources["TipExplicit"] = L.T("Explicit");
        Resources["TipLike"] = L.T("Add to Liked Songs");
        Resources["TipUnlike"] = L.T("Remove from Liked Songs");
    }

    /// <summary>Another language: a window reads its texts when it's made, so new ones take the place of those that are open.</summary>
    private void SpeakAgain()
    {
        Speak();
        UpdateTooltip();
        if (_window is { } old)
        {
            old.RememberPlace();
            _window = null;
            ShowMainWindow();
            _window!.ContentRendered += (_, _) => old.Close(); // once the new one covers it
        }
        if (_mini is { } mini)
        {
            mini.RememberPlace();
            _mini = null;
            ShowMiniPlayer(activate: false);
            mini.Close();
        }
    }

    /// <summary>A new miniplayer takes the open one's place, where it was (it changed between see-through and not).</summary>
    private void RebuildMiniPlayer()
    {
        if (_mini is not { } old || _mini.AllowsTransparency == _vm?.MiniSeeThrough) return;
        var byItself = _miniByItself;
        old.RememberPlace();
        _mini = null;
        ShowMiniPlayer(activate: false);
        _miniByItself = byItself;
        old.Close();
    }

    /// <summary>Opens (or focuses) the miniplayer; the full window stays as it is.</summary>
    private void ShowMiniPlayer() => ShowMiniPlayer(activate: true);

    private void ShowMiniPlayer(bool activate)
    {
        if (_vm == null || _exiting) return;
        _trimTimer?.Stop();

        if (_mini == null)
        {
            if (_look != null) _look.Active = true;
            _mini = new MiniPlayerWindow(_vm) { ShowActivated = activate };
            _mini.Closed += (w, _) => { if (w == _mini) OnMiniPlayerClosed(); };
            _mini.Show();
            UpdateUiVisible();
        }
        _miniByItself = false; // asked for: it stays
        if (activate) _mini.Activate();
    }

    private void OnMainWindowClosed()
    {
        _window = null;
        if (_exiting) return;
        // The full window held all the covers; drop them even if the miniplayer stays open.
        AsyncImage.ClearCache();
        AfterWindowClosed();
    }

    private void OnMiniPlayerClosed()
    {
        _mini = null;
        if (_exiting) return;
        AfterWindowClosed();
    }

    private void AfterWindowClosed()
    {
        UpdateUiVisible();
        if (_window == null && _mini == null && _vm!.ConsumeTrayHint())
            _tray?.ShowBalloon(L.T("Yesify is still playing"), L.T("Click the tray icon to open it again. Right-click it to exit."));

        // Trim once the window is really gone, and again after finalizers have released images and handles.
        Dispatcher.BeginInvoke(TrimMemory, DispatcherPriority.ApplicationIdle);
        _trimTimer?.Stop();
        _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer?.Stop();
            TrimMemory();
        };
        _trimTimer.Start();
    }

    /// <summary>
    /// Most of what Yesify touches is needed only once (starting up, loading a view) and would otherwise
    /// stay counted against it. Every 15 s with no window open and no music playing, trim once a minute. Anything needed again comes back from RAM cheaply. While a window is open,
    /// <see cref="MemoryCare"/> picks the moments.
    /// </summary>
    private void StartMaintenance()
    {
        _maintenance = new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Background, (_, _) => Maintain(), Dispatcher);
        _maintenance.Start();
    }

    private void Maintain()
    {
        if (_vm == null) return;
        var now = Environment.TickCount64;
        if (_window == null && _mini == null && !AudioPlaying())
        {
            if (now - _lastTrimTicks >= 60_000)
            {
                SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
                _lastTrimTicks = now;
            }
        }
    }

    /// <summary>UI refresh only runs while some window shows it.</summary>
    private void UpdateUiVisible()
    {
        var open = _window != null || _mini != null;
        if (_look != null) _look.Active = open;
        _vm?.SetUiVisible(open);
    }

    private void UpdateTooltip()
    {
        var t = _vm?.CurrentTrack;
        _tray?.SetTooltip(t == null ? "Yesify" : $"Yesify · {t.Title} - {t.Artist}");
    }

    // ---------------------------------------------------------------- exit

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _mini?.Close();
        _window?.Close();
        _media?.Dispose();
        _discord?.Dispose();
        _vm?.Dispose();
        _tray?.Dispose();
        Shutdown();
    }

    private bool _restart, _playOn; // after an update

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("app", "exit");
        _tray?.Dispose();
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        // Last of all: an update that's ready goes in. (No view model: this was only a second launch.)
        if (_vm != null && (_restart || Updater.IsReady))
        {
            var start = Environment.ProcessPath;
            try { start = Updater.PutIn(); }
            catch (Exception x) { Log.Error("update", "couldn't put the update in", x); }
            try { if (_restart && start != null) Updater.Start(start, _playOn ? ["--play-on"] : []); }
            catch (Exception x) { Log.Error("update", "couldn't start again", x); }
        }
        Log.Flush();
        base.OnExit(e);
    }

    /// <summary>
    /// Whether a song is playing. Nothing is given back to Windows then: a game short of memory took the pages
    /// for good, and the music stuttered while they came back from disk. What's left behind is still collected,
    /// in the background. It's all given back once the music pauses (see <see cref="Maintain"/>).
    /// </summary>
    internal static Func<bool> AudioPlaying = () => false;

    /// <summary>Returns freed memory to Windows: compact the GC heaps, then trim the working set.</summary>
    internal static void TrimMemory()
    {
        if (AudioPlaying())
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
            return;
        }
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    /// <summary>
    /// The sleep screen's: with no music, everything goes back (<see cref="TrimMemory"/>). With music, what's no
    /// longer used is collected and handed back to Windows, but the working set isn't emptied: paging the player's
    /// memory back in stutters on a busy PC. The collection holds every thread still for some 30 ms; the sound is
    /// queued 240 ms ahead, so it plays on.
    /// </summary>
    internal static void ReleaseAsleep()
    {
        if (!AudioPlaying())
        {
            TrimMemory();
            return;
        }
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>Gives back pages the app isn't touching (no garbage collection): cheap enough to repeat.</summary>
    internal static void TrimWorkingSet()
    {
        if (!AudioPlaying()) SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}
