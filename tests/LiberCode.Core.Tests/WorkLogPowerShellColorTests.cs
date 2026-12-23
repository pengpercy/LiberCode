using LiberCode.Core.Orchestration;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class WorkLogPowerShellColorTests(ITestOutputHelper output)
{
    // The exact frozen classifier vectors (commandLabel.test.ts:151) are inert
    // display strings. This regression exercises the existing actual work-log
    // lexer, including its visible source preservation and a miscolored comment.
    // No shell, script, path, execution, redirection or provider is invoked.
    [Fact]
    public void LiteralPowerShellCallClosesBlockCommentBeforeTrailingArgument()
    {
        var calls = new[] { "& ./build.ps1 -Release", @"&'C:\tools\run.ps1'" };
        var bash = new[] { "&>/dev/null npm test", "&>>build.log make" };
        foreach (var source in calls.Concat(bash))
            Assert.Equal(source, string.Concat(ShellCommandHighlight.Tokenize(source).Select(token => token.Text)));
        foreach (var source in bash)
        {
            var shell = source + " # regular shell comment";
            var tokens = ShellCommandHighlight.Tokenize(shell);
            Assert.Equal(shell, string.Concat(tokens.Select(token => token.Text)));
            Assert.Equal("# regular shell comment", Assert.Single(tokens.Where(token => token.Kind == ShellCommandTokenKind.Comment)).Text);
        }
        output.WriteLine("native PowerShell color preflight: exact frozen call and bash redirection source preserved, ordinary shell comments highlighted");
        var testSources = new[] { "& ./build.ps1 <# note #> -Release", @"&'C:\tools\run.ps1' <# note #> -Release" };
        var results = testSources.Select(ShellCommandHighlight.Tokenize).ToArray();
        for (var i = 0; i < results.Length; i++)
            Assert.Equal(testSources[i], string.Concat(results[i].Select(token => token.Text)));
        var comments = results.Select(tokens => Assert.Single(tokens.Where(token => token.Kind == ShellCommandTokenKind.Comment)).Text).ToArray();
        if (comments.All(text => text == "# note #> -Release"))
            output.WriteLine("native PowerShell color old outcome: both literal calls paint trailing argument as part of an already closed block comment");
        Assert.True(comments.All(text => text == "<# note #>") &&
            results.All(tokens => tokens.Any(token => token.Kind != ShellCommandTokenKind.Comment && token.Text.Contains("Release", StringComparison.Ordinal))),
            "native PowerShell color red: both literal calls must end block comment at #> and leave trailing argument outside the comment");
        output.WriteLine("native PowerShell color accepted: both exact literal calls retain source and close their true block comment");
    }
}
