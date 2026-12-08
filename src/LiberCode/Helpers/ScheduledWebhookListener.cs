using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LiberCode.Core.Automation;

namespace LiberCode.Helpers;

public sealed record ScheduledWebhookHttpRequest(string EndpointId, string Timestamp, string DeliveryId, string Signature, byte[] Body);

/// <summary>A narrowly scoped HTTP entry point for explicitly enabled local scheduled webhooks.</summary>
public sealed class ScheduledWebhookListener : IAsyncDisposable
{
    private const string EndpointPrefix = "/libercode/webhooks/";
    private const int HeaderLimit = 8192;
    public const int MaximumBodyBytes = 64 * 1024;
    private const int ParallelConnections = 4;
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DispatchDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WriteDeadline = TimeSpan.FromSeconds(2);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly TcpListener _listener;
    private readonly Func<ScheduledWebhookHttpRequest, CancellationToken, Task<int>> _handler;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _connections;
    private readonly object _shutdownLock = new();
    private Task? _shutdown;
    public int Port { get; }

    private ScheduledWebhookListener(TcpListener listener, Func<ScheduledWebhookHttpRequest, CancellationToken, Task<int>> handler)
    {
        _listener = listener;
        _handler = handler;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _connections = Enumerable.Range(0, ParallelConnections).Select(_ => ListenAsync(_stop.Token)).ToArray();
    }

    public static ScheduledWebhookListener Start(int port, Func<ScheduledWebhookHttpRequest, CancellationToken, Task<int>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var listener = new TcpListener(ScheduledWebhookIngressBoundary.BindAddress, port);
        try
        {
            listener.Start(backlog: 8);
            return new ScheduledWebhookListener(listener, handler);
        }
        catch
        {
            listener.Stop();
            throw;
        }
    }

    public Uri GetEndpointUri(string endpointId) => GetEndpointUri(Port, endpointId);

    public static Uri GetEndpointUri(int port, string endpointId)
    {
        if (port is < 1 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(port));
        if (!ScheduledWebhookAuthentication.IsEndpointId(endpointId)) throw new ArgumentException("Invalid scheduled webhook endpoint.", nameof(endpointId));
        return new Uri($"http://{ScheduledWebhookIngressBoundary.Authority(port)}{EndpointPrefix}{endpointId}");
    }

