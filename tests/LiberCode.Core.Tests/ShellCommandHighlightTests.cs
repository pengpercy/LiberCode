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

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void HighlightsOnlyTheExactFrozenPythonHereDocumentBody(string newline)
    {
        const string frozenBody = """
            from pathlib import Path
            import json

            # print every package.json name and version
            for p in sorted(Path('.').glob('**/package.json')):
                data = json.loads(p.read_text())
                print(f"{data['name']:16} {data.get('version', '?')}")
            """;
        var header = "python3 - <<'PY'" + newline;
        var body = frozenBody.ReplaceLineEndings(newline) + newline;
        const string footer = "PY";
        var input = header + body + footer;
        var tokens = ShellCommandHighlight.Tokenize(input);
        Assert.Equal(input, string.Concat(tokens.Select(token => token.Text)));
        Assert.Contains(new("from", ShellCommandTokenKind.Keyword), tokens);
        Assert.Equal(2, tokens.Count(t => t == new ShellCommandToken("import", ShellCommandTokenKind.Keyword)));
        Assert.Contains(tokens, token => token.Kind == ShellCommandTokenKind.Comment &&
            token.Text.TrimEnd('\r') == "# print every package.json name and version");
        Assert.Equal(new(footer, ShellCommandTokenKind.Command), tokens[^1]);
        var head = tokens.TakeWhile(t => t != new ShellCommandToken("from", ShellCommandTokenKind.Keyword));
        Assert.Equal(header, string.Concat(head.Select(t => t.Text)));
    }

    [Theory]
    [InlineData("python3 - <<'PY'\nimport json")]
    [InlineData("python3 - <<'PY'\nimport json\nPY extra")]
    [InlineData("python3 - <<'PY'\nimport json\nPY\nother")]
    [InlineData("python3 build.py <<'PY'\nimport json\nPY")]
    [InlineData("python3 - <<'PY'\nPY\nimport json\nPY")]
    [InlineData("python3 - <<'PY'\nimport json\nPY\r")]
    public void UnknownOrNonterminalHereDocumentsKeepTheOriginalLexing(string input) =>
        Assert.Equal(ShellCommandHighlight.Tokenize(input, escapeControls: false), ShellCommandHighlight.Tokenize(input));

    [Theory]
    [InlineData("import json\n", 1_000)]
    [InlineData("a=1\n", 900)]
    public void LargeHereDocumentsUseBoundedShellLexingAndRetainEveryCharacter(string line, int count)
    {
        var input = "python3 - <<'PY'\n" + string.Concat(Enumerable.Repeat(line, count)) + "PY";
        var expected = ShellCommandHighlight.Tokenize(input, escapeControls: false);
        var result = ShellCommandHighlight.Tokenize(input);
        Assert.Equal(expected, result);
        Assert.Equal(input, string.Concat(result.Select(t => t.Text)));
    }

    [Fact]
    public void HereDocumentUsesTheExistingVisibleControlMarkers()
    {
        var tokens = ShellCommandHighlight.Tokenize("python - <<'PY'\nimport json # \u202E\u0007\nPY");
        Assert.Equal("python - <<'PY'\nimport json # ⟦U+202E⟧␇\nPY", string.Concat(tokens.Select(t => t.Text)));
        Assert.Contains(new("import", ShellCommandTokenKind.Keyword), tokens);
    }
}
