using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CommandRunningLabelTests
{
    [Theory]
    [InlineData("bash -euo pipefail -c \"ls -la\"", "ls")]
    [InlineData("if test -f package.json; then vp test; fi", null)]
    [InlineData("vp test && git status", "vp")]
    [InlineData("cd packages/client-runtime && vp test run", "vp")]
    [InlineData("source ~/.nvm/nvm.sh && nvm use", "nvm")]
    [InlineData("# first comment\n  # second comment\ngit status", "git")]
    [InlineData("bash -eo unexpected -c \"echo opaque\"", null)]
    [InlineData("cd /fixture; echo opaque", null)]
    public void OnlyExtractsUnambiguousRunningLabelsFromLiteralText(string command, string? expected)
        => Assert.Equal(expected, CommandActivityProgram.FromCommand(command));
}
