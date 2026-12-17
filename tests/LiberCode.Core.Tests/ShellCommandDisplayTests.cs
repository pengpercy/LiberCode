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
}
