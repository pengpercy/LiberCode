using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LiberCode.Providers;

internal sealed class OpenCodeAuthenticatedNewerApiException()
    : InvalidOperationException("OpenCode 原会话无法使用当前受管理的 HTTP API，未发送消息。");

/// <summary>At most four foreground children and one short-lived idle child per app router.</summary>
internal sealed class OpenCodeLocalServerPool(TimeSpan startup, TimeSpan idle) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(4, 4);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _lock = new();
    private readonly HashSet<OwnedServer> _owned = [];
    private OwnedServer? _parked;
    private int _disposed;

    internal CancellationTokenSource BeginOperation(CancellationToken caller)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return CancellationTokenSource.CreateLinkedTokenSource(caller, _shutdown.Token);
    }

    internal sealed class Lease(OpenCodeLocalServerPool pool, OwnedServer server, bool reused = false) : IDisposable
    {
        public OwnedServer Server { get; } = server;
        public bool Reused { get; } = reused;
        public bool Reusable { get; set; }
        public void Dispose() => pool.Return(Server, Reusable);
    }

    internal async Task<Lease> AcquireAsync(ProcessStartInfo start, string origin, CancellationToken ct)
    {
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        OwnedServer? server = null;
        try
        {
            OwnedServer? old;
            lock (_lock)
            {
                old = _parked;
                _parked = null;
                if (old is not null && old.Origin == origin && old.IsRunning)
                {
                    old.IdleCancellation?.Cancel();
                    return new(this, old, reused: true);
                }
                if (old is not null) _owned.Remove(old);
            }
            old?.Dispose();
            ct.ThrowIfCancellationRequested();
            start.ArgumentList.Add("serve");
            start.ArgumentList.Add("--hostname=127.0.0.1");
            var port = SelectPort();
            start.ArgumentList.Add($"--port={port}");
            start.Environment["OPENCODE_SERVER_USERNAME"] = "opencode";
            start.Environment["OPENCODE_SERVER_PASSWORD"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            // OpenCode 2's server reads a different variable; the challenge is
            // still fresh per child and never inherits a user's other server secret.
            start.Environment["OPENCODE_PASSWORD"] = start.Environment["OPENCODE_SERVER_PASSWORD"];
            server = new(start, origin, port);
            lock (_lock)
            {
                if (_disposed != 0) throw new ObjectDisposedException(nameof(OpenCodeLocalServerPool));
                _owned.Add(server);
            }
            await server.VerifyAsync(startup, ct).ConfigureAwait(false);
            return new(this, server);
        }
        catch
        {
            if (server is not null)
            {
                lock (_lock) _owned.Remove(server);
                server.Dispose();
            }
            _slots.Release();
            throw;
        }
    }

    private static int SelectPort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private void Return(OwnedServer server, bool reusable)
    {
        OwnedServer? stale = null;
        var keep = false;
        lock (_lock)
        {
            if (_disposed == 0 && reusable && server.IsRunning)
            {
                stale = _parked;
                if (stale is not null) _owned.Remove(stale);
                _parked = server;
                keep = true;
                _ = ExpireAsync(server);
            }
            else _owned.Remove(server);
        }
        stale?.Dispose();
        if (!keep) server.Dispose();
        _slots.Release();
    }

    private async Task ExpireAsync(OwnedServer server)
    {
        var timer = new CancellationTokenSource();
        server.IdleCancellation = timer;
        try
        {
            await Task.Delay(idle, timer.Token).ConfigureAwait(false);
            lock (_lock)
            {
                if (!ReferenceEquals(_parked, server) || !ReferenceEquals(server.IdleCancellation, timer)) return;
                _parked = null;
                server.IdleCancellation = null;
                _owned.Remove(server);
            }
            server.Dispose();
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(server.IdleCancellation, timer)) server.IdleCancellation = null;
                timer.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown.Cancel();
        OwnedServer[] servers;
        lock (_lock)
        {
            servers = _owned.ToArray();
            foreach (var server in servers) server.IdleCancellation?.Cancel();
            _owned.Clear();
            _parked = null;
        }
        foreach (var server in servers) server.Dispose();
        // Do not dispose the semaphore/source while canceled iterators still unwind.
    }

    internal sealed class OwnedServer : IDisposable
    {
        private readonly Process _process;
        private readonly TaskCompletionSource _announced = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _drains = new();
        private int _disposed;
        internal string Origin { get; }
        internal Uri Url { get; }
        internal string Password { get; }
        internal CancellationTokenSource? IdleCancellation { get; set; }
        internal HttpClient Client { get; } = new(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false
        }) { Timeout = Timeout.InfiniteTimeSpan };
        internal bool IsRunning => Volatile.Read(ref _disposed) == 0 && !_process.HasExited;

        internal OwnedServer(ProcessStartInfo start, string origin, int port)
        {
            Origin = origin;
            Url = new("http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Password = start.Environment["OPENCODE_SERVER_PASSWORD"]!;
            try { _process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 OpenCode 本机服务器。"); }
            catch
            {
                Client.Dispose();
                _drains.Dispose();
                throw;
            }
            _ = DrainStdoutAsync();
            _ = DrainStderrAsync();
        }

        internal async Task VerifyAsync(TimeSpan timeout, CancellationToken caller)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller);
            deadline.CancelAfter(timeout);
            var token = deadline.Token;
            try
            {
                var exit = _process.WaitForExitAsync(token);
                if (await Task.WhenAny(_announced.Task, exit).WaitAsync(token).ConfigureAwait(false) == exit || !IsRunning)
                    throw new InvalidOperationException("OpenCode 未启动受管理的本机服务器，未发送消息。");

                // A competing localhost process or an unauthenticated child must
                // never receive a user prompt. Require a live announced child,
                // an actual auth challenge, and the authenticated v1 readiness.
                var probe = "/session/ses_" + Guid.NewGuid().ToString("N");
                using var unauthorized = await RequestAsync(probe, withAuth: false, token).ConfigureAwait(false);
                if (unauthorized.StatusCode != HttpStatusCode.Unauthorized || !IsRunning)
                {
                    if (await ConfirmsOwnedV2Async(token).ConfigureAwait(false)) throw new OpenCodeAuthenticatedNewerApiException();
                    throw new InvalidOperationException("无法确认 OpenCode 本机服务器的身份验证，未发送消息。");
                }
                using var authenticated = await RequestAsync(probe, withAuth: true, token).ConfigureAwait(false);
                if (authenticated.StatusCode != HttpStatusCode.NotFound || !IsRunning)
                {
                    if (await ConfirmsOwnedV2Async(token).ConfigureAwait(false)) throw new OpenCodeAuthenticatedNewerApiException();
                    throw new InvalidOperationException("无法确认 OpenCode 本机服务器的 API，未发送消息。");
                }
                using var health = await RequestAsync("/global/health", withAuth: true, token).ConfigureAwait(false);
                if (!health.IsSuccessStatusCode || !IsRunning)
                {
                    if (await ConfirmsOwnedV2Async(token).ConfigureAwait(false)) throw new OpenCodeAuthenticatedNewerApiException();
                    throw new InvalidOperationException("无法确认 OpenCode 本机服务器已就绪，未发送消息。");
                }
                using var stream = await health.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var body = new byte[4097];
                var count = await stream.ReadAtLeastAsync(body, body.Length, false, token).ConfigureAwait(false);
                var status = count < body.Length ? ProviderWire.Parse(Encoding.UTF8.GetString(body, 0, count)) : default;
                var version = ProviderWire.Text(status, "version");
                if (ProviderWire.Field(status, "healthy").ValueKind != System.Text.Json.JsonValueKind.True ||
                    version is not { Length: > 2 and <= 80 } ||
                    !Version.TryParse(version.Split('-', '+')[0], out var semver))
                {
                    if (await ConfirmsOwnedV2Async(token).ConfigureAwait(false)) throw new OpenCodeAuthenticatedNewerApiException();
                    throw new InvalidOperationException("无法确认 OpenCode 本机服务器的版本，未发送消息。");
                }
                if (semver.Major == 2) throw new OpenCodeAuthenticatedNewerApiException();
                if (semver.Major != 1)
                    throw new InvalidOperationException("OpenCode 本机管理需要受支持的 v1 HTTP API，未发送消息。");
            }
            catch (OperationCanceledException) when (!caller.IsCancellationRequested)
            {
                throw new InvalidOperationException("OpenCode 本机服务器启动超时，未发送消息。");
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("OpenCode 本机服务器未通过连接验证，未发送消息。");
            }
        }

        private async Task<bool> ConfirmsOwnedV2Async(CancellationToken token)
        {
            // The official 2.x endpoint has no v1 health envelope. Check both an
            // actual challenge and the live child returned by the authenticated response.
            using var unauthenticated = await RequestAsync("/api/info", withAuth: false, token).ConfigureAwait(false);
            if (unauthenticated.StatusCode != HttpStatusCode.Unauthorized || !IsRunning) return false;
            using var authorized = await RequestAsync("/api/info", withAuth: true, token).ConfigureAwait(false);
            if (!authorized.IsSuccessStatusCode || !IsRunning) return false;
            using var stream = await authorized.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var bytes = new byte[4097];
            var read = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
            var info = read < bytes.Length ? ProviderWire.Parse(Encoding.UTF8.GetString(bytes, 0, read)) : default;
            if (ProviderWire.Text(info, "version") is not { Length: > 2 and <= 80 } version ||
                !Version.TryParse(version.Split('-', '+')[0], out var semantic) || semantic.Major != 2 ||
                ProviderWire.Field(info, "pid") is not { ValueKind: JsonValueKind.Number } processId ||
                !processId.TryGetInt32(out var owner) || owner != _process.Id ||
                ProviderWire.Field(info, "urls") is not { ValueKind: JsonValueKind.Array } urls ||
                ProviderWire.Text(ProviderWire.Field(info, "paths"), "tmp") is not { } temp || !Path.IsPathFullyQualified(temp))
                return false;
            return IsRunning && urls.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String &&
                Uri.TryCreate(value.GetString(), UriKind.Absolute, out var announced) && announced == Url);
        }

        private async Task<HttpResponseMessage> RequestAsync(string path, bool withAuth, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Url, path));
            if (withAuth)
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + Password)));
            return await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }

        private async Task DrainStdoutAsync()
        {
            var buffer = new char[1024];
            var line = new StringBuilder(256);
            var oversized = false;
            var expected = "opencode server listening on " + Url.AbsoluteUri.TrimEnd('/');
            var alternate = "server listening on " + Url.AbsoluteUri.TrimEnd('/');
            try
            {
                while (await _process.StandardOutput.ReadAsync(buffer, _drains.Token).ConfigureAwait(false) is var read && read > 0)
                {
                    for (var i = 0; i < read; i++)
                    {
                        if (_announced.Task.IsCompleted) break;
                        if (buffer[i] == '\n')
                        {
                            if (!oversized)
                            {
                                var content = line.ToString().TrimEnd('\r', '/');
                                if (content == expected || content == alternate) _announced.TrySetResult();
                            }
                            line.Clear();
                            oversized = false;
                        }
                        else if (line.Length < 1024) line.Append(buffer[i]);
                        else oversized = true;
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
        }

        private async Task DrainStderrAsync()
        {
            try { await _process.StandardError.BaseStream.CopyToAsync(Stream.Null, _drains.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
        }

        internal void Stop() => ProviderProcess.Stop(_process);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Stop();
            _drains.Cancel();
            Client.Dispose();
            _process.Dispose();
            _drains.Dispose();
        }
    }
}
