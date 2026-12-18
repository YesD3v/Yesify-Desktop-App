// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Yesify.Services;

/// <summary>Speakers or headphones music can play on. <see cref="Form"/> is what Windows says it is (see <see cref="AudioOutputs"/>).</summary>
public sealed record AudioOutput(string Id, string Name, int Form, bool IsDefault);

/// <summary>
/// The speakers and headphones this PC has, kept up to date as they come and go, and which of them Windows uses.
/// Events are raised on a worker thread.
/// </summary>
public static class AudioOutputs
{
    // Windows' EndpointFormFactor: 3 headphones, 5 headset, 8 optical, 9 a screen.
    private const int Optical = 8, Screen = 9;

    private static MMDeviceEnumerator? _devices;
    private static Watcher? _watcher;
    private static readonly object Gate = new();
    private static readonly object LookGate = new();
    private static string? _default, _before;
    private static long _changedAt;

    /// <summary>Those that can be played on now.</summary>
    public static IReadOnlyList<AudioOutput> All { get; private set; } = [];

    /// <summary>The list, or Windows' choice, changed.</summary>
    public static event Action? Changed;
    /// <summary>One went away (unplugged, switched off), and whether Windows was using it.</summary>
    public static event Action<AudioOutput, bool>? Lost;
    /// <summary>One came back.</summary>
    public static event Action<string>? Back;

    public static string? DefaultId { get { lock (Gate) return _default; } }

    /// <summary>A screen going to sleep takes its speakers with it: not the same as pulling out headphones.</summary>
    public static bool IsPersonal(AudioOutput o) => o.Form is not (Optical or Screen);

    /// <summary>Looks at what's there and starts listening for changes (off the UI thread: it asks Windows' audio service).</summary>
    public static void Start()
    {
        try
        {
            _devices = new MMDeviceEnumerator();
            lock (LookGate) Look();
            _devices.RegisterEndpointNotificationCallback(_watcher = new Watcher());
            Changed?.Invoke();
        }
        catch (Exception e) { Log.Warn("audio", $"can't watch the speakers: {Log.Describe(e)}"); }
    }

    private static void Look()
    {
        if (_devices is not { } devices) return;
        string? usual = null;
        try { using var d = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); usual = d.ID; } catch { /* none at all */ }
        var all = new List<AudioOutput>();
        foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (d)
            {
                var form = 10;
                try { form = Convert.ToInt32(d.Properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor].Value); } catch { /* not said */ }
                string name;
                try { name = d.FriendlyName; } catch { name = L.T("Speakers"); }
                all.Add(new AudioOutput(d.ID, name, form, d.ID == usual));
            }
        lock (Gate)
        {
            if (usual != _default) (_before, _default, _changedAt) = (_default, usual, Environment.TickCount64);
            All = all;
        }
    }

    // Windows tells these one at a time, and mustn't be asked anything back from inside: looked at on a worker.
    private static void Again() => Task.Run(() =>
    {
        try { lock (LookGate) Look(); } catch (Exception e) { Log.Info("audio", $"couldn't list the speakers: {Log.Describe(e)}"); }
        Changed?.Invoke();
    });

    private sealed class Watcher : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            if (newState != DeviceState.Active)
            {
                Gone(deviceId);
                return;
            }
            Again();
            Task.Run(() => Back?.Invoke(deviceId));
        }

        public void OnDeviceRemoved(string deviceId) => Gone(deviceId);
        public void OnDeviceAdded(string pwstrDeviceId) { }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow != DataFlow.Render || role != Role.Multimedia) return;
            lock (Gate)
                if (defaultDeviceId != _default) (_before, _default, _changedAt) = (_default, defaultDeviceId, Environment.TickCount64);
            Again();
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

        private static void Gone(string id)
        {
            AudioOutput? gone;
            bool used;
            lock (Gate)
            {
                gone = All.FirstOrDefault(o => o.Id == id);
                // Windows may already have moved on to other speakers, a moment ago.
                used = id == _default || id == _before && Environment.TickCount64 - _changedAt < 2500;
                All = All.Where(o => o.Id != id).ToList();
            }
            if (gone == null) return; // a microphone, or told twice
            Task.Run(() => Lost?.Invoke(gone, used));
            Again();
        }
    }

    /// <summary>The number the player's (older) sound interface knows an output by; -1 is whatever Windows uses.</summary>
    public static int NumberOf(string? id)
    {
        if (id == null) return -1;
        for (var i = waveOutGetNumDevs() - 1; i >= 0; i--)
        {
            if (waveOutMessage(i, 0x812 /* how long the id is */, out int size, 0) != 0 || size is <= 2 or > 2048) continue;
            var text = new char[size / 2];
            if (waveOutMessage(i, 0x811 /* the id */, text, size) == 0 && new string(text).TrimEnd('\0').Equals(id, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    [DllImport("winmm.dll")] private static extern int waveOutGetNumDevs();
    [DllImport("winmm.dll")] private static extern int waveOutMessage(nint device, int message, out int size, nint none);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveOutMessage(nint device, int message, [Out] char[] text, nint size);
}
