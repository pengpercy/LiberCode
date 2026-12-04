using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

/// <summary>
/// Offline, warm address-policy baseline; nothing is resolved, read from disk, or opened.
/// LIBERCODE_PERF_BASELINE=1 dotnet test tests/LiberCode.Core.Tests -c Release --no-restore
///   --filter FullyQualifiedName~PreviewAddressBatchBaselineTests --logger "console;verbosity=detailed"
/// </summary>
public sealed class PreviewAddressBatchBaselineTests(ITestOutputHelper output)
{
    private const string FixtureVersion = "preview-address-batch-v1";
    private const int Groups = 128;
    private const int CasesPerGroup = 12;
    private const int Warmups = 24;
    private const int Samples = 120;

    [Fact]
    public void BatchHasExactCanonicalAddressesAndRejectionReasons()
    {
        var cases = CreateCorpus();
        var results = new PreviewAddressResult[cases.Length];
        NormalizeBatch(cases, results);

        Assert.Equal(Groups * CasesPerGroup, cases.Length);
        Assert.Equal(Groups * 6, results.Count(result => result.IsAccepted));
        Assert.Equal(Groups, results.Count(result => result.Error == PreviewAddressError.Empty));
        Assert.Equal(Groups * 2, results.Count(result => result.Error == PreviewAddressError.Malformed));
        Assert.Equal(Groups, results.Count(result => result.Error == PreviewAddressError.UnsupportedScheme));
        Assert.Equal(Groups, results.Count(result => result.Error == PreviewAddressError.Credentials));
        Assert.Equal(Groups, results.Count(result => result.Error == PreviewAddressError.NetworkFile));
        Assert.Equal(cases.Select(item => item.Expected), results);
    }

    [LocalPreviewAddressBaseline]
    public void WarmOfflineNormalizationBatch()
    {
        var cases = CreateCorpus();
        var results = new PreviewAddressResult[cases.Length];
        var core = typeof(PreviewAddressPolicy).Assembly;
        var version = core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var configuration = core.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        var corpusBytes = Encoding.UTF8.GetBytes(string.Join('\0', cases.Select(item => item.Input)));

        output.WriteLine(FormattableString.Invariant(
            $"fixture={FixtureVersion} core={version} configuration={configuration} runtime={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} available_processors={Environment.ProcessorCount}"));
        output.WriteLine(FormattableString.Invariant(
            $"cases={cases.Length} accepted={Groups * 6} rejected={Groups * 6} utf8_bytes={corpusBytes.Length} sha256={Convert.ToHexString(SHA256.HashData(corpusBytes))} warmups={Warmups} samples={Samples} unit=ms_per_batch"));

        for (int i = 0; i < Warmups; i++)
            NormalizeBatch(cases, results);

        var timings = new double[Samples];
        for (int i = 0; i < timings.Length; i++)
        {
            var started = Stopwatch.GetTimestamp();
            NormalizeBatch(cases, results);
            timings[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        Assert.Equal(cases.Select(item => item.Expected), results);
        Array.Sort(timings);
        output.WriteLine(FormattableString.Invariant(
            $"preview-address-normalization p50={NearestRank(timings, 0.50):F3} p95={NearestRank(timings, 0.95):F3}"));
    }

    private static void NormalizeBatch(Case[] cases, PreviewAddressResult[] results)
    {
        for (int i = 0; i < cases.Length; i++)
            results[i] = PreviewAddressPolicy.Normalize(cases[i].Input);
    }

    private static double NearestRank(double[] sorted, double fraction) =>
        sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];

    private static Case[] CreateCorpus()
    {
        var cases = new List<Case>(Groups * CasesPerGroup);
        for (int i = 0; i < Groups; i++)
        {
            var id = i.ToString("D3", CultureInfo.InvariantCulture);
            var port = (5000 + i).ToString(CultureInfo.InvariantCulture);
            cases.AddRange(
            [
                Accept($" HTTPS://fixture-{id}.example.test:443/docs?id={id}#top ",
                    $"https://fixture-{id}.example.test/docs?id={id}#top"),
                Accept($"app-{id}.localhost:{port}/app", $"http://app-{id}.localhost:{port}/app"),
                Accept($"127.0.0.1:{port}/fixture-{id}", $"http://127.0.0.1:{port}/fixture-{id}"),
                Accept($"[::1]:{port}/fixture-{id}", $"http://[::1]:{port}/fixture-{id}"),
                Accept($"file:///tmp/fixture-{id}%20label.png", $"file:///tmp/fixture-{id}%20label.png"),
                Accept($"http://192.0.2.1:{port}/fixture-{id}?q=a%40b", $"http://192.0.2.1:{port}/fixture-{id}?q=a%40b"),
                Reject("   ", PreviewAddressError.Empty),
                Reject($"https://fixture-{id}.example.test:65536/", PreviewAddressError.Malformed),
                Reject($"http://fixture-{id}.example.test/line\nbreak", PreviewAddressError.Malformed),
                Reject($"ftp://fixture-{id}.example.test/pub", PreviewAddressError.UnsupportedScheme),
                Reject($"https://user:fixture@fixture-{id}.example.test/", PreviewAddressError.Credentials),
                Reject($"file://fixture-{id}.example.test/share/file.txt", PreviewAddressError.NetworkFile)
            ]);
        }

        return cases.ToArray();
    }

    private sealed record Case(string Input, PreviewAddressResult Expected);

    private static Case Accept(string input, string canonical) => new(input, new(canonical, PreviewAddressError.None));

    private static Case Reject(string input, PreviewAddressError error) => new(input, new(null, error));

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class LocalPreviewAddressBaselineAttribute : FactAttribute
    {
        public LocalPreviewAddressBaselineAttribute()
        {
            if (Environment.GetEnvironmentVariable("LIBERCODE_PERF_BASELINE") != "1")
                Skip = "Opt-in offline baseline; set LIBERCODE_PERF_BASELINE=1 to run.";
        }
    }
}
