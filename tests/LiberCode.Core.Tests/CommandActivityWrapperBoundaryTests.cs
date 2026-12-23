using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CommandActivityWrapperBoundaryTests
{
    [Theory]
    [InlineData("timeout 1 git status", "git")]
    [InlineData("timeout 120m /usr/bin/python3 script.py", "python3")]
    [InlineData("timeout\t2h\tpython3 -V", "python3")]
    [InlineData("timeout 3d pytest -q", "pytest")]
    [InlineData("script -qec 'git status' /dev/null", "git")]
    [InlineData("script -qec \"cd ./source && pytest -q\" /dev/null", "pytest")]
    [InlineData("script -q -a /dev/null /usr/bin/git status", "git")]
    [InlineData("script\t-q\t-a\t/dev/null\tpytest -q", "pytest")]
    [InlineData("timeout 10s timeout 20s script -q -a /dev/null git status", "git")]
    public void ExplicitBoundedLiteralEnvelopesUseNativeInnerLabel(string source, string expected) =>
        Assert.Equal(expected, CommandActivityProgram.FromCommand(source));

    [Theory]
    [InlineData("timeout --signal TERM 10s git status", "timeout")]
    [InlineData("timeout -- 10s git status", "timeout")]
    [InlineData("timeout 0s git status", "timeout")]
    [InlineData("timeout -10s git status", "timeout")]
    [InlineData("timeout 1.5s git status", "timeout")]
    [InlineData("timeout 10S git status", "timeout")]
    [InlineData("timeout 1234567890s git status", "timeout")]
    [InlineData("timeout 10s", "timeout")]
    [InlineData("timeout\n10s git status", "timeout")]
    [InlineData("timeout 10s \"git status\"", "timeout")]
    [InlineData("timeout \"10s\" git status", "timeout")]
    [InlineData("timeout 10s git $ARG", "timeout")]
    [InlineData("timeout 10s git status | other", "timeout")]
    [InlineData("timeout 10s command -v git", "timeout")]
    [InlineData("\"timeout\" 10s git status", "timeout")]
    [InlineData("t\"imeout\" 10s git status", "timeout")]
    [InlineData("/usr/bin/timeout 10s git status", "timeout")]
    [InlineData("script -qec \"git status /dev/null", "script")]
    [InlineData("script -qec \"echo $ARG\" /dev/null", "script")]
    [InlineData("script -qec \"echo `value`\" /dev/null", "script")]
    [InlineData("script -qec \"git status; other\" /dev/null", "script")]
    [InlineData("script -qec \"cd /app && pytest && other\" /dev/null", "script")]
    [InlineData("script -qec \"cd - && pytest\" /dev/null", "script")]
    [InlineData("script -qec \"git status\" /tmp/output", "script")]
    [InlineData("script -qec \"git status\" /dev/null extra", "script")]
    [InlineData("script -qec \"git status\"/dev/null", "script")]
    [InlineData("script -q -a /tmp/output git status", "script")]
    [InlineData("script -q -a /dev/null \"git status\"", "script")]
    [InlineData("script -q -a /dev/null git status > out", "script")]
    [InlineData("script -q -a /dev/null command -v git", "script")]
    [InlineData("script -q -a /dev/null git\nstatus", "script")]
    [InlineData("script -q -a /dev/null git\u202estatus", "script")]
    [InlineData("script -qec \"git status\" /dev/null\nother", "script")]
    [InlineData("\"script\" -qec \"git status\" /dev/null", "script")]
    [InlineData("timeout 10s timeout 20s timeout 30s timeout 40s git status", "timeout")]
    public void AmbiguousOrUnsupportedEnvelopesPreserveTheOriginalWrapperLabel(string source, string expected) =>
        Assert.Equal(expected, CommandActivityProgram.FromCommand(source));
}
