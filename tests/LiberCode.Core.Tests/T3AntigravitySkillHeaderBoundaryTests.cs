using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AntigravitySkillHeaderBoundaryTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ClosedHeaderIsReadWithoutScanningBody(string newline)
    {
        var name = "name: example";
        var prefix = string.Join(newline, "---", name, "---", new string('x', ProviderSetup.ComposerSkillHeaderLimit));
        var actual = Assert.Single(ProviderSetup.ReadComposerSkillHeader(
            prefix[..ProviderSetup.ComposerSkillHeaderLimit], requireClosed: true, atEnd: false)!);
        Assert.Equal(name, actual.TrimEnd('\r'));
    }

    [Fact]
    public void MissingOrTruncatedClosingLineDoesNotProduceAnAntigravitySkill()
    {
        const string header = "---\nname: example\n";
        Assert.Null(ProviderSetup.ReadComposerSkillHeader(header, requireClosed: true, atEnd: true));

        const string fieldPrefix = "description: ";
        var prefix = header + fieldPrefix +
            new string('x', ProviderSetup.ComposerSkillHeaderLimit - header.Length - fieldPrefix.Length - 4) + "\n---";
        Assert.Equal(ProviderSetup.ComposerSkillHeaderLimit, prefix.Length);
        Assert.Null(ProviderSetup.ReadComposerSkillHeader(prefix, requireClosed: true, atEnd: false));
        Assert.NotNull(ProviderSetup.ReadComposerSkillHeader(header + "---", requireClosed: true, atEnd: true));
        Assert.NotNull(ProviderSetup.ReadComposerSkillHeader(header, requireClosed: false, atEnd: true));
    }
}
