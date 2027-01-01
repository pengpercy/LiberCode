using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerBoldLineSplit453Direct()
    {
        const string frozen = "**bold** after";
        Positive(frozen, 4, "\n", "\n", "**bo**\n**ld** after");
        var lf = "First line\n" + frozen + "\nLast line";
        Positive(lf, "First line\n".Length + 4, "\r\n", "\n",
            "First line\n**bo**\n**ld** after\nLast line");
        var crlf = "First line\r\n" + frozen + "\r\nLast line";
        Positive(crlf, "First line\r\n".Length + 4, "\n", "\r\n",
            "First line\r\n**bo**\r\n**ld** after\r\nLast line");
        var refusal = new (string Text, int Anchor, int Active, string NewLine)[]
        {
            ("ordinary body", 5, 5, "\n"),
            (frozen, 2, 2, "\n"),
            (frozen, 6, 6, "\n"),
            (frozen, 2, 4, "\n"),
            (frozen, 4, 2, "\n"),
            (frozen, -1, -1, "\n"),
            (frozen, frozen.Length + 1, frozen.Length + 1, "\n"),
            ("\\**bold** after", 5, 5, "\n"),
            ("***bold*** after", 5, 5, "\n"),
            ("`**bold**` after", 5, 5, "\n"),
            ("~~~md\n**bold** after\n~~~", 10, 10, "\n"),
            ("> **bold** after", 6, 6, "\n"),
            ("**a *bold* c** d", 7, 7, "\n"),
            ("**bold after", 4, 4, "\n"),
            ("**bold** then **other**", 4, 4, "\n"),
            ("**bold** [reference]", 4, 4, "\n"),
            ("- **bold** after", 6, 6, "\n"),
            ("1. **bold** after", 7, 7, "\n"),
            (" **bold** after", 5, 5, "\n"),
            ("**bö ld** after", 4, 4, "\n"),
            ("**bo😀ld** after", 5, 5, "\n"),
            ("**bo\tld** after", 4, 4, "\n"),
            ("**bold** after\0", 4, 4, "\n"),
            ("**bo\nld** after", 4, 4, "\n"),
            ("**bold** after", 4, 4, "\r"),
            ("**bold** after", 4, 4, ""),
            ("**bold** after", 4, 4, "\n\n"),
            ("~~~\n**bold** after", 8, 8, "\n"),
            ("**bold** after\n> Another", 4, 4, "\n"),
            ("**" + new string('b', ComposerSubmissionValidator.ProviderTurnLimit) + "**", 4, 4, "\n")
        };
        Require(refusal.Length == 30, "exact bounded pure refusal fixture count");
        foreach (var row in refusal)
            Require(MarkdownBoldLineSplit.Create(row.Text, row.Anchor, row.Active, row.NewLine) is null,
                "ordinary native newline stays literal for invalid or ambiguous formatting boundary");
        Console.WriteLine("Native composer bold line split 453 direct accepted: exact frozen, LF and CRLF local insertions preserve all other source; thirty selection, syntax, edge, line ending and capacity refusals.");

        static void Positive(string original, int caret, string fallback, string localEol, string expected)
        {
            var edit = MarkdownBoldLineSplit.Create(original, caret, caret, fallback);
            var insertion = "**" + localEol + "**";
            var continuation = caret + insertion.Length;
            Require(edit is { } actual && actual.Start == caret && actual.End == caret &&
                actual.Replacement == insertion && actual.ContentStart == continuation &&
                actual.ContentEnd == continuation &&
                original[..actual.Start] + actual.Replacement + original[actual.End..] == expected &&
                original == expected.Remove(caret, insertion.Length),
                "pure direct insertion only, exact existing source and local line ending retained");
        }
    }
}
