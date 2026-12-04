using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

/// <summary>
/// Offline baseline for the selectable Markdown blocks used to derive thread-find scroll targets.
/// LIBERCODE_PERF_BASELINE=1 dotnet test tests/LiberCode.Core.Tests -c Release --no-restore
///   --filter FullyQualifiedName~LongMarkdownProjectionBaselineTests --logger "console;verbosity=detailed"
/// This measures warm data preparation, not layout, rendering, scroll latency, or FPS.
/// </summary>
public sealed class LongMarkdownProjectionBaselineTests(ITestOutputHelper output)
{
    private const string FixtureVersion = "long-markdown-projection-v1";
    private const int SectionCount = 256;
    private const int WarmupCount = 24;
    private const int SampleCount = 120;
    private const string FinalAnchor = "Final viewport anchor: projected-tail-8731.";

    [Fact]
    public void LongMarkdownFixtureProjectsExactVisibleBlocksForThreadFind()
    {
        var fixture = CreateFixture();
        Assert.Equal(SectionCount * 11 + 1, fixture.Expected.Length);
        var actual = Project(fixture);
        Assert.Equal(fixture.Expected, actual);
        Assert.DoesNotContain(actual.Take(actual.Length - 1), block => block.Contains("projected-tail-8731", StringComparison.Ordinal));
        Assert.Equal(FinalAnchor, actual[^1]);
    }

    [LocalMarkdownBaseline]
    public void WarmLongMarkdownProjection()
    {
        var fixture = CreateFixture();
        var assembly = typeof(ThreadFind).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var configuration = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        var sourceBytes = Encoding.UTF8.GetBytes(fixture.Source);
        output.WriteLine(FormattableString.Invariant(
            $"fixture={FixtureVersion} core={version} configuration={configuration} runtime={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} available_processors={Environment.ProcessorCount}"));
        output.WriteLine(FormattableString.Invariant(
            $"sections={SectionCount} source_bytes={sourceBytes.Length} source_sha256={Convert.ToHexString(SHA256.HashData(sourceBytes))} output_blocks={fixture.Expected.Length} warmup={WarmupCount} samples={SampleCount} unit=ms"));

        for (var warmup = 0; warmup < WarmupCount; warmup++)
            CheckBounds(Project(fixture));

        var timings = new double[SampleCount];
        for (var index = 0; index < timings.Length; index++)
        {
            var started = Stopwatch.GetTimestamp();
            var blocks = Project(fixture);
            timings[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            CheckBounds(blocks);
        }

        Array.Sort(timings);
        output.WriteLine(FormattableString.Invariant(
            $"thread-find-visible-markdown-block-projection p50={Percentile(timings, 0.50):F3} p95={Percentile(timings, 0.95):F3}"));

        void CheckBounds(string[] blocks)
        {
            Assert.Equal(fixture.Expected.Length, blocks.Length);
            Assert.Equal(fixture.Expected[0], blocks[0]);
            Assert.Equal(FinalAnchor, blocks[^1]);
        }
    }

    private static string[] Project(Fixture fixture) =>
        ThreadFind.VisibleMarkdownBlocks(fixture.Source, fixture.Files).ToArray();

    private static double Percentile(double[] sorted, double fraction) =>
        sorted[(int)Math.Ceiling(fraction * sorted.Length) - 1];

    private static Fixture CreateFixture()
    {
        var source = new StringBuilder();
        var expected = new List<string>(SectionCount * 11 + 1);
        for (var index = 1; index <= SectionCount; index++)
        {
            var section = index.ToString("D3", CultureInfo.InvariantCulture);
            var heading = $"Review section {section}";
            var code = $"var checkpoint = \"fixture-{section}|stable\";";
            source.AppendJoin('\n',
            [
                $"### {heading}",
                "",
                "Repeat the **visible review** with [reference text](https://example.invalid/fixture) before handing back the deterministic dry run.",
                "",
                "- Read the first line.",
                "  Continue this same item before the next bullet.",
                "- Keep this item separate.",
                "",
                "```csharp",
                code,
                "```",
                "",
                "| Stage | Detail | File |",
                "| --- | :--- | ---: |",
                "| `slot|two` | safe \\| marker | [open](src/Fixture.cs:42) |"
            ]).Append("\n\n");
            expected.AddRange(
            [
                heading,
                "Repeat the visible review with reference text before handing back the deterministic dry run.",
                "Read the first line.\nContinue this same item before the next bullet.",
                "Keep this item separate.",
                code,
                "Stage", "Detail", "File",
                "slot|two", "safe | marker", "Fixture.cs:42"
            ]);
        }
        source.Append(FinalAnchor);
        expected.Add(FinalAnchor);
        return new(source.ToString(), [new("Fixture.cs", "src/Fixture.cs", "L7", "", "CS")], expected.ToArray());
    }

    private sealed record Fixture(string Source, IReadOnlyList<InlineFileReference> Files, string[] Expected);

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class LocalMarkdownBaselineAttribute : FactAttribute
    {
        public LocalMarkdownBaselineAttribute()
        {
            if (Environment.GetEnvironmentVariable("LIBERCODE_PERF_BASELINE") != "1")
                Skip = "Opt-in offline baseline; set LIBERCODE_PERF_BASELINE=1 to run.";
        }
    }
}
