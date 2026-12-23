using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ShellCommandHereDocumentLanguageBoundaryTests
{
    [Theory]
    [InlineData("cat > src/app.ts <<'EOF'\r\nconst a = 1;\r\nEOF", "const", ShellCommandTokenKind.Keyword)]
    [InlineData("cat > src/app.ts <<'END'\nconst a = 1;\nEND\n", "const", ShellCommandTokenKind.Keyword)]
    [InlineData("kubectl apply -f - <<'YAML'\r\nkind: Pod\r\nYAML\r\n", "kind", ShellCommandTokenKind.Command)]
    [InlineData("kubectl apply -f - <<'yaml'\nkind: Pod\nyaml", "kind", ShellCommandTokenKind.Command)]
    public void ClosedLiteralBodiesKeepAllOriginalCharacters(string command, string text, ShellCommandTokenKind kind)
    {
        var actual = ShellCommandHighlight.Tokenize(command);
        Assert.Equal(command, string.Concat(actual.Select(t => t.Text)));
        Assert.Contains(new ShellCommandToken(text, kind), actual);
        Assert.NotEqual(ShellCommandHighlight.Tokenize(command, escapeControls: false).ToArray(), actual.ToArray());
    }

    [Theory]
    [InlineData("cat > src/app.txt <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > /src/app.ts <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > ../src/app.ts <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > src/../app.ts <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > src//app.ts <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > 'src/app.ts' <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > $DIR/app.ts <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > src/*.ts <<'EOF'\nconst a = 1;\nEOF")]
    [InlineData("cat > src/app.ts <<EOF\nconst a = 1;\nEOF")]
    [InlineData("cat > src/app.ts <<'EOF'\nconst a = 1;")]
    [InlineData("cat > src/app.ts <<'EOF'\nconst a = 1;\nEOF trailing")]
    [InlineData("cat > src/app.ts <<'EOF'\nconst a = 1;\nEOF\nother")]
    [InlineData("cat > src/app.ts <<'EOF' | other\nconst a = 1;\nEOF")]
    [InlineData("cat > src/app.ts <<'EOF'\nEOF")]
    [InlineData("kubectl apply -f - <<'UNKNOWN'\nkind: Pod\nUNKNOWN")]
    [InlineData("kubectl apply -f - <<'YAML' extra\nkind: Pod\nYAML")]
    [InlineData("other <<'YAML'\nkind: Pod\nYAML")]
    public void AmbiguousOrUnsupportedSpellingsRetainOriginalShellLexing(string command)
    {
        Assert.Equal(ShellCommandHighlight.Tokenize(command, escapeControls: false),
            ShellCommandHighlight.Tokenize(command));
    }

    [Theory]
    [InlineData(900)]
    [InlineData(400)]
    public void ExistingLengthAndTokenBudgetsStillApply(int lines)
    {
        var command = "cat > src/app.ts <<'EOF'\n" +
            string.Concat(Enumerable.Repeat("const a = 1;\n", lines)) + "EOF";
        Assert.Equal(ShellCommandHighlight.Tokenize(command, escapeControls: false),
            ShellCommandHighlight.Tokenize(command));
    }

    [Fact]
    public void InertBodyRetainsExistingVisibleControlMarkers()
    {
        const string command = "cat > src/app.ts <<'EOF'\nconst a = 1; // \u202E\u0007\nEOF";
        var actual = ShellCommandHighlight.Tokenize(command);
        Assert.Equal("cat > src/app.ts <<'EOF'\nconst a = 1; // ⟦U+202E⟧␇\nEOF",
            string.Concat(actual.Select(t => t.Text)));
        Assert.Contains(new ShellCommandToken("const", ShellCommandTokenKind.Keyword), actual);
    }
}
