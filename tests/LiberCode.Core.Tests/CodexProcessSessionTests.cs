using System.Diagnostics;
using System.Text;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexProcessSessionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("/packaged path/LiberCode.dll")]
    public void WrapperPreservesStructuredArgumentsAndTransport(string? managedEntry)
    {
        var start = new ProcessStartInfo("/provider path/codex")
        {
            WorkingDirectory = "/workspace fixture",
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        start.Environment["LIBERCODE_FIXTURE"] = "keep";
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("name=中 文; $literal");
        start.ArgumentList.Add("app-server");

        CodexProcessSession.WrapStartInfo(start, "/host path/LiberCode", managedEntry);

        Assert.Equal("/host path/LiberCode", start.FileName);
        string[] expected = ["--libercode-codex-session", "/provider path/codex", "-c", "name=中 文; $literal", "app-server"];
        if (managedEntry is not null) expected = [managedEntry, .. expected];
        Assert.Equal(expected, start.ArgumentList.ToArray());
        Assert.Equal("/workspace fixture", start.WorkingDirectory);
        Assert.Equal("keep", start.Environment["LIBERCODE_FIXTURE"]);
        Assert.True(start.RedirectStandardInput);
        Assert.True(start.RedirectStandardOutput);
        Assert.True(start.RedirectStandardError);
        Assert.NotNull(start.StandardInputEncoding);
        Assert.Empty(start.StandardInputEncoding.GetPreamble());
        Assert.False(start.UseShellExecute);
    }

    [Fact]
    public void LauncherModeMustBeFirstAndRejectsIncompleteInvocation()
    {
        Assert.False(CodexProcessSession.TryRunLauncher(["--preview", "--libercode-codex-session"], out _));
        Assert.True(CodexProcessSession.TryRunLauncher(["--libercode-codex-session"], out var code));
        Assert.Equal(126, code);
    }
}
