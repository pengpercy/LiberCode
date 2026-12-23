using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ShellCommandHereDocumentLanguageTests
{
    [Fact]
    public void FrozenOutputFilenameChoosesTypeScriptGrammar()
    {
        const string header = "cat > src/app.ts <<'EOF'\n";
        const string body = "const a = 1;\n";
        const string footer = "EOF";
        Assert.Contains(new MarkdownCodeSpan(0, 5, MarkdownCodeTone.Keyword),
            MarkdownCodeHighlight.Tokenize("typescript", body));
        AssertBody(header, body, footer,
            [
                new("const", ShellCommandTokenKind.Keyword),
                new(" a ", ShellCommandTokenKind.Plain),
                new("=", ShellCommandTokenKind.Operator),
                new(" ", ShellCommandTokenKind.Plain),
                new("1", ShellCommandTokenKind.Number),
                new(";\n", ShellCommandTokenKind.Plain),
            ],
            "native frozen heredoc filename: exact TypeScript body grammar missing");
    }

    [Fact]
    public void FrozenExplicitDelimiterChoosesYamlGrammar()
    {
        const string header = "kubectl apply -f - <<'YAML'\n";
        const string body = "kind: Pod\n";
        const string footer = "YAML";
        Assert.Contains(new MarkdownCodeSpan(0, 4, MarkdownCodeTone.Name),
            MarkdownCodeHighlight.Tokenize("yaml", body));
        AssertBody(header, body, footer,
            [
                new("kind", ShellCommandTokenKind.Command),
                new(": Pod\n", ShellCommandTokenKind.Plain),
            ],
            "native frozen heredoc delimiter: exact YAML body grammar missing");
    }

    private static void AssertBody(string header, string body, string footer,
        ShellCommandToken[] expectedBody, string semanticFailure)
    {
        // Command strings are inert highlight input only. No command execution,
        // files, network, or shell parser invocation.
        var command = header + body + footer;
        var actual = ShellCommandHighlight.Tokenize(command);
        Assert.Equal(command, string.Concat(actual.Select(token => token.Text)));
        var before = ShellCommandHighlight.Tokenize(header, escapeControls: false);
        var after = ShellCommandHighlight.Tokenize(footer, escapeControls: false);
        Assert.Equal(before, actual.Take(before.Count));
        Assert.Equal(after, actual.TakeLast(after.Count));
        var interior = actual.Skip(before.Count).Take(actual.Count - before.Count - after.Count).ToArray();
        Assert.Equal(body, string.Concat(interior.Select(token => token.Text)));
        Assert.True(expectedBody.SequenceEqual(interior),
            semanticFailure + "; actual=" + string.Join("|", interior.Select(token => token.Kind + ":" + token.Text.Replace("\n", "\\n"))));
    }
}
