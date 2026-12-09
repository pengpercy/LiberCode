using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeWorktreeLexicalIdentityTests
{
    [Fact]
    public void LocalMachineRecognizesEquivalentHostPathSpellingsWithoutInspectingTheFilesystem()
    {
        var (canonical, alternate, different) = OperatingSystem.IsWindows()
            ? (@"C:\fixture\checkout\feature-a", "c:/fixture/checkout/feature-a/", @"C:\fixture\checkout\feature-ab")
            : ("/fixture/checkout/feature-a", "/fixture/checkout/feature-a/", "/fixture/checkout/feature-ab");

        var machine = ProjectMachine.Local;
        Assert.True(machine.SamePath(canonical, alternate));
        Assert.True(machine.SamePath(alternate, canonical));
        Assert.False(machine.SamePath(canonical, different));

        if (!OperatingSystem.IsWindows())
            Assert.False(machine.SamePath(canonical, "/fixture/checkout/FEATURE-A"));
    }
}
