using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ShellCommandHighlightTests
{
    [Fact]
    public void HighlightsCommandsOptionsVariablesPipelinesCommentsAndKeepsExactInput()
    {
        const string input = "printf --format '%s' $NAME | grep -n 12 # literal comment\r\n  ";
        var tokens = ShellCommandHighlight.Tokenize(input);
        Assert.Equal(input, string.Concat(tokens.Select(token => token.Text)));
        var colored = tokens.Where(token => token.Kind != ShellCommandTokenKind.Plain);
        Assert.Equal(new ShellCommandToken[]
        {
            new("printf", ShellCommandTokenKind.Command), new("--format", ShellCommandTokenKind.Option),
            new("'%s'", ShellCommandTokenKind.String), new("$NAME", ShellCommandTokenKind.Variable),
            new("|", ShellCommandTokenKind.Operator), new("grep", ShellCommandTokenKind.Command),
            new("-n", ShellCommandTokenKind.Option), new("12", ShellCommandTokenKind.Number),
            new("# literal comment", ShellCommandTokenKind.Comment),
        }, colored);
    }

    [Fact]
    public void KeywordsAndBasicPowerShellRemainInertAndControlsAreVisible()
    {
        var tokens = ShellCommandHighlight.Tokenize("if Get-Item -Path $env:HOME; then Write-Output '␛'\u001b\u202e; fi");
        Assert.Contains(new("if", ShellCommandTokenKind.Keyword), tokens);
        Assert.Contains(new("$env:HOME", ShellCommandTokenKind.Variable), tokens);
        Assert.Contains(new("Get-Item", ShellCommandTokenKind.Command), tokens);
        var visible = string.Concat(tokens.Select(token => token.Text));
        Assert.Equal("if Get-Item -Path $env:HOME; then Write-Output '␛'␛⟦U+202E⟧; fi", visible);
    }

    [Fact]
    public void ExcessTokensFallBackToOnePlainRunWithoutTruncating()
    {
        var input = string.Concat(Enumerable.Repeat("echo 'quoted' | ", ShellCommandHighlight.MaximumTokens)) + "last\u0007";
        var tokens = ShellCommandHighlight.Tokenize(input);
        Assert.Equal(ShellCommandHighlight.MaximumTokens + 1, tokens.Count);
        Assert.Equal(ShellCommandTokenKind.Plain, tokens[^1].Kind);
        Assert.Equal(input[..^1] + "␇", string.Concat(tokens.Select(token => token.Text)));
    }
}
