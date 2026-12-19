using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ShellCommandDisplayTests
{
    [Fact]
    public void ShowsFrozenIntactRedactedZshBodyWithoutDecoding()
    {
        const string body = """curl -H "Authorization: Bearer [REDACTED_SECRET]" https://example.com""";
        const string raw = "/bin/zsh -lc '" + body + "'";
        Assert.Equal(body, ShellCommandDisplay.ForWorkLog(raw));
        foreach (var unchanged in new[]
        {
            "/bin/zsh -lc 'git status'", raw + " other", raw + "'more'",
            "/bin/zsh -lc 'a [REDACTED_SECRET]\u202eb'", "/bin/zsh -lc 'a [REDACTED_SECRET]\nb'",
            "zsh -lc '" + body + "'"
        })
            Assert.Equal(unchanged, ShellCommandDisplay.ForWorkLog(unchanged));
    }

    [Fact]
    public void ShowsTheFrozenLiteralBashBodyWithoutInterpretingOtherForms()
    {
        Assert.Equal("printf ok", ShellCommandDisplay.ForWorkLog("bash -eo pipefail -c \"printf ok\""));
        foreach (var raw in new[]
        {
            "printf ok", "bash -eo pipefail -c \"printf  ok\" extra",
            "bash -eo pipefail -c \"printf $NAME\"", "bash -eo pipefail -c \"printf \\n\"",
            "bash -eo pipefail -c \"printf ok", "bash -eo pipefail -c \"\"", "bash -eo pipefail -c -"
        })
            Assert.Equal(raw, ShellCommandDisplay.ForWorkLog(raw));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -Command \"Get-Date -Format 'yyyy-MM-dd HH:mm:ss'\"", "Get-Date -Format 'yyyy-MM-dd HH:mm:ss'")]
    [InlineData("cmd.exe /c \"npm test\"", "npm test")]
    [InlineData("pwsh -NoProfile -Command -", "pwsh -NoProfile -Command -")]
    public void ShowsTheExactFrozenWindowsWrapperBody(string input, string expected) =>
        Assert.Equal(expected, ShellCommandDisplay.ForWorkLog(input));

    [Theory]
    [InlineData("cmd.exe /c \"npm %TOKEN%\"")]
    [InlineData("pwsh.exe -Command \"echo $env:USER\"")]
    [InlineData("cmd.exe /c \"npm test\" extra")]
    [InlineData("pwsh.exe -Command \"'unfinished\"")]
    [InlineData("pwsh.exe -Command \"Get-Date")]
    [InlineData("pwsh.exe -Command \"-\"")]
    [InlineData("cmd.exe /c \"npm\u202Etest\"")]
    [InlineData("\"\\\\host\\share\\cmd.exe\" /c \"npm test\"")]
    [InlineData(" cmd.exe /c \"npm test\"")]
    public void DoesNotExtractDynamicOrMalformedWindowsBodies(string input) =>
        Assert.Equal(input, ShellCommandDisplay.ForWorkLog(input));
}
