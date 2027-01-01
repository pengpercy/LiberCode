using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Direct offline regression of existing frozen shell/heredoc behavior.
    // This fixture exercises only public/internally friend-visible display lexers.
    internal static void NativeInlineInterpreter43Regressions()
    {
        const string frozenBody = """
            from pathlib import Path
            import json

            # print every package.json name and version
            for p in sorted(Path('.').glob('**/package.json')):
                data = json.loads(p.read_text())
                print(f"{data['name']:16} {data.get('version', '?')}")
            """;
        foreach (var newline in new[] { "\n", "\r\n" })
        {
            var header = "python3 - <<'PY'" + newline;
            var body = frozenBody.ReplaceLineEndings(newline) + newline;
            const string footer = "PY";
            var tokens = CheckOriginal(header + body + footer);
            Require(tokens.Contains(new ShellCommandToken("from", ShellCommandTokenKind.Keyword)) &&
                tokens.Count(t => t == new ShellCommandToken("import", ShellCommandTokenKind.Keyword)) == 2 &&
                tokens.Any(t => t.Kind == ShellCommandTokenKind.Comment &&
                    t.Text.TrimEnd('\r') == "# print every package.json name and version") &&
                tokens[^1] == new ShellCommandToken(footer, ShellCommandTokenKind.Command) &&
                string.Concat(tokens.TakeWhile(t => t != new ShellCommandToken("from", ShellCommandTokenKind.Keyword))
                    .Select(t => t.Text)) == header,
                "frozen Python heredoc header, footer, LF/CRLF and body colors remain exact");
        }

        AssertBody("cat > src/app.ts <<'EOF'\n", "const a = 1;\n", "EOF",
            [
                new("const", ShellCommandTokenKind.Keyword), new(" a ", ShellCommandTokenKind.Plain),
                new("=", ShellCommandTokenKind.Operator), new(" ", ShellCommandTokenKind.Plain),
                new("1", ShellCommandTokenKind.Number), new(";\n", ShellCommandTokenKind.Plain),
            ]);
        AssertBody("kubectl apply -f - <<'YAML'\n", "kind: Pod\n", "YAML",
            [new("kind", ShellCommandTokenKind.Command), new(": Pod\n", ShellCommandTokenKind.Plain)]);

        (string Source, string Text, ShellCommandTokenKind Kind)[] boundaries =
        [
            ("cat > src/app.ts <<'EOF'\r\nconst a = 1;\r\nEOF", "const", ShellCommandTokenKind.Keyword),
            ("cat > src/app.ts <<'END'\nconst a = 1;\nEND\n", "const", ShellCommandTokenKind.Keyword),
            ("kubectl apply -f - <<'YAML'\r\nkind: Pod\r\nYAML\r\n", "kind", ShellCommandTokenKind.Command),
            ("kubectl apply -f - <<'yaml'\nkind: Pod\nyaml", "kind", ShellCommandTokenKind.Command),
        ];
        foreach (var (source, text, kind) in boundaries)
        {
            var tokens = CheckOriginal(source);
            Require(tokens.Contains(new ShellCommandToken(text, kind)) &&
                !tokens.SequenceEqual(ShellCommandHighlight.Tokenize(source, escapeControls: false)),
                "closed literal heredoc body grammar retained for line ending/delimiter boundary");
        }
        string[] refusals =
        [
            "python3 - <<'PY'\nimport json",
            "python3 - <<'PY'\nimport json\nPY extra",
            "python3 - <<'PY'\nimport json\nPY\nother",
            "python3 build.py <<'PY'\nimport json\nPY",
            "python3 - <<'PY'\nPY\nimport json\nPY",
            "python3 - <<'PY'\nimport json\nPY\r",
            "cat > src/app.txt <<'EOF'\nconst a = 1;\nEOF",
            "cat > /src/app.ts <<'EOF'\nconst a = 1;\nEOF",
            "cat > ../src/app.ts <<'EOF'\nconst a = 1;\nEOF",
            "cat > src/../app.ts <<'EOF'\nconst a = 1;\nEOF",
            "cat > src//app.ts <<'EOF'\nconst a = 1;\nEOF",
            "cat > 'src/app.ts' <<'EOF'\nconst a = 1;\nEOF",
            "cat > $DIR/app.ts <<'EOF'\nconst a = 1;\nEOF",
            "cat > src/*.ts <<'EOF'\nconst a = 1;\nEOF",
            "cat > src/app.ts <<EOF\nconst a = 1;\nEOF",
            "cat > src/app.ts <<'EOF'\nconst a = 1;",
            "cat > src/app.ts <<'EOF'\nconst a = 1;\nEOF trailing",
            "cat > src/app.ts <<'EOF'\nconst a = 1;\nEOF\nother",
            "cat > src/app.ts <<'EOF' | other\nconst a = 1;\nEOF",
            "cat > src/app.ts <<'EOF'\nEOF",
            "kubectl apply -f - <<'UNKNOWN'\nkind: Pod\nUNKNOWN",
            "kubectl apply -f - <<'YAML' extra\nkind: Pod\nYAML",
            "other <<'YAML'\nkind: Pod\nYAML",
        ];
        Require(refusals.Length == 23, "exact inherited ambiguous heredoc vector inventory");
        foreach (var source in refusals)
            CheckFallback(source);
        CheckFallback("python3 - <<'PY'\n" + string.Concat(Enumerable.Repeat("import json\n", 1_000)) + "PY");
        CheckFallback("python3 - <<'PY'\n" + string.Concat(Enumerable.Repeat("a=1\n", 900)) + "PY");
        foreach (var lines in new[] { 900, 400 })
            CheckFallback("cat > src/app.ts <<'EOF'\n" + string.Concat(Enumerable.Repeat("const a = 1;\n", lines)) + "EOF");

        var python = ShellCommandHighlight.Tokenize("python - <<'PY'\nimport json # \u202E\u0007\nPY");
        Require(string.Concat(python.Select(t => t.Text)) == "python - <<'PY'\nimport json # ⟦U+202E⟧␇\nPY" &&
            python.Contains(new ShellCommandToken("import", ShellCommandTokenKind.Keyword)),
            "Python heredoc visible control markers retained");
        var ts = ShellCommandHighlight.Tokenize("cat > src/app.ts <<'EOF'\nconst a = 1; // \u202E\u0007\nEOF");
        Require(string.Concat(ts.Select(t => t.Text)) == "cat > src/app.ts <<'EOF'\nconst a = 1; // ⟦U+202E⟧␇\nEOF" &&
            ts.Contains(new ShellCommandToken("const", ShellCommandTokenKind.Keyword)),
            "TypeScript heredoc visible control markers retained");
        Console.WriteLine("Native inline interpreter43 heredoc regressions: exact Python LF/CRLF, TypeScript and YAML body slices, four delimiter boundaries, 23 refusals, four budgets and two visible-control cases retained (37 vectors).");

        (string Source, ShellCommandDisplayLanguage Language)[] powershell =
        [
            ("& ./build.ps1 -Release", ShellCommandDisplayLanguage.PowerShell),
            (@"&'C:\tools\run.ps1'", ShellCommandDisplayLanguage.PowerShell),
            ("&>/dev/null npm test", ShellCommandDisplayLanguage.ShellScript),
            ("&>>build.log make", ShellCommandDisplayLanguage.ShellScript),
        ];
        foreach (var (source, language) in powershell)
            Require(ShellCommandHighlight.Analyze(source).Language == language &&
                CheckOriginal(source).SequenceEqual(ShellCommandHighlight.Analyze(source).Tokens),
                "frozen PowerShell/Bash literal language choice unchanged");
        const string comment = "& ./build.ps1 <# closed #> -Release";
        var ps = CheckOriginal(comment);
        Require(ShellCommandHighlight.Analyze(comment).Language == ShellCommandDisplayLanguage.PowerShell &&
            ps.Contains(new ShellCommandToken("<# closed #>", ShellCommandTokenKind.Comment)) &&
            ps.Contains(new ShellCommandToken("-Release", ShellCommandTokenKind.Option)) &&
            ShellCommandHighlight.Tokenize(comment, escapeControls: false)
                .Contains(new ShellCommandToken("# closed #> -Release", ShellCommandTokenKind.Comment)),
            "PowerShell block comment and internal shell grammar divergence retained");
        const string ordinary = "printf --format '%s' $NAME | grep -n 12 # literal comment\r\n  ";
        var ordinaryTokens = CheckOriginal(ordinary);
        ShellCommandToken[] colored =
        [
            new("printf", ShellCommandTokenKind.Command), new("--format", ShellCommandTokenKind.Option),
            new("'%s'", ShellCommandTokenKind.String), new("$NAME", ShellCommandTokenKind.Variable),
            new("|", ShellCommandTokenKind.Operator), new("grep", ShellCommandTokenKind.Command),
            new("-n", ShellCommandTokenKind.Option), new("12", ShellCommandTokenKind.Number),
            new("# literal comment", ShellCommandTokenKind.Comment),
        ];
        Require(colored.SequenceEqual(ordinaryTokens.Where(t => t.Kind != ShellCommandTokenKind.Plain)),
            "ordinary command, quote, variable, pipe, option, number and comment coloring unchanged");
        Console.WriteLine("Native inline interpreter43 ordinary regressions: four frozen PowerShell/Bash language choices, block-comment guard and exact ordinary shell colors retained (6 vectors).");

        static IReadOnlyList<ShellCommandToken> CheckOriginal(string source)
        {
            var tokens = ShellCommandHighlight.Tokenize(source);
            Require(string.Concat(tokens.Select(t => t.Text)) == source,
                "existing lexer preserves complete original source");
            return tokens;
        }

        static void CheckFallback(string source)
        {
            var tokens = CheckOriginal(source);
            Require(tokens.SequenceEqual(ShellCommandHighlight.Tokenize(source, escapeControls: false)),
                "existing heredoc rejection/budget keeps the ordinary lexer");
        }

        static void AssertBody(string header, string body, string footer, ShellCommandToken[] expected)
        {
            var tokens = CheckOriginal(header + body + footer);
            var before = ShellCommandHighlight.Tokenize(header, escapeControls: false);
            var after = ShellCommandHighlight.Tokenize(footer, escapeControls: false);
            Require(before.Concat(expected).Concat(after).SequenceEqual(tokens),
                "frozen TypeScript/YAML here-document body and surrounding shell token slices retained");
        }
    }
}
