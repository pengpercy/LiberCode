using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only: direct port of affected pre-existing T3MarkdownFootnoteSpansTests
    // vectors plus a plain settled-scope control. No xUnit process or reflection.
    internal static void NativeFilesInlineMath430Regressions()
    {
        var lines = new List<string>
        {
            "A footnote reference.[^1] Escaped \\[^1], code `[^1]`, [link](https://example.com/[^1]).", ""
        };
        var paragraphs = Enumerable.Range(0, 60).Select(index =>
            $"Paragraph {index}. {string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet, consectetur adipiscing elit. ", 2))}");
        lines.AddRange(paragraphs.Take(35).SelectMany(paragraph => new[] { paragraph, "" }));
        lines.AddRange(["Second ref[^note] and repeat[^1].", ""]);
        lines.AddRange(paragraphs.Skip(35).SelectMany(paragraph => new[] { paragraph, "" }));
        lines.AddRange(["```md", "[^fake]: inside code fence", "```", "", "[^1]: The footnote text.",
            "    Second paragraph of footnote 1.", "", "[^note]: First note definition.", "", "[^note]: Duplicate ignored."]);
        var text = string.Join("\r\n", lines);
        var result = TranscriptMarkdown.ReadFootnotes(text);
        Require(result.Definitions.Select(definition => definition.Id).SequenceEqual(new[] { "1", "note" }) &&
            text[result.Definitions[0].Source] == "[^1]: The footnote text.\r\n    Second paragraph of footnote 1." &&
            text[result.Definitions[1].Source] == "[^note]: First note definition." &&
            result.References.Select(reference => (reference.Id, reference.Number, reference.Occurrence))
                .SequenceEqual(new[] { ("1", 1, 1), ("note", 2, 1), ("1", 1, 2) }) &&
            result.References.Select(reference => text[reference.Source]).SequenceEqual(new[] { "[^1]", "[^note]", "[^1]" }) &&
            result.References[0].Source.Start.Value == text.IndexOf("[^1]", StringComparison.Ordinal) &&
            result.References[2].Source.Start.Value == text.IndexOf("repeat[^1]", StringComparison.Ordinal) + "repeat".Length &&
            result.References.All(reference => lines[reference.Line][reference.Column..].StartsWith("[^", StringComparison.Ordinal)) &&
            result.Definitions.All(definition => text[definition.Marker] == $"[^{definition.Id}]") &&
            result.LocalInlineMath.Count == 0,
            "existing frozen first-definition, repeat, escaping, fence and multiline CRLF source geometry unchanged");
        AssertSameLiteral(text, result);

        const string definitionText = "[^n]: intro\r    continuation";
        const string interveningText = "\r\n\nReal 😀";
        const string source = "\uFEFF" + definitionText + interveningText + "[^n].";
        var bom = TranscriptMarkdown.ReadFootnotes(source);
        var definition = bom.Definitions.Single();
        var reference = bom.References.Single();
        Require(definition.Source.Start.Value == 1 && definition.Source.End.Value == 1 + definitionText.Length &&
            source[definition.Source] == definitionText && source[definition.Marker] == "[^n]" &&
            definition.Marker.Start.Value == 1 &&
            reference.Source.Start.Value == 1 + definitionText.Length + interveningText.Length &&
            reference.Source.End.Value == source.Length - 1 && source[reference.Source] == "[^n]" &&
            reference.Line == 3 && reference.Column == "Real 😀".Length,
            "existing mixed CR/CRLF/LF/BOM and Unicode UTF-16 raw coordinates unchanged");
        AssertSameLiteral(source, bom);

        const string nested = """
            Actual[^okay], unknown[^missing], nested[^nested].

            > [^nested]: Quoted definition.
            [^nested]: Lazy continuation.

                [^missing]: Indented code.

            <!--
            [^missing]: Comment.
            -->

            Real[^okay], repeat[^OKAY], escaped \[^okay].

            [^okay]: Standalone definition.
            """;
        var scope = TranscriptMarkdown.ReadFootnotes(nested);
        Require(scope.Definitions.Single().Id == "okay" &&
            scope.References.Select(reference => reference.Occurrence).SequenceEqual(new[] { 1, 2, 3 }) &&
            scope.References.Select(reference => nested[reference.Source]).SequenceEqual(new[] { "[^okay]", "[^okay]", "[^OKAY]" }),
            "existing container/comment/unknown/escaped/literal scope preserved");
        AssertSameLiteral(nested, scope);

        const string body = "A note[^ok].\n\n[^ok]: Local text.";
        foreach (var refused in new[] { "<div>\n\n" + body + "\n\n</div>", body + new string('x', 120_001) })
        {
            var ordinary = TranscriptMarkdown.ReadFootnotes(refused);
            Require(ordinary.References.Count == 0 && ordinary.Definitions.Count == 0,
                "existing HTML and document budget refuses targets");
            AssertSameLiteral(refused, ordinary);
        }
        var settled = TranscriptMarkdown.ReadStandaloneSettledFootnotes(body);
        Require(settled.Definitions.Single().Id == "ok" &&
            settled.References.Single().Id == "ok" && settled.LocalInlineMath.Count == 0,
            "plain existing settled Chat/PR standalone reference remains admitted without local math");
        Console.WriteLine("Native Files inline math430 inherited regression accepted: frozen duplicate/repeated/multiline spans, BOM Unicode coordinates, container and HTML/document bounds, and ordinary strict settled scope unchanged.");

        static void AssertSameLiteral(string source, TranscriptMarkdown.Footnotes ordinary)
        {
            var enabled = TranscriptMarkdown.ReadOwnedLocalMathFootnotes(source);
            Require(enabled.LocalInlineMath.Count == 0 &&
                enabled.Definitions.SequenceEqual(ordinary.Definitions) &&
                enabled.References.SequenceEqual(ordinary.References) &&
                enabled.DuplicateDefinitions.SequenceEqual(ordinary.DuplicateDefinitions),
                "explicit local math mode with no admitted math preserves existing exact footnote spans");
        }
    }
}
