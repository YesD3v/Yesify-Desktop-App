// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// Keeps the open window's memory down without ever being seen or felt:
/// <list type="bullet">
/// <item><b>On screen</b>: once nothing has been touched for a while, what the last pages and songs left behind
/// is collected in the background (music and animations carry on) and, with no music playing, memory Yesify
/// isn't using goes back to Windows. Once per quiet spell.</item>
/// <item><b>Out of sight</b> (minimized, or another window such as a game covers it): everything that can be
/// given back is, like when only the tray icon is left (but not while music plays: it would stutter).</item>
/// </list>
/// With no window at all App looks after it (App.Maintain); the sleep screen does its own (MainWindow.Idle.cs).
/// </summary>
internal sealed class MemoryCare
{
    private const long QuietMs = 10_000;       // untouched this long counts as quiet
    private const long BetweenMs = 45_000;     // at most this often on screen
    private const long OutOfSightMs = 60_000;  // out of sight, again this often

    private readonly Func<Window?> _window;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
    private long _touchedAt = Environment.TickCount64;
    private bool _touched = true;
    private long _tidiedAt = -BetweenMs;
    private long _hiddenTrimAt;
    private bool _hidden;

    public MemoryCare(MainViewModel vm, Func<Window?> window)
    {
        _window = window;
        InputManager.Current.PreProcessInput += (_, _) => Touch();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.CurrentTrack) or nameof(MainViewModel.CurrentView) or nameof(MainViewModel.IsLoading)
                or nameof(MainViewModel.IsHomeBuilding)) Touch();
        };
        _timer.Tick += (_, _) => Look();
        _timer.Start();
    }

    private void Touch()
    {
        _touchedAt = Environment.TickCount64;
        _touched = true;
    }

    private void Look()
    {
        if (_window() is not { } window) return;
        var now = Environment.TickCount64;
        if (IsOutOfSight(window))
        {
            if (!_hidden)
            {
                // Seen twice in a row before anything's done: not for a window that's only passing by.
                _hidden = true;
                _hiddenTrimAt = 0;
                return;
            }
            if (_hiddenTrimAt == 0) App.TrimMemory();
            else if (now - _hiddenTrimAt >= OutOfSightMs) App.TrimWorkingSet();
            else return;
            _hiddenTrimAt = now;
            return;
        }
        _hidden = false;
        if (!_touched || now - _touchedAt < QuietMs || now - _tidiedAt < BetweenMs) return;
        _touched = false;
        _tidiedAt = now;
        _ = Task.Run(TidyAsync);
    }

    /// <summary>The unfelt kind: the collector works alongside everything else, and unused memory is let go of a little at a time.</summary>
    internal static async Task TidyAsync()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
        await Task.Delay(2000); // for it to be done
        if (App.AudioPlaying()) return; // the music needs its memory where it is
        var done = new TaskCompletionSource();
        new Thread(() =>
        {
            try { LetGo(); }
            finally { done.SetResult(); }
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        await done.Task;
    }

    /// <summary>
    /// Takes every page out of the working set, a megabyte at a time. The ones in use come straight back (they're
    /// still in RAM, so that costs next to nothing); the rest are Windows' to give to something else. Done in
    /// one go it would hold up a frame or two while everything in use comes back at once.
    /// </summary>
    private static void LetGo()
    {
        const nuint slice = 1024 * 1024;
        nuint at = 0;
        nuint since = 0;
        while (VirtualQuery(at, out var r, (nuint)Marshal.SizeOf<Region>()) != 0)
        {
            var next = r.Base + r.Size;
            if (next <= at) break;
            at = next;
            // In use, readable, and not the graphics driver's own.
            if (r.State != 0x1000 || (r.Protect & (0x01 | 0x100 | 0x400)) != 0) continue;
            for (nuint from = 0; from < r.Size; from += slice)
            {
                var size = r.Size - from < slice ? r.Size - from : slice;
                VirtualUnlock(r.Base + from, size); // on pages that aren't locked: out of the working set
                since += size;
                if (since < slice) continue;
                since = 0;
                Thread.Sleep(1);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Region { public nuint Base, AllocBase; public uint AllocProtect; public ushort Partition; public nuint Size; public uint State, Protect, Type; }

    [DllImport("kernel32.dll")] private static extern nuint VirtualQuery(nuint address, out Region r, nuint size);
    [DllImport("kernel32.dll")] private static extern bool VirtualUnlock(nuint address, nuint size);

    // ---------------------------------------------------------------- is it in sight?

    private static bool IsOutOfSight(Window window)
    {
        if (window.WindowState == WindowState.Minimized) return true;
        if (window.IsActive) return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return false;
        // Five points across it: if another window is in front at every one, it's covered.
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        foreach (var (x, y) in new[] { (0.5, 0.5), (0.1, 0.1), (0.9, 0.1), (0.1, 0.9), (0.9, 0.9) })
        {
            var at = WindowFromPoint(new Spot { X = r.Left + (int)(w * x), Y = r.Top + (int)(h * y) });
            if (at == IntPtr.Zero || GetAncestor(at, 2 /* root */) == hwnd) return false;
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Spot { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Spot at);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint kind);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Box rect);
}
