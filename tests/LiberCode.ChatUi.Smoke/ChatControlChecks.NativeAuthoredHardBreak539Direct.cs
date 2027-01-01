using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAuthoredHardBreak539Direct()
    {
        const string frozen = "Plan  \n   After a hard break\\\n   and an escaped one";
        const string display = "Plan\n   After a hard break\n   and an escaped one";
        const string turn = "native-authored-hard-break-direct";
        foreach (var newline in new[] { "\n", "\r\n" })
        {
            var raw = frozen.Replace("\n", newline, StringComparison.Ordinal);
            var projection = AuthoredHardBreakProjection.TryCreate(raw)
                ?? throw new InvalidOperationException("The exact literal hard-break source must be admitted.");
            Require(projection.Display == display && projection.CopyRawRange(0, display.Length) == raw,
                "exact LF/CRLF visible hard-break text and complete raw Copy");
            var firstBreak = display.IndexOf('\n');
            var secondBreak = display.IndexOf('\n', firstBreak + 1);
            var rawFirst = raw.IndexOf(newline, StringComparison.Ordinal);
            var rawSecond = raw.IndexOf(newline, rawFirst + newline.Length, StringComparison.Ordinal);
            Require(projection.CopyRawRange(0, firstBreak) == "Plan" &&
                projection.CopyRawRange(firstBreak, firstBreak + 1) == "  " + newline &&
                projection.CopyRawRange(firstBreak + 1, secondBreak) == "   After a hard break" &&
                projection.CopyRawRange(secondBreak, secondBreak + 1) == "\\" + newline &&
                projection.CopyRawRange(secondBreak + 1, display.Length) == "   and an escaped one" &&
                projection.CopyRawRange(0, firstBreak + 1) == "Plan  " + newline &&
                projection.CopyRawRange(firstBreak, firstBreak) == "" &&
                projection.CopyRawRange(-1, display.Length + 1) == raw &&
                projection.RawOccurrenceOffset(firstBreak) == rawFirst &&
                projection.RawOccurrenceOffset(secondBreak) == rawSecond &&
                projection.RawOccurrenceOffset(display.Length) == raw.Length,
                "newline endpoints exclusively own original delimiters and LF/CRLF; raw occurrence starts at physical newline");
            for (var i = 0; i < display.Length; i++)
            {
                if (display[i] == '\n') continue;
                var offset = projection.RawOccurrenceOffset(i);
                Require(raw[offset] == display[i] && projection.CopyRawRange(i, i + 1) == display[i].ToString(),
                    "every visible ordinary glyph retains exact raw code unit and selection");
            }
            Require(string.Concat(Enumerable.Range(0, display.Length)
                .Select(i => projection.CopyRawRange(i, i + 1))) == raw,
                "concatenated exact individual selections reconstruct raw source without dropped or duplicated data");
            foreach (var query in new[] { "Plan", "After a hard break", "escaped one" })
            {
                var offset = display.IndexOf(query, StringComparison.Ordinal);
                var layout = ThreadFind.LayoutOccurrences(projection.Display, query, null, ordinaryProse: true).ToArray();
                var hits = ThreadFind.TranscriptHits(turn, raw, "", [], [], [], [], [],
                    text => text, query, CancellationToken.None).ToArray();
                Require(layout.SequenceEqual(new[] { (offset, query.Length) }) &&
                    hits is [{ TurnId: turn, IsUser: true, Occurrence: 0 }] &&
                    hits[0].Offset == raw.IndexOf(query, StringComparison.Ordinal) &&
                    projection.RawOccurrenceOffset(offset) == hits[0].Offset,
                    "exact existing ThreadFind raw identity and visible layout offset agree before and after each hard break");
            }
            Require(!ThreadFind.TranscriptHits(turn, raw, "", [], [], [], [], [],
                text => text, "\\", CancellationToken.None).Any(),
                "hidden hard-break backslash does not become an invisible Find hit");
        }

        const string ordinary = "Plan\n   Step one\n   Step two\n        Detail a\n        Detail b";
        const string tabs = "Plan\n\tTabbed\n \t Mixed";
        string[] unchanged =
        [
            ordinary, ordinary.Replace("\n", "\r\n", StringComparison.Ordinal), tabs,
            "One \nTwo", "One\nTwo  ", "Just text", "One  \n\nTwo",
            "- List  \n  item", "1. List  \n  item", "    Code  \nNext", "\tCode  \nNext", " \tCode  \nnext",
            "One  \n> quote", "One  \n# title", "One  \n`code`", "One  \n~~strike~~",
            "One  \n[link](https://example.invalid)", "One  \nwww.example.invalid",
            "One  \n**bold**", "One  \n&#32;entity", "One  \n<tag>",
            "One  \nC:\\work\\file", "One  \n./path", "One\\\\\nTwo", "One \\\nTwo",
            "One  \rTwo", "One  \nTwo\n", "One  \n你好",
            new string('a', 16_384) + "  \nTwo",
            "One  \n" + string.Join('\n', Enumerable.Repeat("Two", 256))
        ];
        foreach (var raw in unchanged)
            Require(AuthoredHardBreakProjection.TryCreate(raw) is null,
                "unsupported or unchanged native authored syntax remains on its existing exact presentation path");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var observedCancellation = false;
        try { _ = AuthoredHardBreakProjection.TryCreate(frozen, cancelled.Token); }
        catch (OperationCanceledException) { observedCancellation = true; }
        Require(observedCancellation, "bounded source recognition retains cancellation");
        Console.WriteLine("Native authored hardbreak539 direct accepted: exact LF and CRLF source/display mapping, raw selection endpoints and all glyphs, actual ThreadFind raw/layout offsets, thirty unchanged/refused controls and cancellation.");
    }
}
