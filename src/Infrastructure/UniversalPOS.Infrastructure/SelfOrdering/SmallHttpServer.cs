using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <param name="Path">Decoded path without the query, starting with "/".</param>
/// <param name="Headers">Names in any case; a repeated header keeps its last value.</param>
/// <param name="From">The address the request came from.</param>
public sealed record SmallHttpRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body, IPAddress From)
{
    public string? Header(string name) => Headers.GetValueOrDefault(name);
}

/// <param name="Headers">Extra headers; values must not come from the request.</param>
public sealed record SmallHttpReply(int Status, string ContentType, byte[] Body, IReadOnlyList<(string Name, string Value)>? Headers = null)
{
    public static SmallHttpReply Text(int status, string text) => new(status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));
}

/// <summary>
/// A small HTTP/1.1 server for the store's own network (docs/SPRINT-19.md §2). ASP.NET Core's server does not run on Android and
/// HttpListener is not maintained, so this answers just what self-ordering needs: GET and POST with a Content-Length, one request per
/// connection, with limits on size, time and number of connections. It knows nothing of the app; the handler does the work.
/// </summary>
/// <param name="isBlocked">Addresses whose connections are closed without reading anything.</param>
public sealed class SmallHttpServer(Func<SmallHttpRequest, CancellationToken, Task<SmallHttpReply>> handler, ILogger logger,
    Func<IPAddress, bool>? isBlocked = null) : IAsyncDisposable
{
    public const int MaxHeaderBytes = 8 * 1024;
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxConnections = 128;

    /// <summary>So that one device can't take all connections.</summary>
    public const int MaxConnectionsPerAddress = 32;
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);
    private readonly Dictionary<IPAddress, int> _open = [];
    private TcpListener? _listener;
    private Task _loop = Task.CompletedTask;

    public int Port { get; private set; }

    /// <summary>Starts listening. Throws <see cref="SocketException"/> when the port is taken.</summary>
    /// <param name="port">0 lets the system choose a free port.</param>
    public void Start(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        listener.Start();
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _loop = Task.Run(() => AcceptAsync(listener, _stop.Token));
    }

    /// <summary>True for this device and private networks. Anything else has no business here, also when a PC has a public address.</summary>
    public static bool IsLocal(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var a = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6UniqueLocal)
        {
            return true;
        }

        return a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [169, 254, ..];
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stop);
            }
            catch (Exception ex) when (stop.IsCancellationRequested && ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            catch (SocketException ex)
            {
                logger.LogWarning(ex, "Accepting a connection failed");
                await Task.Delay(200, CancellationToken.None);
                continue;
            }

            if (client.Client.RemoteEndPoint is not IPEndPoint { Address: var from } || !IsLocal(from) || isBlocked?.Invoke(from) == true || !Enter(from))
            {
                client.Dispose();
                continue;
            }

            _ = ServeAsync(client, from, stop);
        }
    }

    private bool Enter(IPAddress from)
    {
        lock (_open)
        {
            var count = _open.GetValueOrDefault(from);
            if (count >= MaxConnectionsPerAddress || !_slots.Wait(0, CancellationToken.None))
            {
                return false;
            }

            _open[from] = count + 1;
            return true;
        }
    }

    private void Exit(IPAddress from)
    {
        lock (_open)
        {
            if (--_open[from] == 0)
            {
                _open.Remove(from);
            }
        }

        _slots.Release();
    }

    private async Task ServeAsync(TcpClient client, IPAddress from, CancellationToken stop)
    {
        try
        {
            using var _ = client;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(RequestTimeout);
            client.NoDelay = true;
            var stream = client.GetStream();
            var (request, problem) = await ReadAsync(stream, from, limit.Token);
            if (request is null && problem is null)
            {
                return; // the other side opened a connection and sent nothing
            }

            await WriteAsync(stream, problem ?? await AnswerAsync(request!, limit.Token), limit.Token);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogDebug(ex, "A connection ended early");
        }
        finally
        {
            Exit(from);
        }
    }

    private async Task<SmallHttpReply> AnswerAsync(SmallHttpRequest request, CancellationToken ct)
    {
        try
        {
            return await handler(request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Answering {Method} failed", request.Method);
            return SmallHttpReply.Text(500, "Error");
        }
    }

    private static async Task<(SmallHttpRequest? Request, SmallHttpReply? Problem)> ReadAsync(NetworkStream stream, IPAddress from, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        var used = 0;
        int end;
        while ((end = buffer.AsSpan(0, used).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (used == buffer.Length)
            {
                return (null, SmallHttpReply.Text(431, "Headers too large"));
            }

            var read = await stream.ReadAsync(buffer.AsMemory(used), ct);
            if (read == 0)
            {
                return (null, used == 0 ? null : SmallHttpReply.Text(400, "Bad request"));
            }

            used += read;
        }

        var lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || !first[1].StartsWith('/'))
        {
            return (null, SmallHttpReply.Text(400, "Bad request"));
        }

        if (first[0] is not ("GET" or "POST"))
        {
            return (null, SmallHttpReply.Text(405, "Not allowed"));
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                return (null, SmallHttpReply.Text(400, "Bad request"));
            }

            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        if (headers.ContainsKey("Transfer-Encoding"))
        {
            return (null, SmallHttpReply.Text(411, "Send a Content-Length"));
        }

        var length = 0;
        if (headers.TryGetValue("Content-Length", out var text) && !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out length))
        {
            return (null, SmallHttpReply.Text(400, "Bad request"));
        }

        if (length > MaxBodyBytes)
        {
            return (null, SmallHttpReply.Text(413, "Too large"));
        }

        var body = new byte[length];
        var start = end + 4;
        var have = Math.Min(used - start, length);
        buffer.AsSpan(start, have).CopyTo(body);
        await stream.ReadExactlyAsync(body.AsMemory(have), ct);
        var path = first[1].Split('?', 2)[0];
        return (new SmallHttpRequest(first[0], Uri.UnescapeDataString(path), headers, body, from), null);
    }

    private static async Task WriteAsync(NetworkStream stream, SmallHttpReply reply, CancellationToken ct)
    {
        var head = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {reply.Status} {Reason(reply.Status)}\r\n")
            .Append("Connection: close\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Type: {reply.ContentType}\r\nContent-Length: {reply.Body.Length}\r\n");
        foreach (var (name, value) in reply.Headers ?? [])
        {
            head.Append(CultureInfo.InvariantCulture, $"{name}: {value}\r\n");
        }

        var bytes = Encoding.ASCII.GetBytes(head.Append("\r\n").ToString());
        await stream.WriteAsync((byte[])[.. bytes, .. reply.Status == 304 ? [] : reply.Body], ct);
        await stream.FlushAsync(ct);
        stream.Socket.Shutdown(SocketShutdown.Send);

        // Let the other side read the answer before the connection goes: unread input would otherwise reset it.
        var rest = new byte[1024];
        for (var i = 0; i < 64 && await stream.ReadAsync(rest, ct) > 0; i++)
        {
        }
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        304 => "Not Modified",
        400 => "Bad Request",
        401 => "Unauthorized",
        404 => "Not Found",
        409 => "Conflict",
        503 => "Service Unavailable",
        _ => status < 500 ? "Refused" : "Error",
    };

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener?.Dispose();
        await _loop;
    }
}
