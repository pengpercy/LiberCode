using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkLogPowerShellColorBoundaryTests
{
    // Exact frozen commandLabel.test.ts:151. This is the same analysis
    // consumed by the public Tokenize path bound to the actual work log.
    [Theory]
    [InlineData("& ./build.ps1 -Release", ShellCommandDisplayLanguage.PowerShell)]
    [InlineData(@"&'C:\tools\run.ps1'", ShellCommandDisplayLanguage.PowerShell)]
    [InlineData("&>/dev/null npm test", ShellCommandDisplayLanguage.ShellScript)]
    [InlineData("&>>build.log make", ShellCommandDisplayLanguage.ShellScript)]
    public void FrozenLanguageReachesActualWorkLogTokens(string source, ShellCommandDisplayLanguage language)
    {
        var presentation = ShellCommandHighlight.Analyze(source);
        Assert.Equal(language, presentation.Language);
        Assert.Equal(presentation.Tokens.ToArray(), ShellCommandHighlight.Tokenize(source).ToArray());
        Assert.Equal(source, string.Concat(presentation.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("  &\t ./Build.PS1 -Release")]
    [InlineData("& \"C:\\Program Files\\build.ps1\" -Release")]
    [InlineData(@"& .\build.ps1 -Release")]
    [InlineData("& build.ps1")]
    public void BoundedExplicitLiteralCallsRetainExactSource(string source)
    {
        var presentation = ShellCommandHighlight.Analyze(source);
        Assert.Equal(ShellCommandDisplayLanguage.PowerShell, presentation.Language);
        Assert.Equal(source, string.Concat(presentation.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("&")]
    [InlineData("&& ./build.ps1")]
    [InlineData("echo x & ./build.ps1")]
    [InlineData("& ./build.ps1x")]
    [InlineData("& ./build.ps1; echo x")]
    [InlineData("& ./build.ps1 -Release; echo x")]
    [InlineData("& ./build.ps1 -Release | next")]
    [InlineData("& './build.ps1")]
    [InlineData("& './build.ps1'tail")]
    [InlineData("& $path")]
    [InlineData("& ./a*.ps1")]
    [InlineData("& ./a?.ps1")]
    [InlineData("& ./a`b.ps1")]
    [InlineData("& ./build.ps1 <# unclosed")]
    [InlineData("& ./build.ps1 <# outer <# inner #> #>")]
    [InlineData("& ./build.ps1 \"ambiguous`quote\"")]
    [InlineData("&\n./build.ps1")]
    [InlineData("& https://example.com/build.ps1")]
    [InlineData(@"& '\\host\share\build.ps1'")]
    [InlineData("& ./build.ps1 'can''t'")]
    [InlineData(@"& ./build.ps1 \<# note #> -Release")]
    [InlineData(@"& ./build.ps1 ""a\b""")]
    [InlineData("& ./build.ps1 <# note #>tail")]
    [InlineData("& ./build.ps1 a<# note #> -Release")]
    [InlineData("& ./build.ps1 value=# tail <# actual #> -Release")]
    [InlineData("& ./build.ps1 value\u00A0# tail <# actual #> -Release")]
    [InlineData("git status")]
    [InlineData("pwsh -NoProfile -Command -")]
    public void AmbiguousOrOrdinaryInputsKeepOriginalLexer(string source)
    {
        var presentation = ShellCommandHighlight.Analyze(source);
        Assert.Equal(ShellCommandDisplayLanguage.ShellScript, presentation.Language);
        Assert.Equal(ShellCommandHighlight.Tokenize(source, escapeControls: false).ToArray(), presentation.Tokens.ToArray());
        Assert.Equal(source, string.Concat(presentation.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ClosedBlockCommentLeavesArgumentAsOptionAndDoesNotChangeInternalShellLexer()
    {
        const string source = "& ./build.ps1 <# closed #> -Release";
        var workLog = ShellCommandHighlight.Analyze(source);
        Assert.Equal(ShellCommandDisplayLanguage.PowerShell, workLog.Language);
        Assert.Contains(new("<# closed #>", ShellCommandTokenKind.Comment), workLog.Tokens);
        Assert.Contains(new("-Release", ShellCommandTokenKind.Option), workLog.Tokens);
        var ordinaryInner = ShellCommandHighlight.Tokenize(source, escapeControls: false);
        Assert.Contains(new("# closed #> -Release", ShellCommandTokenKind.Comment), ordinaryInner);
        Assert.NotEqual(ordinaryInner.ToArray(), workLog.Tokens.ToArray());
        Assert.Equal(source, string.Concat(workLog.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void QuotedMarkerRemainsLiteralAndRealCommentRemainsIndependent()
    {
        const string source = "& ./build.ps1 '<# literal #>' <# actual #> -Release";
        var presentation = ShellCommandHighlight.Analyze(source);
        Assert.Equal(ShellCommandDisplayLanguage.PowerShell, presentation.Language);
        Assert.Contains(new("'<# literal #>'", ShellCommandTokenKind.String), presentation.Tokens);
        Assert.Equal(new("<# actual #>", ShellCommandTokenKind.Comment),
            Assert.Single(presentation.Tokens.Where(token => token.Kind == ShellCommandTokenKind.Comment)));
        Assert.Contains(new("-Release", ShellCommandTokenKind.Option), presentation.Tokens);
        Assert.Equal(source, string.Concat(presentation.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void VisibleControlsAndVeryLongInputsPreserveOriginalFallback()
    {
        const string controls = "& ./build.ps1 <# note #> \u0007\u202E";
        var presentation = ShellCommandHighlight.Analyze(controls);
        Assert.Equal(ShellCommandDisplayLanguage.ShellScript, presentation.Language);
        Assert.Equal("& ./build.ps1 <# note #> ␇⟦U+202E⟧", string.Concat(presentation.Tokens.Select(token => token.Text)));
        var large = "& ./build.ps1 " + string.Concat(Enumerable.Repeat("word ", 2_000));
        presentation = ShellCommandHighlight.Analyze(large);
        Assert.Equal(ShellCommandDisplayLanguage.ShellScript, presentation.Language);
        Assert.Equal(ShellCommandHighlight.Tokenize(large, escapeControls: false).ToArray(), presentation.Tokens.ToArray());
        Assert.Equal(large, string.Concat(presentation.Tokens.Select(token => token.Text)));
    }
}
