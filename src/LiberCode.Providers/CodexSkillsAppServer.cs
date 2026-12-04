using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private readonly CodexSkillsLease _codexSkills = new();

    public bool EnableCodexSkillsAppServerReuse { get; init; }
    internal TimeSpan CodexSkillsIdleTimeout { get; init; } = TimeSpan.FromSeconds(30);

    // MainWindow's lifetime owns the only retained read-only provider process.
    public void CloseCodexSkillsAppServer() => _codexSkills.Close();

    internal void InvalidateCodexSkillsAppServer() => _codexSkills.Invalidate();

    internal async Task<JsonElement> ReadCodexSkillsAsync(ProviderInstanceInfo instance, ProviderLaunch launch,
        string directory, CancellationToken ct)
    {
        launch = CodexAppServerStartup.ForStartupProbe(launch, launch.Arguments);
        var request = "\"method\":\"skills/list\",\"params\":{\"cwds\":[" + Quote(directory) + "]";
        if (launch.Remote is null)
            launch = PrepareProbeLaunch(launch, offlineExecutableResolution: true)!;
        if (EnableCodexSkillsAppServerReuse && launch.Remote is null)
        {
            if (_codexSkills.Generation is not { } generation) return default;
            var start = StartInfo(launch, ["app-server"], rpc: true, directory);
            CodexProcessSession.ApplyLocalEnvironment(start);
            if (TryCodexAppServerScope(instance.InstanceId, instance.Configuration, start) is { } scope)
                return await _codexSkills.ReadAsync(scope, generation, start, request + ",\"forceReload\":true}",
                    CodexSkillsIdleTimeout, ct).ConfigureAwait(false);
        }

        // Preserve one-shot behavior if local identity cannot be established, or
        // when launching via SSH. Neither route can enter the warm slot.
        using var rpc = new RpcProcess(launch, ["app-server"], ct, directory);
        if (!await InitializeCodexAsync(rpc, ct)) return default;
        var result = Field(await rpc.RequestAsync(request + "}", false, ct), "result");
        if (Field(result, "data").ValueKind == JsonValueKind.Array)
            await rpc.CompleteSuccessfulLocalCodexProbeAsync(ct);
        return result;
    }

    internal static string? TryCodexAppServerScope(string instanceId, ProviderConfiguration? configuration, ProcessStartInfo start)
    {
        try
        {
            if (!Path.IsPathFullyQualified(start.FileName) || !Path.IsPathFullyQualified(start.WorkingDirectory)) return null;
            using var scope = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var workspace = Path.GetFullPath(start.WorkingDirectory);
            Add(Path.GetFullPath(start.FileName));
            Add(workspace);
            Add(instanceId);
            Add(configuration?.LoginMethod ?? "");
            Add(configuration?.CredentialProfileId ?? "");
            foreach (var arg in start.ArgumentList) { Add("arg"); Add(arg); }
            foreach (var (key, value) in start.Environment.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                Add("env"); Add(key); Add(value is null ? "null" : "value"); Add(value ?? "");
            }

            start.Environment.TryGetValue("CODEX_HOME", out var configuredHome);
            start.Environment.TryGetValue(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME", out var userHome);
            if (string.IsNullOrEmpty(userHome))
                userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(configuredHome) && string.IsNullOrEmpty(userHome)) return null;
            var home = Path.GetFullPath(string.IsNullOrEmpty(configuredHome) ? Path.Combine(userHome, ".codex") : configuredHome, workspace);
            Add(home);
            Stamp(new FileInfo(start.FileName));
            var homeInfo = new DirectoryInfo(home);
            Add(homeInfo.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? homeInfo.FullName);
            foreach (var file in new[] { "config.toml", "requirements.toml", "auth.json", ".env" })
                Stamp(new FileInfo(Path.Combine(home, file)));

            // Project-level trust or config can change independently of the
            // provider profile. Never read credential contents for the cache key.
            var depth = 0;
            for (var folder = new DirectoryInfo(workspace); folder is not null; folder = folder.Parent)
            {
                if (++depth > 64) return null;
                Add(folder.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? folder.FullName);
                Stamp(new FileInfo(Path.Combine(folder.FullName, ".codex", "config.toml")));
            }

            return Convert.ToHexString(scope.GetHashAndReset());

            void Add(string value)
            {
                var bytes = Encoding.UTF8.GetBytes(value);
                Span<byte> count = stackalloc byte[sizeof(int)];
                BinaryPrimitives.WriteInt32LittleEndian(count, bytes.Length);
                scope.AppendData(count);
                scope.AppendData(bytes);
            }

            void Stamp(FileInfo file)
            {
                Add(file.FullName);
                if (!file.Exists)
                {
                    Add("not-present");
                    return;
                }
                var target = file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? file;
                Add(target.FullName);
                Add(target.Length.ToString(CultureInfo.InvariantCulture));
                Add(target.CreationTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                Add(target.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private sealed class CodexSkillsLease
    {
        private static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(2);
        private readonly SemaphoreSlim _lease = new(1);
        private readonly Lock _state = new();
        private readonly CancellationTokenSource _closing = new();
        private Idle? _idle;
        private int _generation;
        private bool _closed;

        public int? Generation
        {
            get { lock (_state) return _closed ? null : _generation; }
        }

        public async Task<JsonElement> ReadAsync(string scope, int generation, ProcessStartInfo start, string request,
            TimeSpan idleTimeout, CancellationToken ct)
        {
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
            await _lease.WaitAsync(operation.Token).ConfigureAwait(false);
            Entry? entry = null;
            CancellationTokenRegistration stopOnClose = default;
            try
            {
                operation.Token.ThrowIfCancellationRequested();
                if (!TryTake(generation, out var previous)) return default;
                entry = previous;
                if (entry is not null && (entry.Scope != scope || !IsUsable(entry)))
                {
                    entry.Rpc.Dispose();
                    entry = null;
                }

                if (entry is null)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var rpc = new RpcProcess(start, isCodexAppServer: true, local: true, ct: _closing.Token,
                        environmentPrepared: true, discardCodexError: true);
                    entry = new(scope, rpc, Stopwatch.GetTimestamp());
                    stopOnClose = _closing.Token.Register(rpc.Stop);
                    if (!await InitializeCodexAsync(rpc, operation.Token).ConfigureAwait(false)) return default;
                }
                else
                    stopOnClose = _closing.Token.Register(entry.Rpc.Stop);

                lock (_state)
                    if (_closed || generation != _generation) return default;

                // If the transport disappears or rejects the request, retire it.
                // Only a later independent request can reconnect; never resend this frame.
                var result = Field(await entry.Rpc.RequestAsync(request, false, operation.Token).ConfigureAwait(false), "result");
                operation.Token.ThrowIfCancellationRequested();
                if (Field(result, "data").ValueKind != JsonValueKind.Array) return default;

                lock (_state)
                {
                    if (_closed || generation != _generation) return default;
                    if (!IsUsable(entry)) return result;
                    var absoluteRemaining = MaximumAge - Stopwatch.GetElapsedTime(entry.Opened);
                    var delay = absoluteRemaining < idleTimeout ? absoluteRemaining : idleTimeout;
                    if (delay <= TimeSpan.Zero) return result;
                    var idle = new Idle(entry);
                    idle.Timer = new Timer(_ => Expire(idle), null, delay, Timeout.InfiniteTimeSpan);
                    _idle = idle;
                    entry = null; // Only the idle slot now owns the process.
                }
                return result;
            }
            finally
            {
                stopOnClose.Dispose();
                entry?.Rpc.Dispose();
                _lease.Release();
            }
        }

        private bool TryTake(int generation, out Entry? entry)
        {
            lock (_state)
            {
                entry = null;
                // A queued caller carries environment and settings from its own
                // generation; it must not start a stale process after invalidation.
                if (_closed || generation != _generation) return false;
                var idle = _idle;
                _idle = null;
                idle?.Timer?.Dispose();
                entry = idle?.Entry;
                return true;
            }
        }

        private static bool IsUsable(Entry entry) =>
            !entry.Rpc.HasExited && Stopwatch.GetElapsedTime(entry.Opened) < MaximumAge;

        public void Invalidate() => Retire(close: false);
        public void Close() => Retire(close: true);

        private void Retire(bool close)
        {
            Idle? retired;
            lock (_state)
            {
                if (_closed) return;
                _closed = close;
                _generation++;
                retired = _idle;
                _idle = null;
                retired?.Timer?.Dispose();
            }
            if (close) _closing.Cancel();
            retired?.Entry.Rpc.Dispose();
        }

        private void Expire(Idle idle)
        {
            lock (_state)
            {
                if (!ReferenceEquals(_idle, idle)) return;
                _idle = null;
                idle.Timer?.Dispose();
            }
            idle.Entry.Rpc.Dispose();
        }

        private sealed record Entry(string Scope, RpcProcess Rpc, long Opened);
        private sealed class Idle(Entry entry)
        {
            public Entry Entry { get; } = entry;
            public Timer? Timer { get; set; }
        }
    }
}
