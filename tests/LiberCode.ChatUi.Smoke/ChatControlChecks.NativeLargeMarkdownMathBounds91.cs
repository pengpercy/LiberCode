using System.Text;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only direct decoder controls. This exercises the existing inert
    // source splitter with literal strings, never a renderer or a file read.
    internal static void NativeLargeMarkdownMathBounds91()
    {
        Require(OperatingSystem.IsLinux(), "isolated native Linux decoder controls");
        const string opener = "$$\n\n";
        const string remainder = "Inside math\n$$\n";
        const string formula = opener + remainder;
        var prefix = Prefix(14, "\n");
        var crlf = Prefix(14, "\r\n");
        var crlfFormula = formula.Replace("\n", "\r\n", StringComparison.Ordinal);
        Admitted(crlfFormula);
        Exact(crlf + crlfFormula, (crlf, false), (crlfFormula, false));
        Exact("Prior prose\n\n" + formula, ("Prior prose\n\n" + formula, false));
        Console.WriteLine("Native large Markdown math bounds 91 accepted CRLF exact complete formula and unchanged already-fitting source.");

        var shortPrefix = Prefix(4, "\n");
        var lineLimit = opener + string.Concat(Enumerable.Repeat("x\n", 29)) + "$$\n";
        Require(lineLimit.Count(c => c == '\n') == 32, "exact total 32-line source limit including delimiters");
        Admitted(lineLimit);
        Exact(shortPrefix + lineLimit, (shortPrefix, false), (lineLimit, false));
        var charLimit = opener + new string('x', 4088) + "\n$$\n";
        Require(charLimit.Length == 4096, "exact raw 4096-character source limit including delimiters");
        Admitted(charLimit);
        Exact(shortPrefix + charLimit, (shortPrefix, false), (charLimit, false));
        Console.WriteLine("Native large Markdown math bounds 91 accepted original hard line/character limits: complete 32 lines and 4096 chars, no budget relaxation.");

        // Previously handled ordinary section boundaries must remain exact
        // when the candidate's admission or original whole-section fit fails.
        Exact(prefix + opener + "Inside math\n", (prefix + opener, false), ("Inside math\n", false));
        var excessiveLines = opener + string.Concat(Enumerable.Repeat("x\n", 30)) + "$$\n";
        Require(excessiveLines.Count(c => c == '\n') == 33, "actual total 33-line candidate exceeds section budget");
        Admitted(excessiveLines);
        Exact(prefix + excessiveLines, (prefix + opener, false), (excessiveLines[opener.Length..], false));
        var excessiveChars = opener + new string('x', 4089) + "\n$$\n";
        Require(excessiveChars.Length == 4097, "actual raw 4097-character candidate exceeds section budget");
        Admitted(excessiveChars);
        Exact(prefix + excessiveChars, (prefix + opener, false), (excessiveChars[opener.Length..], false));
        var noBlank = "$$\n" + string.Concat(Enumerable.Repeat("x\n", 20)) + "$$\n";
        Admitted(noBlank);
        var firstNoBlank = prefix + "$$\n" + string.Concat(Enumerable.Repeat("x\n", 16));
        Exact(prefix + noBlank, (firstNoBlank, false), ((prefix + noBlank)[firstNoBlank.Length..], false));
        var indented = " $$\n\n";
        Admitted(indented + remainder);
        Exact(prefix + indented + remainder, (prefix + indented, false), (remainder, false));
        const string ambiguousCloser = "Inside math\n$$ \n";
        Admitted(opener + ambiguousCloser);
        Exact(prefix + opener + ambiguousCloser, (prefix + opener, false), (ambiguousCloser, false));
        Console.WriteLine("Native large Markdown math bounds 91 accepted six unchanged refusals: unclosed, 33 lines, 4097 chars, no true internal blank, indented opener, ambiguous closer.");

        // A containing markup/list or any prior forced section is not proof
        // that current ordinary text is at the top level. No HTML is rendered.
        foreach (var marker in new[] { "<details>\n", "<!--\n", "1. list item\n", "    code\n", "---\n" })
        {
            var containing = marker + Prefix(13, "\n");
            Exact(containing + formula, (containing + opener, false), (remainder, false));
        }
        var earlier = "<!--\n" + Prefix(14, "\n");
        Exact(earlier + prefix + formula, (earlier, false), (prefix + opener, false), (remainder, false));
        var fenced = "```md\n" + formula + "```\n";
        Exact(prefix + fenced, (prefix, false), (fenced, false));
        const string quotedFenceRemainder = "> ```md\nexample\n> ```\n$$\n";
        Admitted(opener + quotedFenceRemainder);
        // The unquoted body retires the first depth-one fence, and the
        // unquoted math closer separately retires the next depth-one opener.
        Exact(prefix + opener + quotedFenceRemainder, (prefix + opener, false),
            ("> ```md\n", true), ("example\n", false), ("> ```\n", true), ("$$\n", false));
        const string topFenceRemainder = "```md\nexample\n```\n$$\n";
        Require(!TranscriptMarkdown.TryReadNativeDisplayMath(TranscriptMarkdown.SplitLines(opener + topFenceRemainder),
            0, out _, out _), "existing native parser refuses a top-level fence body");
        Exact(prefix + opener + topFenceRemainder, (prefix + opener, false), (topFenceRemainder, false));
        Console.WriteLine("Native large Markdown math bounds 91 accepted nine unchanged containing/fence controls: five prefix markers, later section, top-level containing fence, quoted and ordinary fence bodies.");
        Console.WriteLine("Native large Markdown math bounds 91 accepted: direct inert decode preserves every exact source character, original section limits and unchanged refusal boundaries without an HTML renderer.");

        static string Prefix(int lines, string newline) =>
            string.Concat(Enumerable.Repeat("Prior prose" + newline, lines)) + newline;

        static void Admitted(string source)
        {
            var rawLines = TranscriptMarkdown.SplitLines(source);
            Require(TranscriptMarkdown.TryReadNativeDisplayMath(rawLines, 0, out var text, out var after) &&
                text.Length > 0 && after == rawLines.Length - 1, "existing native parser admits the complete literal bounded formula");
        }

        static void Exact(string source, params (string Source, bool Literal)[] expected)
        {
            var sections = ReadOnlyMarkdownPreview.Decode(Encoding.UTF8.GetBytes(source), default);
            Require(sections is not null && sections.Select(section => (section.Source, section.Literal)).SequenceEqual(expected) &&
                string.Concat(sections.Select(section => section.Source)) == source && sections.All(section =>
                    section.Source.Length is > 0 and <= 4096 && section.Source.Count(c => c == '\n') <= 32 &&
                    !char.IsLowSurrogate(section.Source[0]) && !char.IsHighSurrogate(section.Source[^1]) &&
                    section.Source[^1] != '\r'), "exact inert decoder source sections and unchanged hard bounds");
        }
    }
}
