// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Yesify.Services;

/// <summary>
/// Everything Yesify asks of the internet goes through clients made here. In offline mode (Settings, Storage) they
/// don't send anything: every request fails at once, the way it does without a connection.
/// </summary>
internal static class Net
{
    /// <summary>Offline mode is on.</summary>
    public static volatile bool IsOff;

    public static HttpClient Client(double seconds, HttpMessageHandler? handler = null) =>
        new(new Gate(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }))
        {
            Timeout = seconds > 0 ? TimeSpan.FromSeconds(seconds) : Timeout.InfiniteTimeSpan,
        };

    /// <summary>The same, taking compressed answers (most sites send a quarter of the bytes that way).</summary>
    public static HttpClient Compressed(double seconds) =>
        Client(seconds, new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10), AutomaticDecompression = DecompressionMethods.All });

    private sealed class Gate(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request);
            return base.SendAsync(request, ct);
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request);
            return base.Send(request, ct);
        }

        private static void Check(HttpRequestMessage request)
        {
            if (IsOff && request.RequestUri?.IsLoopback != true)
                throw new HttpRequestException("Offline mode is on", new SocketException((int)SocketError.NetworkDown));
        }
    }
}
