// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Net.Sockets;

namespace Yesify.Services;

/// <summary>Telling "there's no internet" from "this song doesn't work".</summary>
internal static class Connection
{
    public static bool IsDown(Exception? e)
    {
        for (; e != null; e = e.InnerException)
            if (e is SocketException
                {
                    SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData or SocketError.NetworkDown
                        or SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.TimedOut
                }) return true;
        return false;
    }
}
