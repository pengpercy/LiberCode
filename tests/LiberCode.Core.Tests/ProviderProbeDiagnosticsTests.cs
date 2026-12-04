using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderProbeDiagnosticsTests
{
    [Fact]
    public async Task MissingProviderLogsFixedCodeWithoutLeakingConfiguredPath()
    {
        var codes = new List<string>();
        var setup = new ProviderSetup(Path.GetTempPath()) { OnProviderProbeDiagnostic = codes.Add };
        var template = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Fx);
        var instance = template with
        {
            Configuration = new(BinaryPath: Path.Combine(Path.GetTempPath(), "sensitive-fixture-" + Guid.NewGuid()))
        };
        var detected = await setup.DetectAsync(instance, "");
        Assert.Equal(ProviderHealth.Missing, detected.Health);
        Assert.Equal("provider.probe.executable-missing", Assert.Single(codes));
    }

    [Fact]
    public async Task OutputLimitLogsFixedCodeWithoutLeakingChildOutput()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var root = Directory.CreateTempSubdirectory("libercode-probe-log-");
        try
        {
            var file = Path.Combine(root.FullName, "fixture");
            await File.WriteAllTextAsync(file, """
                #!/bin/sh
                if [ "$1" = "--version" ]; then printf "1.2.3\n"; exit 0; fi
                awk 'BEGIN { for (i = 0; i < 370000; i++) print "sensitive-fixture-output" }' >&2
                """);
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var codes = new List<string>();
            var setup = new ProviderSetup(root.FullName) { OnProviderProbeDiagnostic = codes.Add };
            var template = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Fx);
            var detected = await setup.DetectAsync(template with { Configuration = new(BinaryPath: file) }, "");
            Assert.Equal(ProviderHealth.Unverified, detected.Health);
            Assert.Equal("provider.probe.output-limit", Assert.Single(codes));
        }
        finally { root.Delete(recursive: true); }
    }
}
