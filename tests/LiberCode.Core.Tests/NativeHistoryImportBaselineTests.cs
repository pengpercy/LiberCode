using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

/// <summary>
/// LIBERCODE_PERF_BASELINE=1 dotnet test tests/LiberCode.Core.Tests -c Release --no-restore
/// --filter FullyQualifiedName~NativeHistoryImportBaselineTests --logger "console;verbosity=detailed"
/// Measures warm local scan and sequential read/parse, not SQLite commits, UI, provider activity or peak RSS.
/// </summary>
public sealed class NativeHistoryImportBaselineTests(ITestOutputHelper output)
{
    private const int SessionsPerDriver = 12;
    private const int TurnsPerSession = 120;
    private const int Warmups = 3;
    private const int Samples = 12;
    private const int MessageLimit = 200;
    private static readonly ProviderDriverKind[] Drivers = [ProviderDriverKind.Codex, ProviderDriverKind.Claude, ProviderDriverKind.Pi];
    private static readonly DateTimeOffset FixedWriteTime = new(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly string PayloadText = new('x', 160);

    [Fact]
    public async Task SyntheticLocalFixturesPreserveRecentTurnsWithoutResponseCopies()
    {
        using var fixture = new Fixture(sessionsPerDriver: 1);
        var candidates = await fixture.ScanAsync();
        Assert.Equal(Drivers, candidates.Select(candidate => candidate.Provider.Driver));
        foreach (var candidate in candidates)
        {
            var history = await fixture.Setup.ReadNativeSessionAsync(candidate, default);
            Assert.Equal(candidate.Id, history.Candidate.Id);
            Assert.Equal(fixture.Folder, history.Candidate.Folder);
            Assert.Equal(MessageLimit, history.Messages.Count);
            Assert.Equal("user", history.Messages[0].Role);
            Assert.Equal(Prompt(TurnsPerSession - MessageLimit / 2), history.Messages[0].Content);
            Assert.Equal("assistant", history.Messages[^1].Role);
            Assert.Equal(Answer(TurnsPerSession - 1), history.Messages[^1].Content);
        }
    }

    [LocalNativeImportBaseline]
    public async Task WarmNativeHistoryScanAndSequentialRead()
    {
        using var fixture = new Fixture(SessionsPerDriver);
        var assembly = typeof(ProviderSetup).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var configuration = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        output.WriteLine(FormattableString.Invariant(
            $"fixture=native-history-batch-v1 providers={version} configuration={configuration} runtime={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} available_processors={Environment.ProcessorCount}"));
        output.WriteLine(FormattableString.Invariant(
            $"drivers={Drivers.Length} files={fixture.Count} turns_per_file={TurnsPerSession} source_records={Drivers.Length * SessionsPerDriver * (TurnsPerSession * 2 + 1) + SessionsPerDriver * TurnsPerSession} utf8_bytes={fixture.Bytes} expected_output_messages={fixture.Count * MessageLimit} warmups={Warmups} samples={Samples} time_unit=ms_per_batch allocation_unit=process_managed_bytes_per_batch warm_fs=true"));

        for (var i = 0; i < Warmups; i++)
            Assert.Equal(fixture.Count * MessageLimit, await fixture.ReadAsync(await fixture.ScanAsync()));

        var scanMilliseconds = new double[Samples];
        var readMilliseconds = new double[Samples];
        var scanBytes = new long[Samples];
        var readBytes = new long[Samples];
        for (var i = 0; i < Samples; i++)
        {
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            var started = Stopwatch.GetTimestamp();
            var candidates = await fixture.ScanAsync();
            scanMilliseconds[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            scanBytes[i] = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            Assert.Equal(fixture.Count, candidates.Count);

            allocated = GC.GetTotalAllocatedBytes(precise: true);
            started = Stopwatch.GetTimestamp();
            var messages = await fixture.ReadAsync(candidates);
            readMilliseconds[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            readBytes[i] = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            Assert.Equal(fixture.Count * MessageLimit, messages);
        }

        Report("native-history-scan", scanMilliseconds, scanBytes);
        Report("native-history-read-parse", readMilliseconds, readBytes);

        void Report(string stage, double[] time, long[] bytes)
        {
            Array.Sort(time);
            Array.Sort(bytes);
            output.WriteLine(FormattableString.Invariant(
                $"{stage} p50_ms={Percentile(time, 0.50):F3} p95_ms={Percentile(time, 0.95):F3} p50_alloc_bytes={Percentile(bytes, 0.50)} p95_alloc_bytes={Percentile(bytes, 0.95)}"));
        }
    }

    private static T Percentile<T>(T[] sorted, double p) => sorted[(int)Math.Ceiling(sorted.Length * p) - 1];
    private static string Prompt(int turn) => $"Fixture question {turn.ToString("D3", CultureInfo.InvariantCulture)} {PayloadText}";
    private static string Answer(int turn) => $"Fixture answer {turn.ToString("D3", CultureInfo.InvariantCulture)} {PayloadText}";

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root;
        private readonly ProviderInstanceInfo[] _providers;
        public ProviderSetup Setup { get; }
        public string Folder { get; }
        public long Bytes { get; }
        public int Count { get; }

        public Fixture(int sessionsPerDriver)
        {
            _root = Directory.CreateTempSubdirectory("libercode-native-benchmark-");
            try
            {
                Folder = Path.Combine(Path.GetPathRoot(_root.FullName)!, "libercode-inert-history-bench-project");
                Setup = new ProviderSetup(_root.FullName);
                _providers = new ProviderInstanceInfo[Drivers.Length];
                Count = Drivers.Length * sessionsPerDriver;
                ulong serial = 0;
                for (var i = 0; i < Drivers.Length; i++)
                {
                    var driver = Drivers[i];
                    var home = _root.CreateSubdirectory(driver.ToString());
                    var sessions = home.CreateSubdirectory(driver == ProviderDriverKind.Claude ? "projects" : "sessions")
                        .CreateSubdirectory("synthetic-project");
                    _providers[i] = new($"baseline-{driver}", driver, driver.ToString(), "", false, false, [],
                        new ProviderConfiguration(HomePath: home.FullName));
                    for (var j = 0; j < sessionsPerDriver; j++)
                    {
                        var id = "session-" + (++serial).ToString("D3", CultureInfo.InvariantCulture);
                        var file = Path.Combine(sessions.FullName, id + ".jsonl");
                        WriteHistory(file, driver, id, Folder);
                        File.SetLastWriteTimeUtc(file, FixedWriteTime.UtcDateTime);
                        Bytes += new FileInfo(file).Length;
                    }
                }
            }
            catch
            {
                _root.Delete(recursive: true);
                throw;
            }
        }

        public async Task<IReadOnlyList<NativeSessionCandidate>> ScanAsync()
        {
            var result = new List<NativeSessionCandidate>(Count);
            foreach (var provider in _providers)
                result.AddRange(await Setup.ScanNativeSessionsAsync(provider, default));
            return result;
        }

        public async Task<int> ReadAsync(IReadOnlyList<NativeSessionCandidate> candidates)
        {
            var messages = 0;
            foreach (var candidate in candidates)
                messages += (await Setup.ReadNativeSessionAsync(candidate, default)).Messages.Count;
            return messages;
        }

        public void Dispose() => _root.Delete(recursive: true);

        private static void WriteHistory(string file, ProviderDriverKind driver, string id, string folder)
        {
            using var writer = new StreamWriter(file) { NewLine = "\n" };
            void Write<T>(T item) => writer.WriteLine(JsonSerializer.Serialize(item));
            if (driver == ProviderDriverKind.Codex)
                Write(new { type = "session_meta", payload = new { id, cwd = folder } });
            else
                Write(new { type = "session", id, cwd = folder });
            for (var turn = 0; turn < TurnsPerSession; turn++)
            {
                var prompt = Prompt(turn);
                var answer = Answer(turn);
                switch (driver)
                {
                    case ProviderDriverKind.Codex:
                        Write(new { type = "event_msg", payload = new { type = "user_message", message = prompt } });
                        Write(new { type = "response_item", payload = new { type = "message", role = "user", content = prompt } });
                        Write(new { type = "response_item", payload = new { type = "message", role = "assistant", content = answer } });
                        break;
                    case ProviderDriverKind.Claude:
                        Write(new { type = "user", sessionId = id, cwd = folder, message = new { role = "user", content = prompt } });
                        Write(new { type = "assistant", sessionId = id, cwd = folder, message = new { role = "assistant", content = answer } });
                        break;
                    case ProviderDriverKind.Pi:
                        var user = "u" + turn.ToString(CultureInfo.InvariantCulture);
                        var assistant = "a" + turn.ToString(CultureInfo.InvariantCulture);
                        var parent = turn == 0 ? id : "a" + (turn - 1).ToString(CultureInfo.InvariantCulture);
                        Write(new { type = "message", id = user, parentId = parent, message = new { role = "user", content = prompt } });
                        Write(new { type = "message", id = assistant, parentId = user, message = new { role = "assistant", content = answer } });
                        break;
                }
            }
        }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class LocalNativeImportBaselineAttribute : FactAttribute
    {
        public LocalNativeImportBaselineAttribute()
        {
            if (Environment.GetEnvironmentVariable("LIBERCODE_PERF_BASELINE") != "1")
                Skip = "Opt-in offline baseline; set LIBERCODE_PERF_BASELINE=1 to run.";
        }
    }
}
