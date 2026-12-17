using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectLifecycleProcessTests
{
    [Fact]
    public async Task CapturesEachOwnersOutputAndCleansBackgroundChildrenOnNormalExit()
    {
        if (!OperatingSystem.IsLinux() || !ProjectLifecycleProcess.IsSupported) return;
        var a = Directory.CreateTempSubdirectory("libercode-lifecycle-a-");
        var b = Directory.CreateTempSubdirectory("libercode-lifecycle-b-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(a.FullName, "label"), "only-alpha");
            await File.WriteAllTextAsync(Path.Combine(b.FullName, "label"), "only-beta");
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            const string script = "sleep 30 & printf '%s\n' $! > child; cat label; printf '\nchecked-stderr\n' >&2; exit 9";
            var results = await Task.WhenAll(ProjectLifecycleProcess.RunAsync(a.FullName, script, budget.Token),
                ProjectLifecycleProcess.RunAsync(b.FullName, script, budget.Token));
            Assert.Equal(9, results[0].ExitCode);
            Assert.Contains("only-alpha", results[0].Output);
            Assert.Contains("checked-stderr", results[0].Output);
            Assert.DoesNotContain("only-beta", results[0].Output);
            Assert.Contains("only-beta", results[1].Output);
            Assert.DoesNotContain("only-alpha", results[1].Output);
            await AssertStoppedAsync(a.FullName, "child");
            await AssertStoppedAsync(b.FullName, "child");
        }
        finally { a.Delete(true); b.Delete(true); }
    }

    [Fact]
    public async Task CancelStopsTheScriptAndItsOrdinaryDescendantsAndDoesNotPublishLateSuccess()
    {
        if (!OperatingSystem.IsLinux() || !ProjectLifecycleProcess.IsSupported) return;
        var root = Directory.CreateTempSubdirectory("libercode-lifecycle-cancel-");
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            var run = ProjectLifecycleProcess.RunAsync(root.FullName,
                "printf '%s\n' $$ > parent; sleep 30 & printf '%s\n' $! > child; touch ready; wait; touch late",
                stop.Token);
            while (!File.Exists(Path.Combine(root.FullName, "ready")))
                await Task.Delay(10, budget.Token);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await run);
            Assert.False(File.Exists(Path.Combine(root.FullName, "late")));
            await AssertStoppedAsync(root.FullName, "parent");
            await AssertStoppedAsync(root.FullName, "child");
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task DefaultOutputLimitCountsUtf8BytesWithoutChangingTheRealExit()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectLifecycleProcess.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-lifecycle-byte-limit-");
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var input = new string('é', 10_000);
            Assert.Equal(20_000, System.Text.Encoding.UTF8.GetByteCount(input));
            var result = await ProjectLifecycleProcess.RunAsync(root.FullName, $"printf '%s' '{input}'; exit 9", budget.Token);
            Assert.Equal(9, result.ExitCode);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(result.Output) <= 16_384,
                "W1082 red: default project action stdout is limited by UTF-8 bytes after the real exit is found.");
            Assert.Equal(new string('é', 8_192), result.Output);
        }
        finally { root.Delete(true); }
    }

    private static async Task AssertStoppedAsync(string directory, string name)
    {
        var pid = (await File.ReadAllTextAsync(Path.Combine(directory, name))).Trim();
        var proc = $"/proc/{pid}/stat";
        for (var i = 0; i < 60; i++)
        {
            try
            {
                var stat = await File.ReadAllTextAsync(proc);
                if (stat[(stat.LastIndexOf(')') + 2)..].StartsWith("Z ", StringComparison.Ordinal)) return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
            await Task.Delay(20);
        }
        Assert.Fail($"Fixture process {pid} survived its owned action.");
    }
}
