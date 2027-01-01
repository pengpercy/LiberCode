using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen officeArchive.test.ts:198, native declared-size boundary only.
    // No filesystem extraction, external resource, XML evaluation, provider or
    // inflated oversized member participates: all packages are synthetic memory.
    internal static void NativePptxXmlMemberLimit198()
    {
        const int xmlLimit = 8 * 1024 * 1024; // frozen, independent of product constant
        const string uppercasePart = "ppt/slides/slide1.XML";
        const string budgetMessage = "Declared PPTX XML part exceeds the 8 MiB expanded-size limit.";
        const string visible = "Visible ordinary slide two";
        const string pns = "http://schemas.openxmlformats.org/presentationml/2006/main";
        const string ans = "http://schemas.openxmlformats.org/drawingml/2006/main";
        const string rns = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string rels = "http://schemas.openxmlformats.org/package/2006/relationships";

        var clean = Package(null, 0);
        RequireVisible(clean, "ordinary supported slide2 clean control");
        var oversized = Package(uppercasePart, xmlLimit + 1);
        RequireMemberMetadata(oversized, uppercasePart, xmlLimit + 1);
        Console.WriteLine("Native PPTX XML member limit :198 preflight: exact compressed 8 MiB+1 uppercase member, clean ordinary slide2 control renders, ZIP directory validated without opening oversized member.");

        // The exact frozen member is deliberately unreferenced in an otherwise
        // valid presentation. A single-entry malformed package alone would
        // also fail OLD for lack of the required parts; it cannot prove this
        // particular limit. OLD instead displays the ordinary referenced slide.
        var result = Read(oversized, out var rejected);
        if (rejected is null && IsVisible(result))
            Console.WriteLine("Native PPTX XML member limit :198 old outcome: ordinary slide2 still renders despite unreferenced 8 MiB+1 uppercase XML member.");
        Require(result is null && rejected == budgetMessage,
            "ordinary native PPTX must reject the declared uppercase XML member over the frozen 8 MiB limit before reading referenced XML");

        // Original exact T3 package: one uppercase expanded entry and no other
        // parts. A distinct budget error proves rejection precedes OPC parsing.
        var frozen = Package(uppercasePart, xmlLimit + 1, onlyMember: true);
        RequireMemberMetadata(frozen, uppercasePart, xmlLimit + 1);
        RequireBudget(frozen, "exact frozen single-entry uppercase archive rejected before missing-part parsing");
        Console.WriteLine("Native PPTX XML member limit :198 frozen vector: exact single uppercase 8 MiB+1 XML member rejected by declared-size budget before OPC parsing.");

        foreach (var suffix in new[] { ".XmL", ".xml" })
        {
            var part = "ppt/slides/slide1" + suffix;
            var candidate = Package(part, xmlLimit + 1);
            RequireMemberMetadata(candidate, part, xmlLimit + 1);
            RequireBudget(candidate, "case-insensitive over-limit XML part " + suffix);
        }

        // Existing referenced-part read budget remains stricter; these are
        // unreferenced archive members only. Exact declared boundary and an
        // unrelated suffix must not introduce blanket archive rejection.
        var atLimit = Package(uppercasePart, xmlLimit);
        RequireMemberMetadata(atLimit, uppercasePart, xmlLimit);
        RequireVisible(atLimit, "unreferenced uppercase XML at exact boundary remains accepted");
        const string nonXmlPart = "ppt/slides/slide1.XML.bak";
        var nonXml = Package(nonXmlPart, xmlLimit + 1);
        RequireMemberMetadata(nonXml, nonXmlPart, xmlLimit + 1);
        RequireVisible(nonXml, "unreferenced non-XML suffix above XML limit remains accepted");
        const int referencedLimit = 2 * 1024 * 1024;
        var referenced = Package(null, 0, oversizedReferenced: true);
        RequireMemberMetadata(referenced, "ppt/slides/slide2.xml", referencedLimit + 1);
        var tooLargeReferenced = Read(referenced, out var referencedError);
        Require(tooLargeReferenced is null &&
            referencedError == "Unsupported or invalid ordinary PPTX slide text preview.",
            "existing stricter referenced XML read budget still refuses 2 MiB+1 valid XML");
        RequireVisible(clean, "clean presentation remains unchanged after refusals");
        Console.WriteLine("Native PPTX XML member limit :198 accepted: frozen uppercase and mixed/lowercase over-limit declarations refused before XML reads; exact-limit and non-XML controls rendered, referenced limit and source bytes unchanged.");

        PptxPresentationText? Read(byte[] bytes, out string? error)
        {
            var before = SHA256.HashData(bytes);
            error = null;
            try { return PptxSlideTextReader.Read(bytes); }
            catch (InvalidDataException failure) { error = failure.Message; return null; }
            finally
            {
                Require(SHA256.HashData(bytes).AsSpan().SequenceEqual(before),
                    "read-only PPTX preview never changes compressed source bytes");
            }
        }

        bool IsVisible(PptxPresentationText? presentation) =>
            presentation is { Slides.Count: 1 } &&
            presentation.Slides[0].Paragraphs.SequenceEqual([visible]);

        void RequireVisible(byte[] bytes, string label)
        {
            var parsed = Read(bytes, out var error);
            Require(error is null && IsVisible(parsed), label);
        }

        void RequireBudget(byte[] bytes, string label)
        {
            var parsed = Read(bytes, out var error);
            Require(parsed is null && error == budgetMessage, label);
        }

        static void RequireMemberMetadata(byte[] bytes, string path, int size)
        {
            // Actual classic ZIP admission and declared lengths are checked;
            // never call ReadEntry for the intentionally oversized member.
            Require(bytes.Length < size, "frozen literal zero payload is actually DEFLATE compressed");
            var archive = LocalArchivePreview.Open("presentation.zip", bytes);
            var entries = archive.Entries.Where(entry => entry.Path == path).ToArray();
            Require(archive.IsZip && entries is [{ Directory: false }] && entries[0].Size == size,
                "exact case-sensitive ZIP member name and declared expanded length are present");
        }

        byte[] Package(string? extraPart, int size, bool onlyMember = false, bool oversizedReferenced = false)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                if (!onlyMember)
                {
                    Put("[Content_Types].xml", """
                        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                          <Default Extension="xml" ContentType="application/xml"/>
                          <Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/>
                          <Override PartName="/ppt/slides/slide2.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>
                        </Types>
                        """);
                    Put("_rels/.rels", $"""
                        <Relationships xmlns="{rels}">
                          <Relationship Id="root" Type="{rns}/officeDocument" Target="ppt/presentation.xml"/>
                        </Relationships>
                        """);
                    Put("ppt/presentation.xml", $"""
                        <p:presentation xmlns:p="{pns}" xmlns:r="{rns}">
                          <p:sldIdLst><p:sldId id="256" r:id="slide"/></p:sldIdLst>
                        </p:presentation>
                        """);
                    Put("ppt/_rels/presentation.xml.rels", $"""
                        <Relationships xmlns="{rels}">
                          <Relationship Id="slide" Type="{rns}/slide" Target="slides/slide2.xml"/>
                        </Relationships>
                        """);
                    Put("ppt/slides/slide2.xml", $"""
                        <p:sld xmlns:p="{pns}" xmlns:a="{ans}">
                          <p:cSld><p:spTree>
                            <p:sp><p:nvSpPr><p:cNvPr id="2" name="Title"/></p:nvSpPr>
                              <p:txBody><a:p><a:r><a:t>{visible}</a:t></a:r></a:p></p:txBody>
                            </p:sp>
                          </p:spTree></p:cSld>
                        </p:sld>
                        """, oversizedReferenced ? 2 * 1024 * 1024 + 1 : 0);
                }

                if (extraPart is not null)
                {
                    // Same exact all-zero expanded payload as frozen JSZip
                    // vector, but stream the synthetic generation in small
                    // chunks rather than allocating an 8+ MiB source array.
                    using var payload = zip.CreateEntry(extraPart, CompressionLevel.Optimal).Open();
                    var zero = new byte[8192];
                    for (var remaining = size; remaining > 0;)
                    {
                        var count = Math.Min(remaining, zero.Length);
                        payload.Write(zero, 0, count);
                        remaining -= count;
                    }
                }

                void Put(string path, string xml, int padToBytes = 0)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Optimal).Open(),
                        new UTF8Encoding(false));
                    writer.Write(xml);
                    // Trailing XML whitespace keeps the package structurally
                    // valid and isolates the existing declared per-part limit.
                    if (padToBytes > 0)
                    {
                        var spaces = new string(' ', 8192);
                        for (var remaining = padToBytes - Encoding.UTF8.GetByteCount(xml); remaining > 0;)
                        {
                            var count = Math.Min(remaining, spaces.Length);
                            writer.Write(spaces.AsSpan(0, count));
                            remaining -= count;
                        }
                    }
                }
            }
            return stream.ToArray();
        }
    }
}
