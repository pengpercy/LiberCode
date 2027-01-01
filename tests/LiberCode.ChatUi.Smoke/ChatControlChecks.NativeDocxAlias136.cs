using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using LiberCode.Core.Preview;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Exact frozen officeArchive.test.ts:136 plus adjacent :117 native
    // controls. All archives are inert synthetic memory; no host paths,
    // filesystem extraction, network requests, or XML evaluation occur.
    internal static void NativeDocxAlias136()
    {
        const string word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string vml = "urn:schemas-microsoft-com:vml";
        const string package = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string alias = "%2e%2e/word/document.xml";
        const string upperAlias = "%2E%2E/word/document.xml";
        const string aliasError = "Word header relationship aliases the document body part.";

        var clean = Make(null);
        RequireBody(clean, "same exact frozen ordinary Word package without the malformed relationship renders Body text");
        var frozen = Make(alias);
        VerifyFrozen(frozen);
        Console.WriteLine("Native DOCX alias :136 preflight: exact four-part frozen Word archive with unused internal header encoded parent alias of main body; independently verified literal relationship and Body text; clean exact package renders.");

        var invalid = Read(frozen, out var failure);
        if (failure is null && IsBody(invalid))
            Console.WriteLine("Native DOCX alias :136 old outcome: malformed same-package main body alias was silently ignored; Body text still renders.");
        Require(invalid is null && failure == aliasError,
            "exact frozen internal DOCX header alias of the main body must reject the whole native preview, even unused");

        // An explicitly Internal target and both escape-case forms are the
        // same prohibited alias. Referenced or unused, the body remains the
        // same unique part and cannot be confused with a header part.
        RequireAlias(Make(alias, targetMode: "Internal", referenced: true), "referenced explicit Internal lowercase alias");
        RequireAlias(Make(upperAlias, targetMode: "Internal", referenced: true, headerMember: true), "prior uppercase referenced vector now rejects rather than silently ignoring");
        RequireAlias(Make(upperAlias, targetMode: "Internal"), "unused explicit Internal uppercase alias");
        Console.WriteLine("Native DOCX alias :136 intentional guard: referenced and unused, omitted and explicit Internal, uppercase/lowercase escapes reject the same unique main-part alias.");

        // The three admitted role-specific literal aliases from frozen :117
        // still map the ordinary header within the same package, exactly once.
        foreach (var legal in new[] { "header 1.xml", "/word/header 1.xml", "%2E%2E/word/header 1.xml" })
        {
            var parsed = Read(Make(legal, targetMode: "Internal", referenced: true, headerMember: true), out var error);
            Require(error is null && parsed is not null &&
                parsed.Lines.Select(line => line.Text).SequenceEqual(["Body text", "Header text"]) &&
                parsed.RetainedParts.Count(part => part == "word/header 1.xml") == 1 &&
                !parsed.HasTruncatedBody && !parsed.HasOmittedEmbeddedImages,
                "same-package literal header preserved exactly once for " + legal);
        }

        // Keep the five existing unrelated safe-ignore vectors (rather than
        // replacing the entire prior assertion) and four scope controls.
        foreach (var (target, mode, role) in new (string, string?, string)[]
        {
            ("header%201.xml", "Internal", "header"),
            ("word/header 1.xml", "Internal", "header"),
            ("%2E%2E/%2E%2E/word/header 1.xml", "Internal", "header"),
            ("//word/header 1.xml", "Internal", "header"),
            ("header 1.xml", "External", "header"),
            (alias, "External", "header"),
            (alias, "Internal", "footer"),
            (alias + ".bak", "Internal", "header"),
            ("%2e%2e/word/DOCUMENT.xml", "Internal", "header")
        })
            RequireBody(Make(target, targetMode: mode, referenced: true, headerMember: true, role: role),
                "unrelated non-admitted target remains safe-ignore: " + role + " " + mode + " " + target);

        RequireBody(clean, "clean package still renders after deliberate rejection");
        Console.WriteLine("Native DOCX alias :136 accepted: exact frozen unused same-package main-part alias rejected; three additional alias forms reject, three legal literal headers render once, nine unrelated safe-ignore controls and immutable source bytes preserved.");

        void VerifyFrozen(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            Require(zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal).SequenceEqual(
                new[] { "[Content_Types].xml", "_rels/.rels", "word/_rels/document.xml.rels", "word/document.xml" }),
                "fixture contains exactly the four frozen package members");
            using var relationship = zip.GetEntry("word/_rels/document.xml.rels")!.Open();
            using var body = zip.GetEntry("word/document.xml")!.Open();
            var target = XDocument.Load(relationship).Root!.Elements().Single();
            Require(target.Name == XName.Get("Relationship", package) &&
                (string?)target.Attribute("Id") == "hdr" &&
                (string?)target.Attribute("Type") == rel + "/header" &&
                (string?)target.Attribute("Target") == alias &&
                target.Attribute("TargetMode") is null,
                "exact frozen unused internal header alias has no explicit TargetMode");
            var doc = XDocument.Load(body);
            Require(doc.Descendants(XName.Get("t", word)).Single().Value == "Body text" &&
                !doc.Descendants(XName.Get("headerReference", word)).Any() &&
                (string?)doc.Descendants(XName.Get("pgSz", word)).Single().Attribute(XName.Get("w", word)) == "12240" &&
                (string?)doc.Descendants(XName.Get("pgSz", word)).Single().Attribute(XName.Get("h", word)) == "15840",
                "exact frozen Body text and section page size, with no requested header");
        }

        static bool IsBody(DocxDocumentPreview? parsed) => parsed is not null &&
            parsed.Lines.Select(line => line.Text).SequenceEqual(["Body text"]) &&
            !parsed.RetainedParts.Contains("word/header 1.xml") &&
            !parsed.HasTruncatedBody && !parsed.HasOmittedEmbeddedImages && parsed.EmbeddedPngs.Count == 0;

        void RequireBody(byte[] bytes, string label)
        {
            var parsed = Read(bytes, out var error);
            Require(error is null && IsBody(parsed), label);
        }

        void RequireAlias(byte[] bytes, string label)
        {
            var parsed = Read(bytes, out var error);
            Require(parsed is null && error == aliasError, label);
        }

        static DocxDocumentPreview? Read(byte[] bytes, out string? error)
        {
            var before = SHA256.HashData(bytes);
            using var stream = new MemoryStream(bytes, writable: false);
            try
            {
                error = null;
                return DocxDocumentPreview.Read(stream);
            }
            catch (InvalidDataException rejection)
            {
                error = rejection.Message;
                return null;
            }
            finally
            {
                Require(SHA256.HashData(bytes).AsSpan().SequenceEqual(before),
                    "ordinary native DOCX projection never changes compressed source bytes");
            }
        }

        byte[] Make(string? target, string? targetMode = null, bool referenced = false,
            bool headerMember = false, string role = "header")
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Put("[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="svg" ContentType="image/svg+xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
                    """);
                Put("_rels/.rels",
                    $"<Relationships xmlns=\"{package}\"><Relationship Id=\"officeDocument\" Type=\"{rel}/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                var modeAttribute = targetMode is null ? "" : $" TargetMode=\"{targetMode}\"";
                var extra = target is null ? "" : $"<Relationship Id=\"hdr\" Type=\"{rel}/{role}\" Target=\"{target}\"{modeAttribute}/>";
                Put("word/_rels/document.xml.rels", $"<Relationships xmlns=\"{package}\">{extra}</Relationships>");
                if (headerMember)
                    Put("word/header 1.xml", $"<w:hdr xmlns:w=\"{word}\">{Paragraph("Header text")}</w:hdr>");
                var section = referenced ? $"<w:{role}Reference w:type=\"default\" r:id=\"hdr\"/>" : "";
                Put("word/document.xml",
                    $"<w:document xmlns:w=\"{word}\" xmlns:v=\"{vml}\" xmlns:r=\"{rel}\"><w:body>{Paragraph("Body text")}<w:sectPr>{section}<w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr></w:body></w:document>");

                void Put(string path, string xml)
                {
                    using var output = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
                    output.Write(Encoding.UTF8.GetBytes(xml));
                }
            }
            return stream.ToArray();

            static string Paragraph(string text) => $"<w:p><w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";
        }
    }
}
