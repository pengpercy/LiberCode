using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CursorSdkRuntimeTests
{
    [Theory]
    [InlineData("v22.12.19", 0, CursorSdkRuntimeProblem.BelowMinimum)]
    [InlineData("v22.13.0", 0, null)]
    [InlineData("v24.0.0", 0, null)]
    [InlineData("v24.0.0", 9, CursorSdkRuntimeProblem.Unverified)]
    [InlineData("v22.13.0-rc.1", 0, CursorSdkRuntimeProblem.Unverified)]
    [InlineData("oversized", 0, CursorSdkRuntimeProblem.Unverified)]
    [InlineData(null, 0, CursorSdkRuntimeProblem.Missing)]
    public async Task CachedSdkStillChecksRuntimeWithoutChangingVerifiedCache(
        string? output, int exitCode, CursorSdkRuntimeProblem? expected)
    {
        if (OperatingSystem.IsWindows() && output is not null) return;
        var folder = Directory.CreateTempSubdirectory("libercode-cursor-node-fixture-");
        try
        {
            var pin = ProviderSetup.CursorSdkVersion;
            var cache = Path.Combine(folder.FullName, "cursor-sdk", pin);
            var package = Path.Combine(cache, "node_modules", "@cursor", "sdk", "package.json");
            var receipt = Path.Combine(cache, "ready");
            var bridge = Path.Combine(cache, "cursor-sdk.mjs");
            Directory.CreateDirectory(Path.GetDirectoryName(package)!);
            var pkgJson = $$"""{"name":"@cursor/sdk","version":"{{pin}}"}""";
            File.WriteAllText(package, pkgJson);
            File.WriteAllText(receipt, pin);
            File.WriteAllText(bridge, "// verified fixture remains unchanged");
            var setup = new ProviderSetup(folder.FullName);
            Assert.True(setup.HasPinnedCursorSdkFiles());

            string? node = null;
            if (output is not null)
            {
                node = Path.Combine(folder.FullName, "fixture-node");
                var safeFixtureValue = output == "oversized" ? new string('X', 4096) + "internal-marker" : output;
                await File.WriteAllTextAsync(node, $$"""
                    #!/bin/sh
                    [ "$1" = '--version' ] || exit 10
                    printf '%s\n' '{{safeFixtureValue}}'
                    printf '%s\n' 'internal-marker' >&2
                    exit {{exitCode}}
                    """ + "\n");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(node, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            if (expected is { } reason)
            {
                var error = await Assert.ThrowsAsync<CursorSdkRuntimeException>(() => setup.InstallCursorSdkAsync(node, default));
                Assert.Equal(reason, error.Problem);
                Assert.Contains("22.13", error.Message);
                Assert.DoesNotContain("internal-marker", error.Message);
                Assert.InRange(error.Message.Length, 1, 150);
            }
            else await setup.InstallCursorSdkAsync(node, default);

            Assert.True(setup.HasPinnedCursorSdkFiles());
            Assert.Equal(pkgJson, File.ReadAllText(package));
            Assert.Equal(pin, File.ReadAllText(receipt));
            Assert.Equal("// verified fixture remains unchanged", File.ReadAllText(bridge));
        }
        finally { folder.Delete(recursive: true); }
    }
}
