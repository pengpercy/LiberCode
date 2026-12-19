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
    [InlineData("sudo git status", "sudo")]
    [InlineData("command sudo\n>out git status", "sudo")]
    [InlineData("2 >err git status", "2")]
    [InlineData("exec_command", null)]
    [InlineData("/bin/bash -lc '", null)]
    [InlineData("$(unknown)", null)]
    [InlineData("", null)]
    public void CompactIndicatorShowsOnlyTheExecutable(string input, string? expected) =>
        Assert.Equal(expected, CommandActivityProgram.FromCommand(input));

    [Theory]
    [InlineData(">\"\" git status", "git")]
    [InlineData("2>'' git status", "git")]
    [InlineData("nohup >\"\" git status", "git")]
    [InlineData("command sudo >\"\" git status", "git")]
    [InlineData("command nohup 2>err git status", "git")]
    [InlineData("command nohup > out git status", "git")]
    [InlineData("command <<<\"\" -p git status", "git")]
    [InlineData("builtin <<<\"\" -- echo hi", "echo")]
    public void SkipsLeadingLiteralRedirectionsBeforeChoosingALabel(string input, string expected) =>
        Assert.Equal(expected, CommandActivityProgram.FromCommand(input));

    [Theory]
    [InlineData(">")]
    [InlineData(">>")]
    [InlineData("<<EOF git status")]
    [InlineData(">\" git status")]
    [InlineData("2>&1 git status")]
    [InlineData(">\noutput git status")]
    [InlineData("> output\ngit status")]
    [InlineData("> output # comment\ngit status")]
    [InlineData("> /tmp/$(opaque) git status")]
    [InlineData("> /tmp/* git status")]
    [InlineData("nohup\n>out git status")]
    [InlineData("nohup # end\n>out git status")]
    [InlineData("command >\"\" -v git")]
    [InlineData("command -p <<<\"\" -V git")]
    public void UncertainRedirectsAndLookupsDoNotAdvertiseAProgram(string input) =>
        Assert.Null(CommandActivityProgram.FromCommand(input));
}
