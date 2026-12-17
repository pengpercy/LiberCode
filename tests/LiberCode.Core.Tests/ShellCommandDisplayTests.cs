using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ShellCommandDisplayTests
{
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
