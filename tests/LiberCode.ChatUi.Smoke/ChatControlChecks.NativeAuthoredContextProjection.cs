using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAuthoredContextProjection()
    {
        const string raw = "look at [a_b*.ts](t3-context://v1/mention/ctx1) and https://example.com";
        const string display = "look at a_b*.ts and https://example.com";
        var p = Project(raw, display);
        Require(p.RawOccurrenceOffset(8) == 9 && p.RawOccurrenceOffset(14) == 15 &&
            p.RawOccurrenceOffset(20) == raw.IndexOf("https:", StringComparison.Ordinal) &&
            p.RawOccurrenceOffset(display.Length) == raw.Length,
            "literal label, following URL and terminal boundary retain exact source offsets");
        Require(p.CopyRawRange(0, 19) == raw[..raw.IndexOf(" https:", StringComparison.Ordinal)] &&
            p.CopyRawRange(9, 14) == "_b*.t" &&
            p.CopyRawRange(8, 15) == "[a_b*.ts](t3-context://v1/mention/ctx1)" &&
            p.CopyRawRange(-1, 3) == "" && p.CopyRawRange(0, display.Length + 1) == "",
            "full label copies original token and partial label only actual characters; invalid ranges refused");
        var uri = new Uri("https://example.com");
        Require(p.IsUnchangedRawLink(20, display.Length, uri) &&
            !p.IsUnchangedRawLink(8, 15, uri) &&
            !p.IsUnchangedRawLink(20, display.Length, new Uri("https://example.net")),
            "only the exact preexisting bare URI may be presented as an existing link");
        Project("[---](t3-context://v1/mention/ctx2)", "---");
        Project("[-config.ts](t3-context://v1/mention/ctx4) https://example.com", "-config.ts https://example.com");
        Project("title\n[===](t3-context://v1/mention/ctx3)", "title\n===");
        const string multi = "first [AB](t3-context://v1/mention/A-1)\r\n[CD](t3-context://v1/mention/B_2)!";
        var m = Project(multi, "first AB\r\nCD!");
        Require(m.CopyRawRange(7, 11) == "B\r\nC" &&
            m.RawOccurrenceOffset(10) == multi.IndexOf("CD", StringComparison.Ordinal),
            "multiple literal references preserve intervening CRLF and partial raw offsets");
        const string synthetic = "[https](t3-context://v1/mention/a)://example.com";
        var inert = Project(synthetic, "https://example.com");
        Require(!inert.IsUnchangedRawLink(0, inert.Display.Length, uri),
            "literal projection may never synthesize a link target absent from raw input");
        foreach (var invalid in new[]
        {
            "[x](t3-context://v1/mention/)", "[x](t3-context://v1/mention/a?b)",
            "[x](t3-context://v2/mention/a)", "[x](t3-context://v1/other/a)",
            "[x](t3-context://v1/mention/a/b)", "[x](t3-context://v1/mention/a%20b)",
            "[x](t3-context://v1/mention/a) [y](https://example.com)",
            "[https://example.com](t3-context://v1/mention/a)",
            "[x](t3-context://v1/mention/a) t3-context://v1/mention/b",
            "\u0060[x](t3-context://v1/mention/a)\u0060", "~~x~~ [x](t3-context://v1/mention/a)",
            "**x** [x](t3-context://v1/mention/a)", "[x\u202E](t3-context://v1/mention/a)",
            "[x](t3-context://v1/mention/a)\u0001", "שלום [x](t3-context://v1/mention/a)",
            "    [x](t3-context://v1/mention/a)", "1. [x](t3-context://v1/mention/a)",
            "[" + new string('x', 97) + "](t3-context://v1/mention/a)",
            "[x](t3-context://v1/mention/" + new string('a', 129) + ")",
            string.Join(" ", Enumerable.Repeat("[x](t3-context://v1/mention/a)", 17))
        })
            Require(AuthoredContextLabelProjection.TryCreate(invalid) is null,
                "unsupported or malformed context remains literal fallback: " + invalid);
        Console.WriteLine("native authored context projection accepted: exact literal frozen labels, raw copy/find mapping and strict malformed/mixed fallback");

        static AuthoredContextLabelProjection Project(string source, string expected)
        {
            var projection = AuthoredContextLabelProjection.TryCreate(source);
            Require(projection is not null && projection.Display == expected &&
                projection.CopyRawRange(0, expected.Length) == source,
                "literal context projects exact text and complete authored raw source");
            return projection!;
        }
    }
}
