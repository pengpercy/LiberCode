using LiberCode.Core.Orchestration;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class CommandActivityWrapperLabelTests(ITestOutputHelper output)
{
    // Frozen packages/client-runtime/src/work-log/commandLabel.test.ts:80.
    // These are inert strings passed only to the native collapsed activity
    // label classifier; no process, shell, filesystem or provider is contacted.
    [Fact]
    public void FrozenLiteralProcessLaunchWrappersIdentifyInnerProgram()
    {
        Assert.Equal("git", CommandActivityProgram.FromCommand("git status"));
        Assert.Equal("pytest", CommandActivityProgram.FromCommand("cd /app && pytest -q"));
        Assert.Equal("sudo", CommandActivityProgram.FromCommand("sudo git status"));
        Assert.Null(CommandActivityProgram.FromCommand("command -v git"));
        output.WriteLine("native command wrapper preflight: direct program, setup, existing wrapper fallback and lookup classification remain exact");

        var cases = new (string Input, string Expected)[]
        {
            ("timeout 10s python3 script.py", "python3"),
            ("script -qec \"cd /app && pytest -q\" /dev/null", "pytest"),
            ("script -q -a /dev/null git status", "git")
        };
        var actual = cases.Select(item => CommandActivityProgram.FromCommand(item.Input)).ToArray();
        if (actual.SequenceEqual(new[] { "timeout", "script", "script" }))
            output.WriteLine("native command wrapper old outcome: timeout and both script envelopes label only their wrappers, not the inner programs");
        Assert.True(actual.SequenceEqual(cases.Select(item => item.Expected)),
            "native command wrapper red: all three frozen inert wrapper strings must label their actual inner programs");
        output.WriteLine("native command wrapper accepted: all three frozen literal process-launch envelopes identify inner programs without executing anything");
    }
}
