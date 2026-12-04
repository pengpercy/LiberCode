using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpRegistryCacheTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrCancelledDistributionUpdatePreservesVerifiedPriorVersionAndCleansStaging(bool cancel)
    {
        var folder = Directory.CreateTempSubdirectory("libercode-acp-cache-");
        try
        {
            var provider = new ProviderSetup(folder.FullName);
            var distribution = new AcpRegistryDistribution("binary", "", "", "", "", [], []);
            var current = new AcpRegistryAgent("fixture-agent", "Fixture", "1.0", "", [distribution]);
            var next = current with { Version = "2.0" };
            var oldContents = "";
            await provider.InstallRegistryAgentAsync(current, distribution, (contents, _) =>
            {
                oldContents = contents;
                return Task.FromResult((WriteExecutable(contents, "previous version"), false));
            }, default);
            var firstReceipt = Path.Combine(Path.GetDirectoryName(oldContents)!, "install.json");
            var originalReceipt = File.ReadAllBytes(firstReceipt);
            var priorInstance = Instance(current);
            var priorLaunch = Assert.IsType<ProviderLaunch>(provider.CreateLaunch(priorInstance, ""));

            using var cancellation = new CancellationTokenSource();
            string? incomplete = null;
            async Task Update()
            {
                await provider.InstallRegistryAgentAsync(next, distribution, (contents, _) =>
                {
                    incomplete = contents;
                    var partial = WriteExecutable(contents, "partial update");
                    if (!cancel) throw new IOException("Synthetic staging failure.");
                    cancellation.Cancel();
                    return Task.FromResult((partial, false));
                }, cancellation.Token);
            }

            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(Update);
            else await Assert.ThrowsAsync<IOException>(Update);

            Assert.NotNull(incomplete);
            Assert.False(Directory.Exists(incomplete));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(incomplete)!));
            Assert.Null(provider.CreateLaunch(Instance(next), ""));
            Assert.Equal(originalReceipt, File.ReadAllBytes(firstReceipt));
            var restarted = new ProviderSetup(folder.FullName);
            Assert.Equal(priorLaunch.Executable, restarted.CreateLaunch(priorInstance, "")?.Executable);
            Assert.Equal("previous version", File.ReadAllText(priorLaunch.Executable));

            await restarted.InstallRegistryAgentAsync(next, distribution, (contents, _) =>
                Task.FromResult((WriteExecutable(contents, "updated version"), false)), default);
            Assert.Equal("updated version", File.ReadAllText(restarted.CreateLaunch(Instance(next), "")!.Executable));
            Assert.Equal(originalReceipt, File.ReadAllBytes(firstReceipt));
        }
        finally { folder.Delete(recursive: true); }

        static ProviderInstanceInfo Instance(AcpRegistryAgent agent) => new("fixture", ProviderDriverKind.AcpRegistry,
            agent.Name, "", false, false, [], new(RegistryAgentId: agent.Id, RegistryVersion: agent.Version, RegistryDistribution: "binary"));

        static string WriteExecutable(string directory, string value)
        {
            var path = Path.Combine(directory, OperatingSystem.IsWindows() ? "fixture.exe" : "fixture");
            File.WriteAllText(path, value);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }
    }
}
