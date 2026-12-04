using System.Net;
using System.Text.Json;

namespace LiberCode.Providers;

/// <summary>Public feed metadata only; it does not report provider authentication or model availability.</summary>
public sealed record ProviderModelManifestStatus(DateTimeOffset? LastSuccessfulFetch, bool IsStale, bool LastRefreshFailed);

/// <summary>One process-local latest-good snapshot, with an atomically replaceable offline cache.</summary>
internal sealed class ProviderModelManifestStore(string path, HttpClient client, TimeProvider clock)
{
    internal static readonly Uri Feed = new("https://raw.githubusercontent.com/pingdotgg/t3code/main/apps/server/src/provider/model-manifest.json");
    internal const int MaxBytes = 1024 * 1024;
    private static readonly TimeSpan NormalTtl = TimeSpan.FromHours(1);
    private static readonly TimeSpan InteractiveTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _refresh = new(1);
    private readonly object _gate = new();
    private ProviderManifestSnapshot? _current;
    private byte[]? _currentBody;
    private long _revision;
    public long Revision => Volatile.Read(ref _revision);
    private DateTimeOffset? _fetchedAt, _lastAttempt;
    private bool _lastRefreshFailed;

    public ProviderModelManifestStatus Status
    {
        get
        {
            // Never load a disk cache or wait on the HTTP operation from Settings.
            lock (_gate)
                return new(_fetchedAt, _fetchedAt.HasValue && !Fresh(_fetchedAt, NormalTtl, clock.GetUtcNow()), _lastRefreshFailed);
        }
    }

    public ProviderManifestSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                if (_current is not null) return _current;
                _current = ProviderManifestSnapshot.Bundled;
                try
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length > MaxBytes + 4096) return _current;
                    using var cached = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 25 });
                    if (!cached.RootElement.TryGetProperty("fetchedAt", out var fetched) || !fetched.TryGetDateTimeOffset(out var fetchedAt) ||
                        !cached.RootElement.TryGetProperty("manifest", out var manifest)) return _current;
                    var raw = System.Text.Encoding.UTF8.GetBytes(manifest.GetRawText());
                    var parsed = ProviderManifestSnapshot.Parse(raw);
                    if (parsed is null || parsed.UpdatedAt < _current.UpdatedAt) return _current;
                    _fetchedAt = fetchedAt;
                    _currentBody = raw;
                    return _current = parsed;
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    return _current;
                }
            }
        }
    }

    public async Task<bool> RefreshAsync(bool enabled, bool interactive)
    {
        if (!enabled) return false;
        await _refresh.WaitAsync().ConfigureAwait(false);
        var attempted = false;
        var succeeded = false;
        try
        {
            var current = Current;
            var now = clock.GetUtcNow();
            var ttl = interactive ? InteractiveTtl : NormalTtl;
            if (Fresh(_fetchedAt, ttl, now) || Fresh(_lastAttempt, InteractiveTtl, now)) return false;
            _lastAttempt = now;
            attempted = true;
            using var timeout = new CancellationTokenSource(FetchTimeout);
            var token = timeout.Token;
            using var response = await client.GetAsync(Feed, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes) return false;
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var block = new byte[8192];
            while (await stream.ReadAsync(block, token).ConfigureAwait(false) is var count && count != 0)
            {
                if (buffer.Length + count > MaxBytes) return false;
                buffer.Write(block, 0, count);
            }
            var body = buffer.ToArray();
            if (ProviderManifestSnapshot.Parse(body) is not { } parsed || parsed.UpdatedAt < current.UpdatedAt)
                return false;
            // A newer timestamp does not make a partial feed complete. A refresh
            // must not erase a previously known provider's entire catalog.
            if (current.Catalogs.Keys.Any(driver => !parsed.Catalogs.ContainsKey(driver))) return false;
            bool changed;
            lock (_gate)
            {
                changed = _currentBody is null || !_currentBody.AsSpan().SequenceEqual(body);
                _current = parsed;
                _currentBody = body;
                _fetchedAt = now;
                _lastRefreshFailed = false;
                succeeded = true;
                if (changed) Interlocked.Increment(ref _revision);
            }
            SaveLastGood(body, now);
            return changed;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            // Throttled and disabled requests do not erase the outcome of the
            // last actual fetch. Retain the last valid manifest on every failure.
            if (attempted && !succeeded)
            {
                lock (_gate) _lastRefreshFailed = true;
            }
            _refresh.Release();
        }
    }

    private static bool Fresh(DateTimeOffset? past, TimeSpan ttl, DateTimeOffset now) =>
        past is { } time && now >= time && now - time < ttl;

    private void SaveLastGood(byte[] body, DateTimeOffset fetchedAt)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new Utf8JsonWriter(file))
            {
                writer.WriteStartObject();
                writer.WriteString("fetchedAt", fetchedAt);
                writer.WritePropertyName("manifest");
                writer.WriteRawValue(body);
                writer.WriteEndObject();
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
