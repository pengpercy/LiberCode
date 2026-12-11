using System.Reflection;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class FxLocalProfileDiscoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalProfileDiscoveryTrimsItsHomeAndPreservesInteriorSpaces(bool padded)
    {
        var root = Directory.CreateTempSubdirectory("libercode-fx-profile-fixture-");
        try
        {
            var profile = Directory.CreateDirectory(Path.Combine(root.FullName, "fx local profile"));
            await File.WriteAllTextAsync(Path.Combine(profile.FullName, "settings.json"),
                """{"providers":{"local":{},"Work_2":{},"gateway":{},"CODEX":{},"not valid":{}}}""");
            // The executable is never started. This selects the exact discovery reader
            // without involving a CLI, ambient settings, backend probing or a network.
            var launch = new ProviderLaunch("not-executed", [], new Dictionary<string, string>
            {
                ["FX_HOME"] = padded ? $" \t{profile.FullName} \t" : profile.FullName
            });
            var reader = typeof(ProviderSetup).GetMethod("ReadFxConfiguredBackendsAsync", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(reader);
            var result = Assert.IsAssignableFrom<Task<string[]>>(reader.Invoke(null, [launch, CancellationToken.None]));
            Assert.Equal(new[] { "local", "Work_2" }, await result);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
