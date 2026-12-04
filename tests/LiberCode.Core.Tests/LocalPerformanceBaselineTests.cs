using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

/// <summary>
/// Offline warm history and sidebar-search baseline. From the repository root after restoring dependencies:
/// LIBERCODE_PERF_BASELINE=1 dotnet test tests/LiberCode.Core.Tests -c Release --no-restore
///   --filter FullyQualifiedName~LocalPerformanceBaselineTests --logger "console;verbosity=detailed"
/// Compare only within the same hardware, build configuration and fixture version.
/// </summary>
public sealed class LocalPerformanceBaselineTests(ITestOutputHelper output)
{
    private const string FixtureVersion = "sqlite-history-v1";
    private const int WarmupCount = 32;
    private const int SampleCount = 200;
    private const int TurnsPerThread = 5;
    private const string ProjectId = "baseline-project";
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly ModelSelection Selection = new("baseline-instance", ProviderDriverKind.Codex, "baseline-model", "");

    [LocalBaselineTheory]
    [InlineData(1_000)]
    [InlineData(10_000)]
    public void WarmTranscriptLookupAndSidebarRanking(int threadCount)
    {
        var directory = Directory.CreateTempSubdirectory("libercode-perf-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "baseline.db"));
            var threads = Enumerable.Range(0, threadCount).Select(CreateThread).ToArray();
            Assert.Equal(threadCount, store.ImportProjectHistory(ProjectId, directory.FullName, new(), threads));

            var assembly = typeof(SqliteOrchestrationEngine).Assembly;
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var configuration = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
            output.WriteLine(FormattableString.Invariant(
                $"fixture={FixtureVersion} core={version} configuration={configuration} runtime={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} available_processors={Environment.ProcessorCount}"));
            output.WriteLine(FormattableString.Invariant(
                $"threads={threadCount} messages={threadCount * TurnsPerThread * 2} warmup_per_path={WarmupCount} samples_per_path={SampleCount} unit=ms"));

            // Fixed nonsequential access patterns avoid benchmarking the same transcript repeatedly.
            // Query text, IDs and validation all remain outside each measured operation.
            var ids = Enumerable.Range(0, SampleCount + WarmupCount)
                .Select(index => ThreadId(Pick(index, threadCount))).ToArray();
            var queries = Enumerable.Range(0, SampleCount + WarmupCount)
                .Select(index => SearchMarker(Pick(index, threadCount))).ToArray();
            Measure("transcript-by-id", index => store.GetThread(ids[index]), (index, result) =>
            {
                Assert.NotNull(result);
                Assert.Equal(ids[index], result.ThreadId);
                Assert.Equal(TurnsPerThread, result.Turns.Count);
            });
            Measure("sqlite-fts-one-hit", index => store.SearchThreads(queries[index]), (index, result) =>
                Assert.Equal(ids[index], Assert.Single(result).ThreadId));
            Measure("sqlite-fts-capped-at-50", _ => store.SearchThreads("commonbaseline"), (_, result) =>
            {
                Assert.Equal(50, result.Count);
                Assert.Equal(ThreadId(threadCount - 1), result[0].ThreadId);
            });

            // Sidebar uses in-memory metadata ranking, not SQLite FTS. Measure its core
            // ranking separately without UI rendering, debounce, or dispatcher latency.
            var entries = threads.Select(thread => new ThreadSearchEntry(
                thread, thread.Title, thread.ProjectName, null, null)).ToArray();
            var sidebarQueries = Enumerable.Range(0, SampleCount + WarmupCount)
                .Select(index => new ThreadSearchQuery('"' + TitleMarker(Pick(index, threadCount)) + '"')).ToArray();
            Measure("sidebar-metadata-rank-one-hit", index => sidebarQueries[index].RankMetadata(entries), (index, result) =>
                Assert.Equal(ids[index], Assert.Single(result).Entry.Thread.ThreadId));
        }
        finally { directory.Delete(recursive: true); }
    }

    private void Measure<T>(string path, Func<int, T> execute, Action<int, T> verify)
    {
        for (var index = 0; index < WarmupCount; index++)
            verify(index, execute(index));

        var timings = new double[SampleCount];
        for (var index = WarmupCount; index < WarmupCount + SampleCount; index++)
        {
            var start = Stopwatch.GetTimestamp();
            var result = execute(index);
            timings[index - WarmupCount] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            verify(index, result);
        }
        Array.Sort(timings);
        output.WriteLine(FormattableString.Invariant(
            $"{path} p50={Percentile(timings, 0.50):F3} p95={Percentile(timings, 0.95):F3}"));
    }

    private static double Percentile(double[] sorted, double fraction) =>
        sorted[(int)Math.Ceiling(fraction * sorted.Length) - 1];

    private static int Pick(int index, int threadCount) => (37 + index * 7919) % threadCount;
    private static string ThreadId(int index) => "baseline-thread-" + index.ToString("D5", CultureInfo.InvariantCulture);
    private static string TitleMarker(int index) => "baselinetitle" + index.ToString("D5", CultureInfo.InvariantCulture);
    private static string SearchMarker(int index) => "baselinemarker" + index.ToString("D5", CultureInfo.InvariantCulture);

    private static ThreadRecord CreateThread(int index)
    {
        var timestamp = BaseTime.AddSeconds(index);
        var turns = Enumerable.Range(0, TurnsPerThread).Select(turn => new ChatTurnRecord(
            $"turn-{turn}", turn == 0 ? $"Review the synthetic change {SearchMarker(index)}." : "Expand the synthetic review.",
            "Synthetic reply: investigated the sample project, summarized the change and checked an offline fixture.",
            "Baseline provider", "Baseline model", "", timestamp.ToString("O", CultureInfo.InvariantCulture), [], [])).ToArray();
        return new ThreadRecord(ThreadId(index), ProjectId, "Baseline project", "BP", $"commonbaseline offline transcript {TitleMarker(index)}",
            "Baseline device", ThreadStatus.Completed, "", Selection, RuntimeMode.Auto, InteractionMode.Default,
            false, false, [Selection.Driver], turns) { LastActivityAt = timestamp };
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class LocalBaselineTheoryAttribute : TheoryAttribute
    {
        public LocalBaselineTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("LIBERCODE_PERF_BASELINE") != "1")
                Skip = "Opt-in offline baseline; set LIBERCODE_PERF_BASELINE=1 to run.";
        }
    }
}
