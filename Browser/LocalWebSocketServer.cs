using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace Zonix.Browser;

/// <summary>
/// Accepts WebSocket connections from this PC only. A connection must come from one exact origin,
/// so a website you visit can't talk to Zonix.
/// </summary>
public sealed class LocalWebSocketServer(string allowedOrigin, Func<WebSocket, CancellationToken, Task> onConnected) : IDisposable
{
    private const int MaxHeaderBytes = 8192;
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _places = new(8); // Far more than needed, but not endless.
    private TcpListener? _listener;

    /// <summary>Uses the first free port. Returns null when none is free.</summary>
    public int? Start(IEnumerable<int> ports)
    {
        foreach (var port in ports)
        {
            var listener = new TcpListener(IPAddress.Loopback, port); // 127.0.0.1: never reachable from the network.
            listener.ExclusiveAddressUse = true;
            try
            {
                listener.Start();
            }
            catch (SocketException)
            {
                continue; // Another program uses this port.
            }

            _listener = listener;
            _ = AcceptAsync(listener);
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        return null;
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _listener?.Stop();
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(_stopping.Token).ConfigureAwait(false);
                if (_places.Wait(0))
                    _ = Task.Run(() => ServeAsync(client));
                else
                    client.Dispose();
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                if (!_stopping.IsCancellationRequested)
                    Trace.TraceWarning($"Browser connection: {ex.Message}");
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();

                string? key;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token))
                {
                    timeout.CancelAfter(HeaderTimeout);
                    key = CheckRequest(await ReadHeaderAsync(stream, timeout.Token).ConfigureAwait(false));
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(key is null ? Refusal : Acceptance(key)), timeout.Token)
                        .ConfigureAwait(false);
                }

                if (key is null)
                    return;

                using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
                {
                    IsServer = true,
                    KeepAliveInterval = TimeSpan.FromSeconds(30),
                });
                await onConnected(socket, _stopping.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or SocketException or ObjectDisposedException)
        {
            Trace.TraceInformation($"Browser connection ended: {ex.Message}");
        }
        finally
        {
            _places.Release();
        }
    }

    private static async Task<string> ReadHeaderAsync(Stream stream, CancellationToken stop)
    {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), stop).ConfigureAwait(false);
            if (read == 0)
                break;

            length += read;
            if (buffer.AsSpan(0, length).EndsWith("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(buffer, 0, length);
        }

        return "";
    }

    /// <summary>Returns the WebSocket key when the request is allowed, otherwise null.</summary>
    private string? CheckRequest(string request)
    {
        var lines = request.Split("\r\n");
        if (!lines[0].StartsWith("GET / HTTP/1.1", StringComparison.Ordinal))
            return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0 && !headers.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim()))
                return null; // No real browser sends the same header twice here.
        }

        var isAllowed = headers.GetValueOrDefault("Origin") == allowedOrigin
            && headers.GetValueOrDefault("Host")?.StartsWith("127.0.0.1:", StringComparison.Ordinal) == true
            && string.Equals(headers.GetValueOrDefault("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase)
            && headers.GetValueOrDefault("Sec-WebSocket-Version") == "13";

        return isAllowed && headers.GetValueOrDefault("Sec-WebSocket-Key") is { Length: > 0 } key ? key : null;
    }

    private const string Refusal = "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

    private static string Acceptance(string key)
    {
        // This fixed text is part of the WebSocket standard.
        var answer = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        return $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {answer}\r\n\r\n";
    }
}
