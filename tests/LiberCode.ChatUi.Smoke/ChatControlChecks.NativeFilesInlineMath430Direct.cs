using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only, pure source-span validation of the exact local opt-in
    // reader. No provider, resource lookup, reflection, or file access.
    internal static void NativeFilesInlineMath430Direct()
    {
        const string price = "Tickets cost $5[^1]-$10 and $x[^2]$.";
        const string formula = "$x[^2]$";
        const string next = "See real[^3].";
        var filler = string.Concat(Enumerable.Repeat("filler paragraph text.\n\n", 10));
        var source = filler + price + "\n\n" + next + "\n\n" + filler +
            "[^1]: note\n[^2]: hidden\n[^3]: real later note\n";
        var off = TranscriptMarkdown.ReadFootnotes(source);
        var on = TranscriptMarkdown.ReadOwnedLocalMathFootnotes(source);
        Require(off.LocalInlineMath.Count == 0 && off.References
                .Select(reference => (reference.Id, reference.Number, reference.Occurrence))
                .SequenceEqual(new[] { ("1", 1, 1), ("2", 2, 1), ("3", 3, 1) }) &&
            on.References.Select(reference => (reference.Id, reference.Number, reference.Occurrence))
                .SequenceEqual(new[] { ("1", 1, 1), ("3", 2, 1) }) &&
            off.Definitions.SequenceEqual(on.Definitions) &&
            off.Definitions.Select(definition => source[definition.Source])
                .SequenceEqual(new[] { "[^1]: note", "[^2]: hidden", "[^3]: real later note" }),
            "actual local opt-in only hides the formula's reference, preserves all definitions and numbers the later real reference as two");
        Require(on.References.Select(reference => source[reference.Source])
                .SequenceEqual(new[] { "[^1]", "[^3]" }) &&
            off.References.Select(reference => source[reference.Source])
                .SequenceEqual(new[] { "[^1]", "[^2]", "[^3]" }),
            "raw UTF-16 source ranges retain each admitted original reference exactly");
        var physical = on.LocalInlineMath.Single();
        var span = physical.Value.Spans.Single();
        var physicalLines = source.Split('\n');
        var expectedColumn = price.IndexOf(formula, StringComparison.Ordinal);
        var absolute = physicalLines.Take(physical.Key).Sum(line => line.Length + 1) + span.Key;
        Require(physical.Key == 20 && physical.Value.Source == physicalLines[physical.Key] &&
            physical.Value.Source == price && span.Key == expectedColumn && span.Value == expectedColumn + formula.Length &&
            physical.Value.Source[span.Key..span.Value] == formula &&
            source[absolute..(absolute + formula.Length)] == formula,
            "exact physical line, display and full raw document offsets share the original complete formula including delimiters");

        const string ordinary = "A formula $x+1$.";
        var ordinaryOff = TranscriptMarkdown.ReadFootnotes(ordinary);
        var ordinaryOn = TranscriptMarkdown.ReadOwnedLocalMathFootnotes(ordinary);
        var ordinaryLine = ordinaryOn.LocalInlineMath.Single();
        var ordinarySpan = ordinaryLine.Value.Spans.Single();
        Require(ordinaryOff.LocalInlineMath.Count == 0 && ordinaryOn.Definitions.Count == 0 &&
            ordinaryOn.References.Count == 0 && ordinaryLine.Key == 0 && ordinaryLine.Value.Source == ordinary &&
            ordinaryLine.Value.Source[ordinarySpan.Key..ordinarySpan.Value] == "$x+1$",
            "ordinary local formula admits exact raw single-dollar span even without footnote definitions, only on explicit path");

        string[] refused =
        [
            "Read [Guide](https://example.invalid/setup) and $x[^2]$.",
            "Escaped \\$x[^2]$ stays.",
            "Unclosed $x[^2].",
            "| Price |\n| --- |\n| $x[^2]$ |",
            "Display $$x[^2]$$ only.",
            "Read code `$x[^2]$`.",
            "Read www.example.invalid and $x[^2]$.",
            "First line.\nSecond $x[^2]$.",
            "Read $x/y[^2]$.",
            "Read $" + new string('x', 513) + "[^2]$.",
            "Read " + new string('x', 8192) + " $x[^2]$.",
        ];
        foreach (var body in refused)
        {
            var raw = body + "\n\n[^2]: still literal or ordinary note\n";
            var literal = TranscriptMarkdown.ReadFootnotes(raw);
            var enabled = TranscriptMarkdown.ReadOwnedLocalMathFootnotes(raw);
            Require(enabled.LocalInlineMath.Count == 0 &&
                literal.References.SequenceEqual(enabled.References) &&
                literal.Definitions.SequenceEqual(enabled.Definitions) &&
                literal.DuplicateDefinitions.SequenceEqual(enabled.DuplicateDefinitions),
                "mixed/escaped/unclosed/table/display/code/URL/multiline/path and budget controls preserve exact existing literal footnote interpretation");
        }

        var strict = TranscriptMarkdown.ReadStandaloneSettledFootnotes("Read $x[^1]$.\n\n[^1]: note\n");
        Require(strict.LocalInlineMath.Count == 0 && strict.References.Count == 0,
            "settled Chat/PR strict standalone scope does not borrow Files inline math opt-in");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var cancellationObserved = false;
        try { _ = TranscriptMarkdown.ReadOwnedLocalMathFootnotes(source, cancelled.Token); }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { cancellationObserved = true; }
        Require(cancellationObserved, "explicit source scan preserves the original cancellation boundary");
        Console.WriteLine("Native Files inline math430 direct accepted: later real note numbering, exact raw physical formula and reference offsets, ordinary no-note math, eleven literal refusals, strict standalone and cancellation guards.");
    }
}
