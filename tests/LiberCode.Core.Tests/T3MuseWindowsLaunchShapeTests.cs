using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MuseWindowsLaunchShapeTests
{
    // The local Muse MSP launcher uses this same descriptor before Process.Start.
    // Assert only the direct executable part of frozen sdk.test.ts:196.
    [Theory]
    [InlineData(@"C:\Muse\muse.exe")]
    [InlineData("muse")]
    public void DirectExecutableStaysAnArgumentVectorWithoutShell(string executable)
    {
        var launch = new ProviderLaunch(executable, [], new Dictionary<string, string>());
        var start = ProviderSetup.StartInfo(launch, ["serve"], rpc: true, workingDirectory: @"C:\synthetic\project");

        Assert.Equal(executable, start.FileName);
        Assert.Equal(new[] { "serve" }, start.ArgumentList);
        Assert.False(start.UseShellExecute);
    }
}
