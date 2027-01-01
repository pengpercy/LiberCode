using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesMathOffTableFootnotes522Direct()
    {
        const string prose = "Tickets cost $5[^1]-$10 and $x[^2]+y$.";
        const string table = @"| a | b |" + "\n| --- | --- |\n" + @"| \([^1]\) | $[^2]$ |";
        const string ragged = "| a | b |\n| --- | --- |\n| $x|y|[^2]z$ |\n\nSee[^1].";
        var filler = string.Concat(Enumerable.Repeat("filler paragraph text.\n\n", 10));
        string Source(string body) => filler + body + "\n\n" + filler + "[^1]: note\n[^2]: other\n";
        var ordinarySource = Source(prose);
        var ordinary = TranscriptMarkdown.ReadOwnedLocalMathOffFootnotes(ordinarySource);
        Require(ordinary.References.Select(reference => reference.Id).SequenceEqual(new[] { "1", "2" }) &&
            ordinary.LocalInlineMath.Count == 0 && ordinary.LocalTables.Count == 0,
            "the frozen ordinary math-OFF prose retains both normal refs");
        var exact = Source(table);
        var mapped = TranscriptMarkdown.ReadOwnedLocalMathOffFootnotes(exact);
        Require(mapped.LocalInlineMath.Count == 0 && mapped.LocalTables.Count == 1 &&
            mapped.References.Select(reference => (reference.Id, reference.Number, reference.Occurrence, reference.Line, reference.Column))
                .SequenceEqual(new[] { ("1", 1, 1, 22, 4), ("2", 2, 1, 22, 14) }) &&
            mapped.References.Select(reference => exact[reference.Source]).SequenceEqual(new[] { "[^1]", "[^2]" }) &&
            mapped.LocalTables[22].Source == @"| \([^1]\) | $[^2]$ |" &&
            mapped.LocalTables[22].Cells.Select(cell => (cell.Column, cell.Text))
                .SequenceEqual(new[] { (2, @"\([^1]\)"), (13, "$[^2]$") }),
            "the exact physical row and cell-relative offsets match both frozen mathematical-looking literal cells");
        foreach (var notes in new[] { TranscriptMarkdown.ReadFootnotes(exact),
            TranscriptMarkdown.ReadOwnedLocalMathFootnotes(exact), TranscriptMarkdown.ReadStandaloneSettledFootnotes(exact) })
            Require(notes.References.Count == 0 && notes.LocalTables.Count == 0,
                "ordinary, ON and strict settled footnote readers remain unchanged");

        var rejected = TranscriptMarkdown.ReadOwnedLocalMathOffFootnotes(Source(ragged));
        Require(rejected.LocalTables.Count == 0 && rejected.References.Select(reference => reference.Id).SequenceEqual(new[] { "1" }),
            "the exact ragged frozen table refuses the dropped cell; only ordinary See note remains");

        string[] unsupported =
        [
            "| a | b |\n| --- | --- |\n| x[^1] |",
            "| a | b |\n| --- | --- |\n| [^1] | y | z |",
            "| a | b |\n| --- | --- |\n| x\\|[^1] | y |",
            "| a | b |\n| --- | --- |\n| `x[^1]` | y |",
            "| a | b |\n| --- | --- |\n| [x[^1]](https://example.invalid) | y |",
            "| a | b |\n| --- | --- |\n| <x>[^1]</x> | y |",
            "| a | b |\n| --- | --- |\n| **x[^1]** | y |",
            "| a | b |\n| --- | --- |\n| \\([^1] | y |",
            "| a | b |\n| --- | --- |\n| x[^1]\\) | y |",
            "| a | b |\n| --- | --- |\n| x[^1] | y |\n| later | ragged | z |",
            "| a | b |\n| --- | --- |\n| x[^1] | y |\nordinary[^2]",
            "| a[^1] | b |\n| --- | --- |\n| x | y |",
            "| a | b |\n| --- | --- |\n| x[^1] |  |",
            "| a | b |\n| --- | --- |\n| www.example.invalid[^1] | y |",
            "| a | b |\n| --- | --- |\n| x[^1] | y |\n" + string.Join('\n', Enumerable.Repeat("| x | y |", 64))
        ];
        foreach (var refusal in unsupported)
        {
            var notes = TranscriptMarkdown.ReadOwnedLocalMathOffFootnotes(Source(refusal));
            Require(notes.LocalTables.Count == 0 && notes.References.Count == 0,
                "unsupported table never acquires hidden or ambiguous origins");
        }

        var repeatText = Source("| a | b |\n| --- | --- |\n| See[^2] | $[^1]$ |\n| Again[^2] | Finish |\n\nEnd[^1].");
        var repeated = TranscriptMarkdown.ReadOwnedLocalMathOffFootnotes(repeatText);
        Require(repeated.References.Select(reference => (reference.Id, reference.Number, reference.Occurrence))
            .SequenceEqual(new[] { ("2", 1, 1), ("1", 2, 1), ("2", 1, 2), ("1", 2, 2) }) &&
            repeated.References.All(reference => repeatText[reference.Source] == "[^" + reference.Id + "]"),
            "exact repeated table and ordinary prose references share existing first appearance order and occurrences");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var refusedCancellation = false;
        try { _ = TranscriptMarkdown.ReadOwnedLocalMathOffFootnotes(exact, cancelled.Token); }
        catch (OperationCanceledException) { refusedCancellation = true; }
        Require(refusedCancellation, "new literal owner-specific projection retains cancellation");
        Console.WriteLine("Native math-OFF table footnotes522 direct accepted: three exact frozen vectors, physical row/cell/reference offsets, repeated numbering, fifteen refusal vectors and unchanged ordinary/ON/strict scope.");
    }
}
