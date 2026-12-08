using System.Net;
using System.Runtime.InteropServices;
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
    private readonly string _cachePath = NormalizeCachePath(path);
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
                    if (ReadCacheStamp() is not { Exists: true, Length: > 0 and <= MaxBytes + 4096 }) return _current;
                    using var stream = new FileStream(_cachePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (stream.Length is <= 0 or > MaxBytes + 4096) return _current;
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
            var cacheBeforeFetch = ReadCacheStamp();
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
            if (cacheBeforeFetch is { } before) SaveLastGood(body, now, before);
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

    private static string NormalizeCachePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!OperatingSystem.IsMacOS()) return full;

        // LaunchServices and TMPDIR can provide macOS's two fixed root aliases.
        // Rewrite only when the root link itself names the exact known system
        // directory; normal no-link checks still apply below that root.
        foreach (var alias in new[] { "/var", "/tmp" })
        {
            if (!full.StartsWith(alias + "/", StringComparison.Ordinal)) continue;
            var expanded = "/private" + alias;
            try
            {
                var target = new DirectoryInfo(alias).LinkTarget;
                if (string.Equals(target, expanded, StringComparison.Ordinal) ||
                    string.Equals(target, expanded[1..], StringComparison.Ordinal))
                    return expanded + full[alias.Length..];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return full;
    }

    private readonly record struct CacheStamp(bool Exists, long Length = 0, DateTime Updated = default,
        DateTime Created = default, UnixFileMode? Mode = null);

    private CacheStamp? ReadCacheStamp()
    {
        try
        {
            // Reject an existing linked leaf or ancestor. This is an app
            // cache; it must never discover a different publication target.
            var parents = new Stack<DirectoryInfo>();
            for (var dir = new DirectoryInfo(Path.GetDirectoryName(_cachePath)!); dir is not null; dir = dir.Parent)
                parents.Push(dir);
            foreach (var dir in parents)
                if (dir.LinkTarget is not null || (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0))
                    return null;

            var target = new FileInfo(_cachePath);
            if (target.LinkTarget is not null || Directory.Exists(_cachePath)) return null;
            if (!target.Exists) return new(false);
            if ((target.Attributes & FileAttributes.ReparsePoint) != 0) return null;

            const UnixFileMode permissionBits = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            UnixFileMode? mode = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(_cachePath) & permissionBits;
            return new(true, target.Length, target.LastWriteTimeUtc, target.CreationTimeUtc, mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    private void SaveLastGood(byte[] body, DateTimeOffset fetchedAt, CacheStamp before)
    {
        var directory = Path.GetDirectoryName(_cachePath)!;
        var temp = _cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var ownsTemp = false;
        try
        {
            if (ReadCacheStamp() != before) return;
            Directory.CreateDirectory(directory);
            if (ReadCacheStamp() != before) return;

            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = privateMode;
            using (var file = new FileStream(temp, options))
            {
                ownsTemp = true;
                using (var writer = new Utf8JsonWriter(file))
                {
                    writer.WriteStartObject();
                    writer.WriteString("fetchedAt", fetchedAt);
                    writer.WritePropertyName("manifest");
                    writer.WriteRawValue(body);
                    writer.WriteEndObject();
                }
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, before.Mode ?? privateMode);
                file.Flush(flushToDisk: true);
            }

            // If another save landed during this fetch, don't let the old
            // request overwrite it. There is no delayed Windows rename retry.
            if (ReadCacheStamp() != before) return;
            File.Move(temp, _cachePath, overwrite: before.Exists);
            ownsTemp = false;
            SyncCacheDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        finally
        {
            if (ownsTemp)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    // Once the replacement landed, inability to fsync this filesystem's
    // directory must not turn a successful cache publication into a failure.
    private static void SyncCacheDirectory(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                const int directoryNoFollowCloseOnExec = 0x10000 | 0x20000 | 0x80000;
                var descriptor = LinuxOpen(path, directoryNoFollowCloseOnExec);
                if (descriptor < 0) return;
                try { _ = LinuxSync(descriptor); }
                finally { _ = LinuxClose(descriptor); }
            }
            else if (OperatingSystem.IsMacOS())
            {
                const int directoryNoFollowCloseOnExec = 0x100000 | 0x100 | 0x1000000;
                var descriptor = MacOpen(path, directoryNoFollowCloseOnExec);
                if (descriptor < 0) return;
                try { _ = MacSync(descriptor); }
                finally { _ = MacClose(descriptor); }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException) { }
    }

    [DllImport("libc", EntryPoint = "open")]
    private static extern int LinuxOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "fsync")]
    private static extern int LinuxSync(int descriptor);
    [DllImport("libc", EntryPoint = "close")]
    private static extern int LinuxClose(int descriptor);
    [DllImport("libSystem.B.dylib", EntryPoint = "open")]
    private static extern int MacOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libSystem.B.dylib", EntryPoint = "fsync")]
    private static extern int MacSync(int descriptor);
    [DllImport("libSystem.B.dylib", EntryPoint = "close")]
    private static extern int MacClose(int descriptor);
}
