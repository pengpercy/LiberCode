using System.Text;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderPlanMarkdownExportTests
{
    [Fact]
    public async Task ExportWritesExactOriginalBytesAndTruncatesObsoleteTailOfChosenFile()
    {
        const string original = "  # 中文 🧩\r\n\r\n- exact trailing spaces  \r\n";
        using var target = new MemoryStream();
        await target.WriteAsync(Encoding.UTF8.GetBytes(new string('X', 256)));
        Assert.Equal(256, target.Length);
        await ProviderPlanMarkdownExport.WriteAsync(target, ProviderPlanMarkdownExport.Encode(original));
        Assert.Equal(Encoding.UTF8.GetBytes(original), target.ToArray());
        Assert.Equal("plan.md", ProviderPlanMarkdownExport.SuggestedFileName);
    }

    [Theory]
    [InlineData("https://example.invalid/plan.md", "/tmp/plan.md")]
    [InlineData("smb://example.invalid/plan.md", "/tmp/plan.md")]
    [InlineData("file://other-device/share/plan.md", "/tmp/plan.md")]
    [InlineData("file:///tmp/plan.md", "//other-device/plan.md")]
    [InlineData("file:///tmp/plan.md", @"\\other-device\share\plan.md")]
    [InlineData("file:///tmp/plan.md", "relative.md")]
    [InlineData("file:///tmp/plan.md", null)]
    public void NonLocalSelectionIsNotWritable(string uri, string? path) =>
        Assert.False(ProviderPlanMarkdownExport.IsLocalTarget(new Uri(uri), path));

    [Fact]
    public void ExplicitNativeLocalPathIsAccepted()
    {
        var path = Path.GetFullPath(ProviderPlanMarkdownExport.SuggestedFileName);
        Assert.True(ProviderPlanMarkdownExport.IsLocalTarget(new Uri(path), path));
    }
}