    private async Task ListenAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(stop).ConfigureAwait(false); }
            catch (Exception error) when (error is SocketException or ObjectDisposedException or OperationCanceledException) { return; }

            using (client)
            {
                try
                {
                    if (!ScheduledWebhookIngressBoundary.IsDirectSocket(client.Client.LocalEndPoint, client.Client.RemoteEndPoint, Port))
                        continue;
                    await ServeAsync(client.GetStream(), stop).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
                {
                    // Connections can disappear at any point. Never log request details.
                }
            }
        }
    }

    private async Task ServeAsync(NetworkStream stream, CancellationToken stop)
    {
        RequestRead result;
        using (var read = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            read.CancelAfter(ReadDeadline);
            try { result = await ReadAsync(stream, read.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { result = new(408); }
        }
        if (result.Request is not { } request)
        {
            await RespondAsync(stream, result.Status, stop).ConfigureAwait(false);
            return;
        }

        stop.ThrowIfCancellationRequested();
        int status;
        Task<int>? dispatch = null;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            deadline.CancelAfter(DispatchDeadline);
            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                dispatch = _handler(request, deadline.Token);
                status = await dispatch.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                if (dispatch is not null) _ = ObserveDetachedAsync(dispatch);
                return;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                status = 504;
            }
            catch (Exception)
            {
                status = 500;
            }
        }

        try { await RespondAsync(stream, status, stop).ConfigureAwait(false); }
        finally
        {
            if (dispatch is { IsCompleted: false })
            {
                // A timed-out dispatcher that ignores cancellation must not open an
                // additional slot. The fixed workers bound concurrent input/dispatch.
                try { await dispatch.WaitAsync(stop).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { _ = ObserveDetachedAsync(dispatch); }
                catch (Exception) { }
            }
            else if (dispatch is not null) _ = ObserveDetachedAsync(dispatch);
        }
    }

    private static async Task ObserveDetachedAsync(Task dispatch)
    {
        try { await dispatch.ConfigureAwait(false); }
        catch (Exception) { }
    }

    private async Task<RequestRead> ReadAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[HeaderLimit];
        var count = 0;
        var end = -1;
        while (count < buffer.Length && end < 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(count), token).ConfigureAwait(false);
            if (read == 0) return new(400);
            var scan = Math.Max(0, count - 3);
            count += read;
            for (; scan + 3 < count; scan++)
            {
                if (buffer[scan] == '\r' && buffer[scan + 1] == '\n' && buffer[scan + 2] == '\r' && buffer[scan + 3] == '\n')
                {
                    end = scan;
                    break;
                }
            }
        }
        if (end < 0) return new(431);

        var status = ParseHead(buffer.AsSpan(0, end), out var headers);
        if (status != 200) return new(status);
        var body = new byte[headers.ContentLength];
        var found = count - end - 4;
        if (found > body.Length) return new(400); // No HTTP pipelining/request smuggling.
        buffer.AsSpan(end + 4, found).CopyTo(body);
        try
        {
            await stream.ReadExactlyAsync(body.AsMemory(found), token).ConfigureAwait(false);
            _ = StrictUtf8.GetCharCount(body);
            using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (Exception error) when (error is EndOfStreamException or JsonException or DecoderFallbackException) { return new(400); }
        return new(200, new ScheduledWebhookHttpRequest(headers.EndpointId, headers.Timestamp, headers.DeliveryId, headers.Signature, body));
    }

    private int ParseHead(ReadOnlySpan<byte> raw, out RequestHead head)
    {
        head = default;
        foreach (var value in raw)
            if (value > 126 || value < 32 && value is not (13 or 10 or 9)) return 400;
        var lines = Encoding.ASCII.GetString(raw).Split("\r\n", StringSplitOptions.None);
        if (lines.Length is < 2 or > 20) return 400;
        var start = lines[0].Split(' ', StringSplitOptions.None);
        if (start.Length != 3 || start[2] != "HTTP/1.1") return 400;
        if (start[0] != "POST") return 405;
        if (!start[1].StartsWith(EndpointPrefix, StringComparison.Ordinal) ||
            !ScheduledWebhookAuthentication.IsEndpointId(start[1][EndpointPrefix.Length..])) return 404;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var separator = line.IndexOf(':');
            if (separator <= 0 || line.AsSpan(0, separator).IndexOfAny(' ', '\t', '\r') >= 0) return 400;
            var name = line[..separator];
            var value = line[(separator + 1)..].Trim(' ', '\t');
            if (value.Length == 0 || value.Any(c => c < ' ' || c > '~') || !headers.TryAdd(name, value)) return 400;
            if (name.ToLowerInvariant() is not ("host" or "content-type" or "content-length" or "connection" or
                "accept" or "user-agent" or "x-libercode-timestamp" or "x-libercode-delivery" or "x-libercode-signature"))
                return 400;
        }

        if (!headers.TryGetValue("Host", out var host) || host != ScheduledWebhookIngressBoundary.Authority(Port) ||
            headers.TryGetValue("Connection", out var connection) &&
            !connection.Equals("close", StringComparison.OrdinalIgnoreCase) &&
            !connection.Equals("keep-alive", StringComparison.OrdinalIgnoreCase)) return 400;

        if (!headers.TryGetValue("Content-Length", out var lengthValue) || lengthValue.Length > 10 ||
            !lengthValue.All(char.IsAsciiDigit) || !long.TryParse(lengthValue, NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0) return 400;
        if (length > MaximumBodyBytes) return 413;

        if (!headers.TryGetValue("Content-Type", out var media) || !IsJson(media)) return 415;
        if (!headers.TryGetValue("X-LiberCode-Timestamp", out var timestamp) || timestamp.Length > 64 ||
            !headers.TryGetValue("X-LiberCode-Delivery", out var deliveryId) || deliveryId.Length > 128 ||
            !headers.TryGetValue("X-LiberCode-Signature", out var signature) || signature.Length > 160) return 400;

        head = new(start[1][EndpointPrefix.Length..], timestamp, deliveryId, signature, (int)length);
        return 200;
    }

    private static bool IsJson(string value)
    {
        var parts = value.Split(';', StringSplitOptions.TrimEntries);
        return parts[0].Equals("application/json", StringComparison.OrdinalIgnoreCase) &&
            (parts.Length == 1 || parts.Length == 2 &&
                (parts[1].Equals("charset=utf-8", StringComparison.OrdinalIgnoreCase) ||
                 parts[1].Equals("charset=\"utf-8\"", StringComparison.OrdinalIgnoreCase)));
    }

    private static async Task RespondAsync(NetworkStream stream, int status, CancellationToken stop)
    {
        var reason = status switch
        {
            200 => "OK", 202 => "Accepted", 204 => "No Content",
            400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
            405 => "Method Not Allowed", 408 => "Request Timeout", 409 => "Conflict", 410 => "Gone",
            413 => "Content Too Large", 415 => "Unsupported Media Type", 422 => "Unprocessable Content",
            429 => "Too Many Requests", 431 => "Request Header Fields Too Large",
            503 => "Service Unavailable", 504 => "Gateway Timeout", _ => "Internal Server Error"
        };
        if (reason == "Internal Server Error") status = 500;
        var reply = Encoding.ASCII.GetBytes($"HTTP/1.1 {status.ToString(CultureInfo.InvariantCulture)} {reason}\r\n" +
            "Connection: close\r\nContent-Length: 0\r\nCache-Control: no-store\r\n" +
            (status == 405 ? "Allow: POST\r\n" : "") + "\r\n");
        using var write = CancellationTokenSource.CreateLinkedTokenSource(stop);
        write.CancelAfter(WriteDeadline);
        await stream.WriteAsync(reply, write.Token).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        lock (_shutdownLock)
            return new ValueTask(_shutdown ??= StopAsync());
    }

    private async Task StopAsync()
    {
        var cancellation = _stop.CancelAsync();
        // Closing the listening socket is synchronous even when an in-flight
        // cancellation callback needs the application's dispatcher.
        _listener.Stop();
        try { await cancellation.ConfigureAwait(false); }
        catch (AggregateException) { /* A dispatcher callback cannot prevent draining the listener. */ }
        try { await Task.WhenAll(_connections).ConfigureAwait(false); }
        finally { _stop.Dispose(); }
    }

    private readonly record struct RequestHead(string EndpointId, string Timestamp, string DeliveryId, string Signature, int ContentLength);
    private readonly record struct RequestRead(int Status, ScheduledWebhookHttpRequest? Request = null);
}
