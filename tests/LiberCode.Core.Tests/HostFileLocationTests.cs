using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class HostFileLocationTests
{
    [Fact]
    public void OutsideWorkspaceHostFileLocationsStartAtTheirOwnRoot()
    {
        Assert.Equal<HostFileLocationPart>([
            new("tmp", "/tmp", false),
            new("t3-cleanup", "/tmp/t3-cleanup", false),
            new("report.md", "/tmp/t3-cleanup/report.md", true),
        ], HostFileLocation.Describe("/tmp/t3-cleanup/report.md"));
        Assert.Equal<HostFileLocationPart>([
            new("C:", @"C:\", false),
            new("Temp", @"C:\Temp", false),
            new("report.md", @"C:\Temp\report.md", true),
        ], HostFileLocation.Describe(@"C:\Temp\report.md"));
        Assert.Equal<HostFileLocationPart>([
            new("server", @"\\server", false),
            new("share", @"\\server\share", false),
            new("report.md", @"\\server\share\report.md", true),
        ], HostFileLocation.Describe(@"\\server\share\report.md"));
        Assert.Equal(HostFileLocation.Describe(@"C:\Temp\report.md").ToArray(), HostFileLocation.Describe("C:/Temp/report.md"));
        Assert.Equal(new HostFileLocationPart(@"name\literal", @"/tmp/name\literal", false),
            HostFileLocation.Describe(@"/tmp/name\literal/report.md")[1]);
    }

    [Theory]
    [InlineData(@"C:relative\report.md")]
    [InlineData(@"\\?\C:\Temp\report.md")]
    [InlineData(@"\\server\share")]
    [InlineData("/tmp/../secret")]
    [InlineData("/tmp/root/")]
    [InlineData("/tmp/bad\nname")]
    public void RejectsAmbiguousOrNonFileShapesForDisplay(string path) =>
        Assert.Empty(HostFileLocation.Describe(path));
}
