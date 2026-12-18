// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;

namespace Yesify.Services;

/// <summary>
/// Keeps the music going whatever else the PC is doing. With the window closed or asleep, Windows sees a
/// program nobody's using: a game short of memory gets Yesify's, and reading it back from disk in the middle
/// of a song is heard as stutter. So while music plays, Yesify keeps a minimum of memory that can't be taken
/// and isn't slowed down to save power; paused, all of it is up for grabs again.
/// </summary>
internal static class AudioGuard
{
    private const nint KeepBytes = 96 * 1024 * 1024;
    private static readonly object Gate = new();
    private static bool _on;

    /// <summary>Whether the minimum is in force (false too if Windows didn't allow it).</summary>
    public static bool IsHolding { get; private set; }

    public static void Set(bool playing)
    {
        lock (Gate)
        {
            if (_on == playing) return;
            _on = playing;
            try
            {
                NoPowerSaving(playing);
                IsHolding = playing && AllowMinimum() && SetProcessWorkingSetSizeEx(GetCurrentProcess(), KeepBytes, KeepBytes * 8, HardMinimum | SoftMaximum);
                if (!playing) SetProcessWorkingSetSizeEx(GetCurrentProcess(), 200 * 1024, KeepBytes * 8, SoftMinimum | SoftMaximum); // nothing reserved
            }
            catch (Exception e) { Log.Info("audio", $"couldn't reserve memory for playback: {Log.Describe(e)}"); }
        }
    }

    /// <summary>The audio thread goes before everything else of ours (and a game's background work).</summary>
    public static void OnAudioThread()
    {
        var me = Thread.CurrentThread;
        if (me.Priority != ThreadPriority.Highest) me.Priority = ThreadPriority.Highest;
    }

    private static void NoPowerSaving(bool on)
    {
        // Control: which savings we decide on (slower cores, coarser timers). State 0: neither of them.
        var state = new Throttling { Version = 1, Control = on ? 0x1u | 0x4u : 0, State = 0 };
        SetProcessInformation(GetCurrentProcess(), 4 /* power throttling */, ref state, Marshal.SizeOf<Throttling>());
    }

    private static bool? _allowed;

    /// <summary>Every user may reserve memory, but a program has to switch that right on first.</summary>
    private static bool AllowMinimum()
    {
        if (_allowed is { } known) return known;
        _allowed = false;
        if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x8, out var token)) return false;
        try
        {
            var p = new Privilege { Count = 1, Attributes = 2 /* enabled */ };
            if (!LookupPrivilegeValue(null, "SeIncreaseWorkingSetPrivilege", out p.Luid)) return false;
            _allowed = AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
        }
        finally { CloseHandle(token); }
        return _allowed.Value;
    }

    private const uint HardMinimum = 1, SoftMinimum = 2, SoftMaximum = 8;

    [StructLayout(LayoutKind.Sequential)] private struct Throttling { public uint Version, Control, State; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct Privilege { public uint Count; public long Luid; public uint Attributes; }
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessWorkingSetSizeEx(IntPtr process, nint min, nint max, uint flags);
    [DllImport("kernel32.dll")] private static extern bool SetProcessInformation(IntPtr process, int kind, ref Throttling state, int size);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref Privilege state, int size, IntPtr previous, IntPtr needed);
}
