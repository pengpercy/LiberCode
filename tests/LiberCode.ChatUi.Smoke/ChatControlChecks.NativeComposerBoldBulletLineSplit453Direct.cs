using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerBoldBulletLineSplit453Direct()
    {
        const string frozen = "- **bold** after";
        Positive(frozen, 6, "\n", "\n", "- **bo**\n- **ld** after");
        const string lfPrefix = "First line\n";
        Positive(lfPrefix + frozen + "\nLast line", lfPrefix.Length + 6, "\r\n", "\n",
            lfPrefix + "- **bo**\n- **ld** after\nLast line");
        const string crlfPrefix = "First line\r\n";
        Positive(crlfPrefix + frozen + "\r\nLast line", crlfPrefix.Length + 6, "\n", "\r\n",
            crlfPrefix + "- **bo**\r\n- **ld** after\r\nLast line");

        Require(MarkdownBoldLineSplit.Create(frozen, 6, 6, "\n") is null &&
            MarkdownBoldLineSplit.Create("**bold** after", 4, 4, "\n") is { Replacement: "**\n**" } &&
            MarkdownBoldLineSplit.CreateBullet("**bold** after", 4, 4, "\n") is null,
            "prior ordinary Shift+Enter source helper and new bullet helper remain independent");
        var refusal = new (string Text, int Anchor, int Active, string NewLine)[]
        {
            ("ordinary body", 5, 5, "\n"),
            ("- ordinary body", 6, 6, "\n"),
            ("+ **bold** after", 6, 6, "\n"),
            ("* **bold** after", 6, 6, "\n"),
            ("1. **bold** after", 7, 7, "\n"),
            ("- [ ] **bold** after", 10, 10, "\n"),
            (" - **bold** after", 7, 7, "\n"),
            ("  - **bold** after", 8, 8, "\n"),
            ("> - **bold** after", 8, 8, "\n"),
            ("- \\**bold** after", 7, 7, "\n"),
            ("- ***bold*** after", 7, 7, "\n"),
            ("- `**bold**` after", 7, 7, "\n"),
            ("~~~md\n- **bold** after\n~~~", 12, 12, "\n"),
            ("- **a *bold* c** d", 9, 9, "\n"),
            ("- **bold after", 6, 6, "\n"),
            ("- **bold** then **other**", 6, 6, "\n"),
            ("- **bold** [reference]", 6, 6, "\n"),
            (frozen, 4, 4, "\n"),
            (frozen, 8, 8, "\n"),
            (frozen, 4, 6, "\n"),
            (frozen, 6, 4, "\n"),
            (frozen, -1, -1, "\n"),
            (frozen, frozen.Length+1, frozen.Length+1, "\n"),
            ("- **bö ld** after", 6, 6, "\n"),
            ("- **bo😀ld** after", 7, 7, "\n"),
            ("- **bo\tld** after", 6, 6, "\n"),
            ("- **bold** after\0", 6, 6, "\n"),
            ("- **bo\nld** after", 6, 6, "\n"),
            (frozen, 6, 6, "\r"),
            (frozen, 6, 6, ""),
            (frozen, 6, 6, "\n\n"),
            ("~~~\n" + frozen, 10, 10, "\n"),
            (frozen + "\n> Another", 6, 6, "\n"),
            ("- **" + new string('b', ComposerSubmissionValidator.ProviderTurnLimit) + "**", 6, 6, "\n")
        };
        Require(refusal.Length == 34, "exact bounded pure bullet refusal fixture count");
        foreach (var row in refusal)
            Require(MarkdownBoldLineSplit.CreateBullet(row.Text, row.Anchor, row.Active, row.NewLine) is null,
                "ordinary native continuation stays authoritative for invalid or ambiguous bullet source");
        Console.WriteLine("Native composer bold bullet split 453 direct accepted: exact frozen LF and CRLF local bullet insertions preserve all other source; independent prior ordinary helper and thirty-four syntax, selection, edge, line ending and capacity refusals.");

        static void Positive(string original, int caret, string fallback, string localEol, string expected)
        {
            var edit = MarkdownBoldLineSplit.CreateBullet(original, caret, caret, fallback);
            var insertion = "**" + localEol + "- **";
            var continuation = caret + insertion.Length;
            Require(edit is { } actual && actual.Start == caret && actual.End == caret &&
                actual.Replacement == insertion && actual.ContentStart == continuation &&
                actual.ContentEnd == continuation &&
                original[..actual.Start] + actual.Replacement + original[actual.End..] == expected &&
                original == expected.Remove(caret, insertion.Length),
                "pure local bullet insertion only, exact existing source and local line ending retained");
        }
    }
}
