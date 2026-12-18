// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yesify.Services;

namespace Yesify.ViewModels;

/// <summary>Info: something to know. Busy: a job is running. Done: it finished. Error: it didn't.</summary>
public enum NoticeKind { Info, Busy, Done, Error }

/// <summary>
/// What the pill at the top of the window says. A job keeps its <see cref="Id"/> from start to finish, so its
/// pill stays and the turning circle becomes a check mark.
/// </summary>
/// <param name="Progress">0..1 when a job knows how far along it is.</param>
/// <param name="Click">What clicking the pill does (errors open the log).</param>
public sealed record Notice(int Id, NoticeKind Kind, string Text, double? Progress = null, Action? Click = null, string? Tip = null);

/// <summary>
/// Notifications. Everything the app has to say goes through here: <see cref="Tell"/> for something that's
/// done, <see cref="Working"/> while a job runs (the next <see cref="Tell"/>, <see cref="Fail"/> or
/// <see cref="WorkDone"/> ends it), and <see cref="Fail"/> when something went wrong: a short line on screen,
/// the whole story in the log.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The pill on screen now; null for none.</summary>
    [ObservableProperty] private Notice? _currentNotice;

    private Notice? _working; // the job running
    private Notice? _downloading; // songs downloading: goes on under everything else, and comes back after it
    private Notice? _flash;   // a message showing for a moment, over the job
    private int _noticeId;
    private DispatcherTimer? _flashTimer;

    /// <summary>Says something for a moment. If a job was running, this is how it ended.</summary>
    public void Tell(string text) => Flash(new Notice(EndWork(), NoticeKind.Done, text), 2.2);

    /// <summary>Something to know that isn't the end of a job, with something to click.</summary>
    public void Offer(string text, Action click, string tip) => Flash(new Notice(++_noticeId, NoticeKind.Info, text, Click: click, Tip: tip), 9);

    /// <summary>Something to know, with nothing to do about it.</summary>
    public void Note(string text) => Flash(new Notice(++_noticeId, NoticeKind.Info, text), 3);

    /// <summary>A job is running: its pill stays until it ends. Called again, it updates the text and progress.</summary>
    public void Working(string text, double? progress = null, Action? click = null, string? tip = null)
    {
        _working = new Notice(_working?.Id ?? ++_noticeId, NoticeKind.Busy, text.TrimEnd('…'), progress, click, tip);
        ShowNotice();
    }

    /// <summary>The job is finished, with nothing more to say than that.</summary>
    public void WorkDone(string? text = null)
    {
        if (_working is not { } job) return;
        _working = null;
        Flash(new Notice(job.Id, NoticeKind.Done, text ?? job.Text), 1.6);
    }

    /// <summary>The job was called off.</summary>
    public void WorkCancelled()
    {
        _working = null;
        ShowNotice();
    }

    /// <summary>Something went wrong: a short message (clicking it opens the log), and the details in the log.</summary>
    public void Fail(string text, Exception? e = null, string area = "app")
    {
        Log.Error(area, text, e);
        var why = e == null ? null : Why(e);
        Flash(new Notice(EndWork(), NoticeKind.Error, Because(text, why), Click: OpenLog, Tip: L.T("Click to open the log")), 6.5);
    }

    private static string Because(string text, string? why) => why == null ? text : L.F($"{text}: {why}");

    /// <summary>The reason in a few plain words, when there's one worth saying.</summary>
    internal static string? Why(Exception e)
    {
        while (e is AggregateException { InnerException: { } inner }) e = inner;
        for (var x = e; x != null; x = x.InnerException)
            switch (x)
            {
                case YouTubeRefusedException: return L.T("YouTube is refusing right now, try again in a minute");
                case SocketException or HttpRequestException { StatusCode: null }: return L.T("no connection");
                case HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }: return L.T("too many requests, try again in a minute");
                case HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }: return L.T("it isn't there any more");
                case HttpRequestException: return L.T("the server didn't answer");
                case TimeoutException or TaskCanceledException: return L.T("it took too long");
                case YoutubeExplode.Exceptions.VideoUnavailableException or YoutubeExplode.Exceptions.VideoUnplayableException: return L.T("YouTube won't play it");
                case FileNotFoundException or DirectoryNotFoundException: return L.T("the file is gone");
                case UnauthorizedAccessException: return L.T("Windows didn't allow it");
                case IOException: return L.T("the file is in use or the disk is full");
            }
        return null;
    }

    private int EndWork()
    {
        var id = _working?.Id ?? ++_noticeId;
        _working = null;
        return id;
    }

    private void Flash(Notice notice, double seconds)
    {
        _flash = notice;
        _flashTimer ??= new DispatcherTimer();
        _flashTimer.Stop();
        _flashTimer.Tick -= FlashOver;
        _flashTimer.Tick += FlashOver;
        // Long enough to read it.
        _flashTimer.Interval = TimeSpan.FromSeconds(Math.Max(seconds, 1 + notice.Text.Length * 0.045));
        _flashTimer.Start();
        ShowNotice();
    }

    private void FlashOver(object? sender, EventArgs e) => DismissNotice();

    [RelayCommand]
    private void DismissNotice()
    {
        _flashTimer?.Stop();
        _flash = null;
        ShowNotice();
    }

    /// <summary>The pill was clicked.</summary>
    [RelayCommand]
    private void ClickNotice()
    {
        var notice = CurrentNotice;
        if (_flash != null) DismissNotice();
        notice?.Click?.Invoke();
    }

    private void ShowNotice() => CurrentNotice = _flash ?? _working ?? _updating ?? (DownloadsPaused ? null : _downloading);

    /// <summary>Opens today's log.</summary>
    [RelayCommand]
    private void OpenLog()
    {
        try
        {
            var file = Log.CurrentFile();
            try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { Process.Start("notepad.exe", $"\"{file}\"")?.Dispose(); } // nothing opens .log files
        }
        catch (Exception e) { Log.Error("log", "couldn't open the log", e); }
    }

    /// <summary>Opens a folder or web page.</summary>
    [RelayCommand]
    private void OpenPlace(string? place)
    {
        if (string.IsNullOrEmpty(place)) return;
        try { Process.Start(new ProcessStartInfo(place) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Fail(L.T("Couldn't open that"), e); }
    }
}
