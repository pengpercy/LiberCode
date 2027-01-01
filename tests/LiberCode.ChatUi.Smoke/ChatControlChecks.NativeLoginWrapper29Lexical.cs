using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen embeddedScripts.test.ts:29 runtime template. Upstream has two
    // backslashes in each template escape; the runtime source has exactly one.
    private const string NativeLoginWrapper29Outer = "/bin/bash -lc ";
    private const string NativeLoginWrapper29Shell = "node -e ";
    private const string NativeLoginWrapper29Quote = "\"";
    private const string NativeLoginWrapper29Escaped = "\\\"";
    private const string NativeLoginWrapper29Prefix = NativeLoginWrapper29Outer + NativeLoginWrapper29Quote +
        NativeLoginWrapper29Shell + NativeLoginWrapper29Escaped;
    private const string NativeLoginWrapper29Suffix = NativeLoginWrapper29Escaped + NativeLoginWrapper29Quote;
    private const string NativeLoginWrapper29Body = "console.log('interrupt fixture tool started'); setTimeout(() => {}, 30000)";
    private const string NativeLoginWrapper29Source = NativeLoginWrapper29Prefix + NativeLoginWrapper29Body + NativeLoginWrapper29Suffix;

    // Synthetic text only. Do not run a shell or Node, access a file, decode
    // any command, or construct an executable script from a wrapper.
    internal static void NativeLoginWrapper29Lexical()
    {
        var failures = new List<string>();
        Require(NativeLoginWrapper29Source.Count(ch => ch == '\\') == 2 &&
            NativeLoginWrapper29Source[NativeLoginWrapper29Prefix.Length - 2] == '\\' &&
            NativeLoginWrapper29Source[^3] == '\\' &&
            NativeLoginWrapper29Source[NativeLoginWrapper29Prefix.Length..^NativeLoginWrapper29Suffix.Length] == NativeLoginWrapper29Body,
            "exact frozen runtime template has one raw slash at each nested quote and untouched body");
        Check(NativeLoginWrapper29Body,
            [new("console.", ShellCommandTokenKind.Plain), new("log", ShellCommandTokenKind.Command),
             new("(", ShellCommandTokenKind.Plain), new("'interrupt fixture tool started'", ShellCommandTokenKind.String),
             new("); ", ShellCommandTokenKind.Plain), new("setTimeout", ShellCommandTokenKind.Command),
             new("(() ", ShellCommandTokenKind.Plain), new("=", ShellCommandTokenKind.Operator),
             new(">", ShellCommandTokenKind.Operator), new(" {}, ", ShellCommandTokenKind.Plain),
             new("30000", ShellCommandTokenKind.Number), new(")", ShellCommandTokenKind.Plain)]);
        Check("console.log('hello')",
            [new("console.", ShellCommandTokenKind.Plain), new("log", ShellCommandTokenKind.Command),
             new("(", ShellCommandTokenKind.Plain), new("'hello'", ShellCommandTokenKind.String),
             new(")", ShellCommandTokenKind.Plain)]);

        string Wrap(string body) => NativeLoginWrapper29Prefix + body + NativeLoginWrapper29Suffix;
        var refusals = new[]
        {
            NativeLoginWrapper29Source.Replace("/bin/bash", "/usr/bin/bash", StringComparison.Ordinal),
            NativeLoginWrapper29Source.Replace("/bin/bash", "bash", StringComparison.Ordinal),
            NativeLoginWrapper29Source.Replace("-lc", "-c", StringComparison.Ordinal),
            NativeLoginWrapper29Source.Replace("node -e", "node --eval", StringComparison.Ordinal),
            NativeLoginWrapper29Source.Replace("node -e", "node  -e", StringComparison.Ordinal),
            NativeLoginWrapper29Source.Replace("node -e", "env node -e", StringComparison.Ordinal),
            NativeLoginWrapper29Source.Replace(NativeLoginWrapper29Escaped, NativeLoginWrapper29Quote, StringComparison.Ordinal),
            NativeLoginWrapper29Source.Replace(NativeLoginWrapper29Escaped, "\\" + NativeLoginWrapper29Escaped, StringComparison.Ordinal),
            NativeLoginWrapper29Source[..^1],
            NativeLoginWrapper29Source + " extra",
            NativeLoginWrapper29Source + " ",
            " " + NativeLoginWrapper29Source,
            NativeLoginWrapper29Source + " && echo x",
            Wrap(""), Wrap("   "),
            Wrap("console.log('$VALUE')"), Wrap("console.log(`value`)"),
            Wrap("console.log(\"a\")"), Wrap("console.log('a\\b')"),
            Wrap("console.log('unterminated)"), Wrap("console.log(1) | cat"),
            Wrap("console.log(1) > file"), Wrap("console.log(1) && echo x"),
            Wrap("console.log(1)\n"), Wrap("console.log(1\u0007)"),
            Wrap("console.log(1\u202E)"), Wrap("console.log(1\u200B)"),
            Wrap("console.log('日本語')"),
        };
        Require(refusals.Length == 28, "exact refusal inventory");
        foreach (var input in refusals)
            Unchanged(input, "unrecognized wrapper/ambiguous body leaves original shell lexer untouched");
        Unchanged(Wrap(new string(' ', 9000) + "1"), "length budget fallback retains whole source");
        Unchanged(Wrap(string.Concat(Enumerable.Repeat("1+", 1200)) + "1"), "token budget fallback retains whole source");
        Console.WriteLine("Native login wrapper29 lexical preflight: exact frozen two raw escape delimiters, complete source/offsets, 28 unchanged refusal controls and two budget fallbacks.");
        Require(failures.Count == 0, "Native login wrapper29 lexical semantic gap: nested direct Node body or wrapper shell tokens missing; " + string.Join(", ", failures));
        Console.WriteLine("Native login wrapper29 lexical accepted: exact nested JS body and ordinary inner/outer shell tokens with untouched escape delimiters, 28 refusals and two budgets (32 vectors).");

        static void Unchanged(string source, string label)
        {
            var ordinary = ShellCommandHighlight.Tokenize(source, escapeControls: true);
            var actual = ShellCommandHighlight.Analyze(source);
            Require(actual.Language == ShellCommandDisplayLanguage.ShellScript && ordinary.SequenceEqual(actual.Tokens) &&
                actual.Tokens.SequenceEqual(ShellCommandHighlight.Tokenize(source)) &&
                string.Concat(actual.Tokens.Select(token => token.Text)) == string.Concat(ordinary.Select(token => token.Text)), label);
        }

        void Check(string body, ShellCommandToken[] expectedBody)
        {
            var source = Wrap(body);
            var actual = ShellCommandHighlight.Analyze(source);
            Require(actual.Language == ShellCommandDisplayLanguage.ShellScript &&
                actual.Tokens.SequenceEqual(ShellCommandHighlight.Tokenize(source)) &&
                string.Concat(actual.Tokens.Select(token => token.Text)) == source,
                "public display preserves every raw original source character");
            var ordinary = ShellCommandHighlight.Tokenize(source, escapeControls: false);
            Require(string.Concat(ordinary.Select(token => token.Text)) == source &&
                ordinary.Any(token => token.Kind == ShellCommandTokenKind.String && token.Text.Contains(body, StringComparison.Ordinal)),
                "internal Markdown shell route still treats the nested body as ordinary wrapper text");
            var expected = ShellCommandHighlight.Tokenize(NativeLoginWrapper29Outer, escapeControls: false)
                .Append(new(NativeLoginWrapper29Quote, ShellCommandTokenKind.String))
                .Concat(ShellCommandHighlight.Tokenize(NativeLoginWrapper29Shell, escapeControls: false))
                .Append(new(NativeLoginWrapper29Escaped, ShellCommandTokenKind.String))
                .Concat(expectedBody)
                .Append(new(NativeLoginWrapper29Escaped, ShellCommandTokenKind.String))
                .Append(new(NativeLoginWrapper29Quote, ShellCommandTokenKind.String)).ToArray();
            Require(string.Concat(expected.Select(token => token.Text)) == source, "independent frozen token expectations preserve exact source");
            var offset = 0;
            foreach (var token in actual.Tokens)
            {
                Require(token.Text.Length > 0 && source.AsSpan(offset, token.Text.Length).SequenceEqual(token.Text),
                    "native token offsets are exact contiguous original code units");
                offset += token.Text.Length;
            }
            Require(offset == source.Length, "all raw source offsets retained");
            if (!actual.Tokens.SequenceEqual(expected)) failures.Add(body);
        }
    }
}
