using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Direct offline smoke selector, same 40 lexical vectors as the private
    // xUnit draft. No testhost, command interpreter or file access.
    internal static void NativeInlineInterpreter43Lexical()
    {
        var failures = new List<string>();
        AssertBody("python3 -c ", "'", "print(1)",
            [new("print", ShellCommandTokenKind.Command), new("(", ShellCommandTokenKind.Plain),
             new("1", ShellCommandTokenKind.Number), new(")", ShellCommandTokenKind.Plain)]);
        AssertBody("node --eval ", "\"", "process.exit(0)",
            [new("process.", ShellCommandTokenKind.Plain), new("exit", ShellCommandTokenKind.Command),
             new("(", ShellCommandTokenKind.Plain), new("0", ShellCommandTokenKind.Number),
             new(")", ShellCommandTokenKind.Plain)]);
        AssertBody("sqlite3 app.db ", "\"", "select * from users",
            [new("select", ShellCommandTokenKind.Keyword), new(" ", ShellCommandTokenKind.Plain),
             new("*", ShellCommandTokenKind.Operator), new(" ", ShellCommandTokenKind.Plain),
             new("from", ShellCommandTokenKind.Keyword), new(" users", ShellCommandTokenKind.Plain)]);
        AssertBody("\tpython3 -c  ", "'", "print(1)",
            [new("print", ShellCommandTokenKind.Command), new("(", ShellCommandTokenKind.Plain),
             new("1", ShellCommandTokenKind.Number), new(")", ShellCommandTokenKind.Plain)], " \t");
        string[] refusals =
        [
            "python3 build.py <<EOF\ndata\nEOF",
            "rg -n \"foo\" src && git status",
            "bun run dev -p 3000",
            "pwsh ./build.ps1 -c Release",
            "env FOO=1 sudo -u bob python3 -c 'print(1)'",
            "timeout 30 python3 -c 'print(1)'",
            "python3 -c 'print(1)' extra",
            "python3 -c 'print(1)' && echo x",
            "python3 -c 'print(1)' | cat",
            "python3 -c 'print(1)' #comment",
            "python3 -c 'print(1)'\n",
            "python3 -c 'print(1)",
            "python3 -c 'print(1)''more'",
            "python3 -c 'print(1);print(2)'",
            "python3 -c 'print(1\\n)'",
            "python3 -c \"print($VALUE)\"",
            "node --eval \"process.exit(`whoami`)\"",
            "node --eval \"process.exit(%VALUE%)\"",
            "node --eval \"process.exit(!VALUE!)\"",
            "node --eval \"process.exit(^1)\"",
            "python3 -c 'print(\"text\")'",
            "python3 -c 'print(1\u200B)'",
            "python3 -c 'print(1\u202E)'",
            "python3 -c 'print(1\u0007)'",
            "python3 -c '   '",
            "node --eval \"\"",
            "sqlite3 --help \"select * from users\"",
            "sqlite3 ../app.db \"select * from users\"",
            "sqlite3 /tmp/app.db \"select * from users\"",
            "sqlite3 file:app.db \"select * from users\"",
            "sqlite3 'app.db' \"select * from users\"",
            "sqlite3 app.db \"select * from users\" .quit",
            "/usr/bin/python3 -c 'print(1)'",
            "python3 -c 'print(1 & 2)'",
        ];
        Require(refusals.Length == 34, "exact 34 refusal controls inventoried");
        foreach (var input in refusals)
        {
            var baseline = ShellCommandHighlight.Tokenize(input, escapeControls: true).ToArray();
            var actual = ShellCommandHighlight.Analyze(input);
            Require(actual.Language == ShellCommandDisplayLanguage.ShellScript &&
                baseline.SequenceEqual(actual.Tokens) &&
                actual.Tokens.SequenceEqual(ShellCommandHighlight.Tokenize(input)) &&
                string.Concat(actual.Tokens.Select(token => token.Text)) ==
                    string.Concat(baseline.Select(token => token.Text)),
                "refused literal leaves existing shell lexer and visible control text unchanged: " + input);
        }
        CheckBudget(9_000, " ");
        CheckBudget(1_200, "1+");
        Console.WriteLine("Native inline interpreter43 lexical preflight: four exact sources and unchanged internal shell quote boundaries retained, 34 ordinary/refusal vectors match old lexer including visible controls, both budget fallbacks preserve every character.");
        Require(failures.Count == 0,
            "Native inline interpreter43 lexical semantic gap: direct literal grammar missing; " + string.Join(", ", failures));
        Console.WriteLine("Native inline interpreter43 lexical accepted: three frozen direct grammars plus one whitespace/quote control, all 34 refusals and two budgets, exact source concatenation and unchanged internal Markdown shell grammar (40 vectors).");

        void CheckBudget(int count, string fragment)
        {
            var input = "python3 -c '" + string.Concat(Enumerable.Repeat(fragment, count)) + "1'";
            var baseline = ShellCommandHighlight.Tokenize(input, escapeControls: false).ToArray();
            var actual = ShellCommandHighlight.Analyze(input);
            Require(actual.Language == ShellCommandDisplayLanguage.ShellScript &&
                baseline.SequenceEqual(actual.Tokens) &&
                actual.Tokens.SequenceEqual(ShellCommandHighlight.Tokenize(input)) &&
                string.Concat(actual.Tokens.Select(token => token.Text)) == input,
                "length/token budget falls back without clipping or recoloring");
        }

        void AssertBody(string prefix, string quote, string body,
            ShellCommandToken[] expectedBody, string trailing = "")
        {
            var input = prefix + quote + body + quote + trailing;
            var actual = ShellCommandHighlight.Analyze(input);
            var before = ShellCommandHighlight.Tokenize(prefix, escapeControls: false)
                .Append(new(quote, ShellCommandTokenKind.String));
            var after = new[] { new ShellCommandToken(quote, ShellCommandTokenKind.String) }
                .Concat(ShellCommandHighlight.Tokenize(trailing, escapeControls: false));
            var expected = before.Concat(expectedBody).Concat(after).ToArray();
            Require(actual.Language == ShellCommandDisplayLanguage.ShellScript &&
                string.Concat(actual.Tokens.Select(token => token.Text)) == input &&
                actual.Tokens.SequenceEqual(ShellCommandHighlight.Tokenize(input)),
                "exact literal source and public token route remain intact: " + input);
            Require(ShellCommandHighlight.Tokenize(input, escapeControls: false)
                .Contains(new ShellCommandToken(quote + body + quote, ShellCommandTokenKind.String)),
                "Markdown internal shell grammar still treats argument as a whole quoted string: " + input);
            if (!expected.SequenceEqual(actual.Tokens))
                failures.Add(input);
        }
    }
}
