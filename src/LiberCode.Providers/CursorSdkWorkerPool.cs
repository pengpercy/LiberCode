using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    // One lifetime per Cursor driver/router. Each leased worker holds at most one agent.
    internal sealed class CursorSdkWorkerPool : IDisposable
    {
        private readonly object _gate = new();
        private readonly List<IdleWorker> _idle = [];
        private readonly Dictionary<string, RpcProcess?> _active = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private readonly CancellationTokenSource _shutdown = new();
        private bool _disposed;
        private static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(30);
        private const int IdleLimit = 4;
        private const long MaximumAgeMs = 5 * 60 * 1000;

        internal sealed record Rental(RpcProcess Process, string? Store, string? Scope, long Started, bool Reused = false, string? NativeId = null);
        private sealed class IdleWorker(Rental rental)
        {
            public Rental Rental { get; } = rental;
            public Timer? Expiry { get; set; }
        }

        public CancellationToken Lifetime { get; }
        public CursorSdkWorkerPool() => Lifetime = _shutdown.Token;

        public void Dispose()
        {
            IdleWorker[] idle;
            RpcProcess[] active;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                idle = _idle.ToArray();
                active = _active.Values.OfType<RpcProcess>().ToArray();
                _idle.Clear();
            }
            _shutdown.Cancel();
            foreach (var worker in idle)
            {
                worker.Expiry?.Dispose();
                worker.Rental.Process.Dispose();
            }
            // Interrupt even if the caller hasn't resumed or disposed its async iterator.
            foreach (var worker in active) worker.Stop();
        }

        public Rental? TryRent(ProviderLaunch launch, ProviderTurnRequest request, string store, bool warm, CancellationToken ct)
        {
            store = Path.GetFullPath(store);
            var start = StartInfo(launch, [], rpc: true);
            var scope = warm ? WorkerScope(start, request, store) : null;
            List<IdleWorker> retired = [];
            Rental? previous = null;
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, this);
                // Match on the store regardless of credential/owner changes: never write it from two processes.
                if (!_active.TryAdd(store, null)) return null;
                for (var index = _idle.Count - 1; index >= 0; index--)
                {
                    var candidate = _idle[index];
                    if (!_active.Comparer.Equals(candidate.Rental.Store, store)) continue;
                    _idle.RemoveAt(index);
                    if (scope is not null && candidate.Rental.Scope == scope &&
                        candidate.Rental.NativeId is { } nativeId && string.Equals(nativeId, request.ResumeSessionId, StringComparison.Ordinal) &&
                        Environment.TickCount64 - candidate.Rental.Started < MaximumAgeMs &&
                        !candidate.Rental.Process.HasExited)
                    {
                        candidate.Expiry?.Dispose();
                        previous = candidate.Rental;
                    }
                    else retired.Add(candidate);
                }
            }
            foreach (var idle in retired) Retire(idle);
            RpcProcess? process = previous?.Process;
            try
            {
                ct.ThrowIfCancellationRequested();
                // This turn has not sent a frame yet. Once it sends, no retry is allowed.
                process ??= new RpcProcess(start, isCodexAppServer: false, local: true, ct, discardError: true);
                lock (_gate)
                {
                    ct.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _active[store] = process;
                }
                return previous is not null ? previous with { Reused = true } : new(process, store, scope, Environment.TickCount64);
            }
            catch
            {
                process?.Dispose();
                lock (_gate) _active.Remove(store);
                throw;
            }
        }

        private static string WorkerScope(ProcessStartInfo start, ProviderTurnRequest request, string store)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Add("CursorWorker v1");
            AddFile(start.FileName);
            Add(start.WorkingDirectory);
            foreach (var argument in start.ArgumentList) Add(argument);
            AddFile(start.ArgumentList[0]); // embedded bridge version on disk
            Add(request.Selection.InstanceId);
            Add(request.ConversationOwnerId ?? "");
            Add(Path.GetFullPath(request.WorkingDirectory));
            Add(store);
            Add(request.RuntimeMode.ToString());
            Add(request.InteractionMode.ToString());
            // A per-turn MCP endpoint belongs to the new Agent, not to its host process.
            // Hash effective credentials/proxies/environment instead of retaining them as keys.
            foreach (var (key, value) in start.Environment.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                Add(key);
                Add(value ?? "");
            }
            return Convert.ToHexString(hash.GetHashAndReset());

            void AddFile(string location)
            {
                var file = new FileInfo(location);
                Add(file.FullName);
                Add(file.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Add(file.Exists ? file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
            }

            void Add(string value)
            {
                var bytes = Encoding.UTF8.GetBytes(value);
                Span<byte> size = stackalloc byte[sizeof(int)];
                BinaryPrimitives.WriteInt32LittleEndian(size, bytes.Length);
                hash.AppendData(size);
                hash.AppendData(bytes);
            }
        }

        public bool TryReturn(Rental rental)
        {
            if (rental.Scope is null || rental.Store is null || rental.NativeId is null ||
                Environment.TickCount64 - rental.Started >= MaximumAgeMs) return false;
            List<IdleWorker> evicted = [];
            lock (_gate)
            {
                if (_disposed) return false;
                _active.Remove(rental.Store);
                while (_idle.Count >= IdleLimit)
                {
                    evicted.Add(_idle[0]);
                    _idle.RemoveAt(0);
                }
                var idle = new IdleWorker(rental);
                _idle.Add(idle);
                idle.Expiry = new Timer(_ => Expire(idle), null, IdleTime, Timeout.InfiniteTimeSpan);
            }
            foreach (var idle in evicted) Retire(idle);
            return true;
        }

        public void Release(Rental rental)
        {
            if (rental.Store is not { } store) return;
            lock (_gate) _active.Remove(store);
        }

        private void Expire(IdleWorker idle)
        {
            lock (_gate)
                if (!_idle.Remove(idle)) return;
            Retire(idle);
        }

        private static void Retire(IdleWorker idle)
        {
            idle.Expiry?.Dispose();
            _ = RetireAsync();

            async Task RetireAsync()
            {
                var worker = idle.Rental.Process;
                try { await FinishCursorSdkWorkerAsync(worker, abort: false, shutdown: true); }
                catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { worker.Dispose(); }
            }
        }
    }
}
