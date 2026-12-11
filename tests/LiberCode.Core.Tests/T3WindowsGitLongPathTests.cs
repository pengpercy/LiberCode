using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WindowsGitLongPathTests
{
    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task HostGitConfigurationKeepsInheritedNameAndOnlyOverridesLongPathsOnWindows(bool windows, string expected)
    {
        var root = Directory.CreateTempSubdirectory("libercode-git-longpaths-");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_CONFIG_COUNT"] = "2",
            ["GIT_CONFIG_KEY_0"] = "user.name",
            ["GIT_CONFIG_VALUE_0"] = "inherited-name",
            ["GIT_CONFIG_KEY_1"] = "core.longpaths",
            ["GIT_CONFIG_VALUE_1"] = "false",
            ["GIT_CONFIG_KEY_2"] = "user.name",
            ["GIT_CONFIG_VALUE_2"] = "outside-count"
        };
        try
        {
            Assert.Equal(expected, await Read("core.longpaths"));
            Assert.Equal("inherited-name", await Read("user.name"));
            Assert.Equal("false", environment["GIT_CONFIG_VALUE_1"]);
        }
        finally { root.Delete(recursive: true); }

        async Task<string> Read(string key)
        {
            var start = ProjectMachine.BuildLocalStartInfo(root.FullName, "git", ["config", "--get", key],
                environment, windows);
            start.Environment.Remove("GIT_CONFIG_PARAMETERS");
            var result = await ProjectMachine.RunProcessAsync(start, null, default);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.Trim();
        }
    }
}
