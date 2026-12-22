using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MarkdownFootnoteSpansTests
{
    [Fact]
    public void FrozenReferencesAndFirstDefinitionsPreserveOriginalOffsets()
    {
        var lines = new List<string>
        {
            "A footnote reference.[^1] Escaped \\[^1], code `[^1]`, [link](https://example.com/[^1]).",
            ""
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
        Assert.Equal(new[] { "1", "note" }, result.Definitions.Select(definition => definition.Id));
        Assert.Equal("[^1]: The footnote text.\r\n    Second paragraph of footnote 1.", text[result.Definitions[0].Source]);
        Assert.Equal("[^note]: First note definition.", text[result.Definitions[1].Source]);
        Assert.Equal(new[] { ("1", 1, 1), ("note", 2, 1), ("1", 1, 2) },
            result.References.Select(reference => (reference.Id, reference.Number, reference.Occurrence)));
        Assert.Equal(new[] { "[^1]", "[^note]", "[^1]" }, result.References.Select(reference => text[reference.Source]));
        Assert.Equal(text.IndexOf("[^1]", StringComparison.Ordinal), result.References[0].Source.Start.Value);
        Assert.Equal(text.IndexOf("repeat[^1]", StringComparison.Ordinal) + "repeat".Length, result.References[2].Source.Start.Value);
        Assert.All(result.References, reference => Assert.StartsWith("[^", lines[reference.Line][reference.Column..]));
        Assert.All(result.Definitions, definition =>
            Assert.Equal($"[^{definition.Id}]", text[definition.Marker]));
    }

    [Fact]
    public void FirstLineBomAndMixedLineEndingsDoNotShiftTheRawUtf16Spans()
    {
        const string definitionText = "[^n]: intro\r    continuation";
        const string interveningText = "\r\n\nReal 😀";
        const string source = "\uFEFF" + definitionText + interveningText + "[^n].";

        var result = TranscriptMarkdown.ReadFootnotes(source);
        var definition = Assert.Single(result.Definitions);
        var reference = Assert.Single(result.References);

        Assert.Equal(1, definition.Source.Start.Value);
        Assert.Equal(1 + definitionText.Length, definition.Source.End.Value);
        Assert.Equal(definitionText, source[definition.Source]);
        Assert.Equal("[^n]", source[definition.Marker]);
        Assert.Equal(1, definition.Marker.Start.Value);
        Assert.Equal(1 + definitionText.Length + interveningText.Length, reference.Source.Start.Value);
        Assert.Equal(source.Length - 1, reference.Source.End.Value);
        Assert.Equal("[^n]", source[reference.Source]);
        Assert.Equal(3, reference.Line);
        Assert.Equal("Real 😀".Length, reference.Column);
    }

    [Fact]
    public void KeepsNestedAndUnsupportedSyntaxFromContributingLocalTargets()
    {
        const string text = """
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
        var result = TranscriptMarkdown.ReadFootnotes(text);
        Assert.Equal("okay", Assert.Single(result.Definitions).Id);
        Assert.Equal(new[] { 1, 2, 3 }, result.References.Select(reference => reference.Occurrence));
        Assert.Equal(new[] { "[^okay]", "[^okay]", "[^OKAY]" }, result.References.Select(reference => text[reference.Source]));
    }

    [Fact]
    public void RefusesAmbiguousHtmlAndDocumentsBeyondTheBound()
    {
        const string body = "A note[^ok].\n\n[^ok]: Local text.";
        Assert.Empty(TranscriptMarkdown.ReadFootnotes("<div>\n\n" + body + "\n\n</div>").References);
        Assert.Empty(TranscriptMarkdown.ReadFootnotes(body + new string('x', 120_001)).Definitions);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => TranscriptMarkdown.ReadFootnotes(body, stop.Token));
    }
}
