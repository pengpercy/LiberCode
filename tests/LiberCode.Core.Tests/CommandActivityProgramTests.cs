using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CommandActivityProgramTests
{
    [Fact]
    public void ShellLookupDoesNotAdvertiseAnExecutedProgram()
    {
        Assert.Null(CommandActivityProgram.FromCommand("command -v git"));
        Assert.Null(CommandActivityProgram.FromCommand("command -V git"));
        Assert.Equal("git", CommandActivityProgram.FromCommand("command git status"));
        Assert.Equal("git", CommandActivityProgram.FromCommand("command -- git status"));
    }

    [Theory]
    [InlineData("rtk git status --short", "rtk")]
    [InlineData("/bin/zsh -lc 'rtk git status\nrtk git diff'", "rtk")]
    [InlineData("CI=1 env -- /usr/bin/git status", "git")]
    [InlineData("KEY='quoted sensitive words' git status", "git")]
    [InlineData("""KEY="quoted sensitive words" /bin/zsh -lc 'rtk git status'""", "rtk")]
    [InlineData("echo path; other program", "echo")]
    [InlineData("C:\\bin\\git.exe status", "git.exe")]
    [InlineData("exec_command", null)]
    [InlineData("/bin/bash -lc '", null)]
    [InlineData("$(unknown)", null)]
    [InlineData("", null)]
    public void CompactIndicatorShowsOnlyTheExecutable(string input, string? expected) =>
        Assert.Equal(expected, CommandActivityProgram.FromCommand(input));
}
