using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderSetupTests
{
    [Fact]
    public void ClearingAnUnsetSecretDoesNotRequireAnExistingDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var secrets = new ProviderSecrets(directory);
        secrets.Write("claude", "");
        Assert.Equal("", secrets.Read("claude"));
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task ConfiguredExecutableAndProfileAreUsedForBothProbeAndLogin()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-provider-test-");
        try
        {
            var binary = Path.Combine(directory.FullName, "alternate claude");
            var profile = Path.Combine(directory.FullName, "claude profile");
            await File.WriteAllTextAsync(binary, """
                #!/bin/sh
                if [ "$1 $2" = 'auth status' ]; then
                    [ "$CLAUDE_CONFIG_DIR" = "$(dirname "$0")/claude profile" ] || exit 3
                    printf '%s\n' '{"loggedIn":true}'
                else
                    read -r request
                    printf '%s\n' '{"type":"control_response","response":{"request_id":"models","response":{"models":[{"value":"custom-claude","displayName":"Custom Claude"}]}}}'
                fi
                """);
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Claude) with
            {
                Configuration = new(BinaryPath: binary, HomePath: profile, LoginMethod: "console")
            };
            var setup = new ProviderSetup(directory.FullName);
            var detected = await setup.DetectAsync(instance, "");
            Assert.Equal(ProviderHealth.Ready, detected.Health);
            Assert.Equal(binary, detected.Executable);
            Assert.Equal("custom-claude", Assert.Single(detected.Instance.Models).Id);
            var login = Assert.IsType<ProviderLaunch>(setup.CreateLogin(instance));
            Assert.Equal(binary, login.Executable);
            Assert.Equal(profile, login.Environment["CLAUDE_CONFIG_DIR"]);
            Assert.Equal(new[] { "auth", "login", "--console" }, login.Arguments);

            var invalidPath = instance with { Configuration = new(BinaryPath: Path.Combine(directory.FullName, "missing")) };
            var missing = await setup.DetectAsync(invalidPath, "");
            Assert.Equal(ProviderHealth.Missing, missing.Health);
            Assert.Empty(missing.Instance.Models);
        }
        finally { directory.Delete(recursive: true); }
    }
}
