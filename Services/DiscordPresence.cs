// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yesify.Models;
using Yesify.ViewModels;

namespace Yesify.Services;

/// <summary>
/// Discord Rich Presence: "Listening to Yesify" with the song, the artist, a progress bar, and the album
/// cover with Yesify's icon in its corner. Talks to the Discord app over its local pipe (no SDK). If
/// Discord isn't running it quietly retries now and then. While paused, or with the setting off, the
/// status is cleared.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    private const string ClientId = "1563571555647234158";
    /// <summary>
    /// The app's icon on Discord's CDN. Its address contains a hash of the picture, so a new icon uploaded in
    /// the Discord developer portal gets a new address (the old one keeps showing the old picture). The
    /// current one is looked up at start (<see cref="LookUpIconAsync"/>); this is the fallback.
    /// </summary>
    private static string _icon = IconUrl("4976192bfc2e03c51ae8ea10248cca96");
    private static string Icon => _icon;

    private static string IconUrl(string hash) => $"https://cdn.discordapp.com/app-icons/{ClientId}/{hash}.png?size=256";

    /// <summary>Asks Discord for the app's current icon (public, no login), so icon changes show without an update.</summary>
    private async Task LookUpIconAsync()
    {
        try
        {
            using var http = Net.Client(10);
            var json = JsonNode.Parse(await http.GetStringAsync($"https://discord.com/api/v10/applications/{ClientId}/rpc", _cts.Token));
            if ((string?)json?["icon"] is { Length: > 0 } hash && IconUrl(hash) != _icon)
            {
                _icon = IconUrl(hash);
                Refresh(); // re-send the status with the new icon
            }
        }
        catch { /* offline or changed: keep the built-in icon */ }
    }
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(20);

    private readonly MainViewModel _vm;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly object _lock = new();
    private JsonNode? _activity;  // what Discord should show; null = nothing
    private bool _dirty;
    private Track? _track;

    private readonly string _pipePrefix;

    /// <param name="pipePrefix">Discord's pipe names (tests point this at a stand-in).</param>
    public DiscordPresence(MainViewModel vm, string pipePrefix = "discord-ipc-")
    {
        _vm = vm;
        _pipePrefix = pipePrefix;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.Seeked += Refresh;
        WatchTrack(_vm.CurrentTrack);
        _ = Task.Run(() => RunAsync(_cts.Token));
        _ = LookUpIconAsync();
    }

    // ---------------------------------------------------------------- following the player

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.CurrentTrack):
                WatchTrack(_vm.CurrentTrack);
                break;
            case nameof(MainViewModel.IsPlaying):
            case nameof(MainViewModel.DurationSeconds):
            case nameof(MainViewModel.Speed):
            case nameof(MainViewModel.ShowOnDiscord):
            case nameof(MainViewModel.DiscordShowSong):
            case nameof(MainViewModel.DiscordShowCover):
            case nameof(MainViewModel.DiscordShowProgress):
            case nameof(MainViewModel.DiscordShowAlbum):
            case nameof(MainViewModel.DiscordWhilePaused):
            case nameof(MainViewModel.DiscordButtons):
            case nameof(MainViewModel.DiscordStatus):
                Refresh();
                break;
        }
    }

    // Covers can arrive after the song starts (playlist covers load lazily), so follow ImageUrl too.
    private void WatchTrack(Track? track)
    {
        if (_track != null) _track.PropertyChanged -= OnTrackPropertyChanged;
        _track = track;
        if (track != null) track.PropertyChanged += OnTrackPropertyChanged;
        Refresh();
    }

    private void OnTrackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Track.ImageUrl)) Refresh();
    }

    private const string Home = "https://github.com/YesD3v/Yesify-Desktop-App";

    /// <summary>What Discord is told; null for nothing.</summary>
    internal static JsonObject? Activity(MainViewModel vm, Track? t, string icon)
    {
        if (!vm.ShowOnDiscord || t == null || !vm.IsPlaying && !vm.DiscordWhilePaused) return null;
        var duration = TimeSpan.FromSeconds(Math.Max(vm.DurationSeconds > 1 ? vm.DurationSeconds : 0, t.Duration.TotalSeconds));
        var song = vm.DiscordShowSong;
        // The cover would give the song away, so it only shows along with it.
        var cover = song && vm.DiscordShowCover && t.ImageUrl is { } img && img.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? img : null;
        var assets = new JsonObject { ["large_image"] = cover ?? icon };
        if (cover != null || !vm.IsPlaying)
        {
            // Yesify's icon in the corner of the cover.
            assets["small_image"] = icon;
            assets["small_text"] = vm.IsPlaying ? "Yesify" : "Paused";
        }
        if (song && vm.DiscordShowAlbum && t.Album != "YouTube" && Text(t.Album) is { } album) assets["large_text"] = album;
        else if (!song) assets["large_text"] = "Yesify";
        // Without the song it's just "Listening to Yesify" (the app's name).
        var activity = new JsonObject { ["type"] = 2, ["assets"] = assets }; // 2 = Listening
        if (song)
        {
            activity["details"] = Text(t.Title) ?? "Unknown song";
            activity["state"] = Text(t.Artist) ?? "Unknown artist";
            // Which of these Discord's lists show next to your name: the app's name, the state or the details.
            activity["status_display_type"] = vm.DiscordStatus switch { "artist" => 1, "song" => 2, _ => 0 };
        }
        if (vm.DiscordShowProgress && vm.IsPlaying && duration > TimeSpan.Zero)
        {
            // Discord counts in real time: at another speed the song takes longer or shorter.
            var start = DateTimeOffset.UtcNow - vm.PlaybackPosition / AudioEffects.Speed;
            activity["timestamps"] = new JsonObject
            {
                ["start"] = start.ToUnixTimeMilliseconds(),
                ["end"] = (start + duration / AudioEffects.Speed).ToUnixTimeMilliseconds(),
            };
        }
        if (vm.DiscordButtons)
        {
            var buttons = new JsonArray();
            if (song && !t.IsLocal && t.YouTubeId is { } id) buttons.Add(new JsonObject { ["label"] = "Play this song", ["url"] = "https://music.youtube.com/watch?v=" + id });
            buttons.Add(new JsonObject { ["label"] = "Get Yesify", ["url"] = Home });
            activity["buttons"] = buttons;
        }
        return activity;
    }

    /// <summary>Works out what to show (on the UI thread) and hands it to the connection.</summary>
    private void Refresh()
    {
        var activity = Activity(_vm, _track, Icon);

        lock (_lock)
        {
            if (JsonNode.DeepEquals(activity, _activity) && !_dirty) return;
            _activity = activity;
            _dirty = true;
        }
        if (_changed.CurrentCount == 0) try { _changed.Release(); } catch (SemaphoreFullException) { }
    }

    // Discord wants 2 to 128 characters.
    private static string? Text(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (s.Length == 1) s += " ";
        return s.Length > 128 ? s[..127] + "…" : s;
    }

    // ---------------------------------------------------------------- the connection

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Nothing to show and never connected: no need for Discord at all.
                await WaitForWorkAsync(ct);
                using var pipe = await ConnectAsync(ct);
                if (pipe == null)
                {
                    await WaitAsync(RetryDelay, ct); // Discord isn't running
                    continue;
                }
                await WriteAsync(pipe, 0, new JsonObject { ["v"] = 1, ["client_id"] = ClientId }, ct); // handshake
                await ReadAsync(pipe, ct); // READY
                lock (_lock) _dirty = true;

                while (!ct.IsCancellationRequested)
                {
                    JsonNode? activity;
                    bool dirty;
                    lock (_lock) { activity = _activity?.DeepClone(); dirty = _dirty; _dirty = false; }
                    if (dirty)
                    {
                        await WriteAsync(pipe, 1, new JsonObject
                        {
                            ["cmd"] = "SET_ACTIVITY",
                            ["args"] = new JsonObject { ["pid"] = Environment.ProcessId, ["activity"] = activity },
                            ["nonce"] = Guid.NewGuid().ToString(),
                        }, ct);
                        await ReadAsync(pipe, ct);
                        await Task.Delay(1000, ct); // Discord allows a handful of updates per 20 seconds
                    }
                    await _changed.WaitAsync(ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                // Discord closed or the pipe broke: try again later.
                try { await WaitAsync(RetryDelay, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task WaitForWorkAsync(CancellationToken ct)
    {
        while (true)
        {
            lock (_lock) if (_activity != null) return;
            await _changed.WaitAsync(ct);
        }
    }

    // Sleeps, but wakes early when there's something new to show.
    private async Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        try { await _changed.WaitAsync(delay, ct); }
        finally { lock (_lock) _dirty = true; }
    }

    private async Task<NamedPipeClientStream?> ConnectAsync(CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", $"{_pipePrefix}{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(150, ct);
                return pipe;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                await pipe.DisposeAsync();
            }
        }
        return null;
    }

    // Frames: opcode (int32 LE), length (int32 LE), UTF-8 JSON.
    private static async Task WriteAsync(Stream pipe, int opcode, JsonNode payload, CancellationToken ct)
    {
        var json = Encoding.UTF8.GetBytes(payload.ToJsonString());
        var frame = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), json.Length);
        json.CopyTo(frame, 8);
        await pipe.WriteAsync(frame, ct);
        await pipe.FlushAsync(ct);
    }

    private static async Task<JsonNode?> ReadAsync(Stream pipe, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header, timeout.Token);
        var opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > 1 << 20) throw new IOException("Bad frame from Discord.");
        var body = new byte[length];
        await pipe.ReadExactlyAsync(body, timeout.Token);
        if (opcode == 2) throw new IOException("Discord closed the connection."); // CLOSE
        return JsonNode.Parse(body);
    }

    public void Dispose()
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Seeked -= Refresh;
        if (_track != null) _track.PropertyChanged -= OnTrackPropertyChanged;
        _cts.Cancel(); // closing the pipe clears the status in Discord
    }
}
