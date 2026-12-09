using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3EpubPreviewTests
{
    // 15a3ce8 apps/web/src/components/files/FilePreviewPanel.test.ts:502–557
    // "reads EPUB chapters in spine order and removes active and remote content".
    [Fact]
    public void ReadsTheExactSpineInOrderWithoutOpeningActiveOrRemoteResources()
    {
        using var stream = Package("Book/book.opf", """
            <item id="a" href="one.xhtml" media-type="application/xhtml+xml"/>
            <item id="b" href="two&amp;&#x26;&#38;.xhtml" media-type="application/xhtml+xml"/>
            """, """<itemref idref="b"/><itemref idref="a"/>""", [
            ("Book/one.xhtml", $"<html><head><title>{new string('a', 119)}🚀</title></head><body>" + """
            <h1>First chapter</h1><ol reversed="reversed"><li>First</li><li>Second</li><li>Third</li></ol>
            <img src="cover.png" alt="Cover"/><img src="logo.jpg" alt="Logo"/><img src="https://example.com/tracker.png"/>
            <script>alert(1)</script><style>@import "https://example.com/style.css";</style>
            <iframe src="https://example.com/frame">Hidden frame fallback</iframe>
            <a href="https://example.com/link" onclick="alert(2)">Visible link label</a>
            <div hidden="hidden">Hidden text</div></body></html>
            """),
            ("Book/two&&&.xhtml", """
            <?xml-stylesheet href="a<b.css"?><!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd">
            <html><head><title>Second</title></head><body><h1>Second chapter</h1>
            <p>A&nbsp;B &copy; &mdash; &NotEqualTilde; &amp;lt;</p><p>Run <tt>make install</tt> with <acronym title="GNU Compiler Collection">GCC</acronym>.</p>
            <center><p>Archive <strike>draft</strike> edition</p></center><pre><![CDATA[Use &amp; and &lt; literally]]></pre>
            <pre><![CDATA[<!DOCTYPE html><!ENTITY author "Ada">]]></pre><!-- <!ENTITY note "x"> -->
            <img src="cover.png" alt="&lt; &copy; &NotEqualTilde;"/></body></html>
            """),
            ("Book/cover.png", "invalid local raster; must not be opened"),
            ("Book/logo.jpg", new string('x', EpubPreviewReader.MaximumChapterBytes + 8)),
        ]);

        var result = EpubPreviewReader.Read(stream);
        var (first, second) = (result.Chapters[0], result.Chapters[1]);
        Assert.Equal(["Second", new string('a', 119)], result.Chapters.Select(chapter => chapter.Title));
        Assert.Contains("A\u00a0B © — ≂̸ &lt;", first.Text);
        Assert.Contains("Run make install with GCC.", first.Text);
        Assert.DoesNotContain("GNU Compiler Collection", first.Text);
        Assert.Contains("Archive draft edition", first.Text);
        Assert.Contains("Use &amp; and &lt; literally", first.Text);
        Assert.Contains("""<!DOCTYPE html><!ENTITY author "Ada">""", first.Text);
        Assert.Contains(first.Blocks.SelectMany(block => block.Runs),
            run => run.Text == "make install" && run.Style == EpubTextStyle.Monospace);
        Assert.Contains(first.Blocks.SelectMany(block => block.Runs),
            run => run.Text == "draft" && run.Style == EpubTextStyle.Strike);
        Assert.Equal([3, 2, 1], second.Blocks.Where(block => block.Kind == EpubBlockKind.ListItem).Select(block => block.ListNumber));
        Assert.Contains("Visible link label", second.Text);
        Assert.DoesNotContain("http", second.Text);
        Assert.DoesNotContain("alert", second.Text);
        Assert.DoesNotContain("Cover", second.Text);
        Assert.DoesNotContain("Logo", second.Text);
        Assert.DoesNotContain("Hidden", second.Text);
    }

    // L459 and L482 are deliberately not reported as CSS-renderer parity:
    // exact pinned fixture shapes are read, but CSS is never opened or emitted.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StylesheetMediaAndMalformedNamespaceStayOutsideTheNativeTextModel(bool imported)
    {
        var css = imported ? "@import url(\"fonts.css\") screen;\nh1{color:blue}" :
            "@namespace x \"urn:x\";" + string.Concat(Enumerable.Repeat("/* a */ ", 3000)) + "@namespace";
        var media = imported ? " media=\"screen\"" : "";
        using var stream = OneChapter($"<html><head><link rel=\"stylesheet\" href=\"book.css\"{media}/></head><body><p>Text</p></body></html>",
            ("book.css", css), ("fonts.css", "@namespace x \"urn:x\";x|p{color:red}"));
        var chapter = Assert.Single(EpubPreviewReader.Read(stream).Chapters);
        Assert.Equal("Text", chapter.Text);
        Assert.Equal(EpubTextStyle.None, Assert.Single(Assert.Single(chapter.Blocks).Runs).Style);
    }

    [Theory]
    [InlineData("""<!DOCTYPE html [<!ENTITY external SYSTEM "file:///does-not-exist">]><html><body>&external;</body></html>""")]
    [InlineData("""<!DOCTYPE html SYSTEM "https://example.invalid/outside.dtd"><html><body>Text</body></html>""")]
    [InlineData("""<html><body><p title="<!--">x</p><!DOCTYPE html [<!ENTITY e "boom">]><b title="-->">&e;</b></body></html>""")]
    [InlineData("""<html><body><p>&unknown;</p></body></html>""")]
    public void RejectsUnsupportedMarkupRatherThanExpandingOrLoadingEntities(string source)
    {
        using var stream = OneChapter(source);
        Assert.Throws<InvalidDataException>(() => EpubPreviewReader.Read(stream));
    }

    [Theory]
    [InlineData("../outside.xhtml")]
    [InlineData("%2e%2e/outside.xhtml")]
    [InlineData("https://example.invalid/remote.xhtml")]
    [InlineData("file:///private.xhtml")]
    [InlineData("%2Fprivate.xhtml")]
    [InlineData("C%3A/private.xhtml")]
    public void RejectsAStandaloneChapterOutsideTheArchiveRoute(string href)
    {
        using var stream = Package("book.opf", $"<item id=\"x\" href=\"{href}\" media-type=\"application/xhtml+xml\"/>",
            """<itemref idref="x"/>""", []);
        Assert.Throws<InvalidDataException>(() => EpubPreviewReader.Read(stream));
    }

    [Fact]
    public void IgnoresRemoteSpineItemsBetweenTheAuthorizedLocalChaptersWithoutSortingThem()
    {
        using var stream = Package("Book/book.opf", """
            <item id="a" href="a.xhtml" media-type="application/xhtml+xml"/>
            <item id="b" href="https://example.invalid/b" media-type="application/xhtml+xml"/>
            <item id="c" href="../c.xhtml" media-type="application/xhtml+xml"/>
            """, """<itemref idref="c"/><itemref idref="b"/><itemref idref="a"/>""",
            [("Book/a.xhtml", "<html><body>A</body></html>"), ("c.xhtml", "<html><body>C</body></html>")]);
        var result = EpubPreviewReader.Read(stream);
        Assert.True(result.Truncated);
        Assert.Equal(["C", "A"], result.Chapters.Select(chapter => chapter.Text));
    }

    [Fact]
    public void RejectsDuplicateArchiveEntriesAndDrmWithoutOpeningAssets()
    {
        using var duplicate = OneChapter("<html><body>One</body></html>", ("one.xhtml", "<html><body>Two</body></html>"));
        Assert.Throws<InvalidDataException>(() => EpubPreviewReader.Read(duplicate));
        using var drm = OneChapter("<html><body>Text</body></html>", ("META-INF/license.lcpl", "do not read"));
        Assert.Throws<InvalidDataException>(() => EpubPreviewReader.Read(drm));
    }

    [Fact]
    public void RejectsDepthBombAndBoundsVisibleTextWithoutSplittingSurrogates()
    {
        using var deep = OneChapter("<html><body>" + string.Concat(Enumerable.Repeat("<div>", 64)) +
            "Text" + string.Concat(Enumerable.Repeat("</div>", 64)) + "</body></html>");
        Assert.Throws<InvalidDataException>(() => EpubPreviewReader.Read(deep));
        using var longChapter = OneChapter($"<html><body><p>{string.Concat(Enumerable.Repeat("🚀", 70_000))}</p></body></html>");
        var result = EpubPreviewReader.Read(longChapter);
        Assert.True(result.Truncated);
        var visible = Assert.Single(result.Chapters).Text;
        Assert.InRange(visible.Length, 100_000, 128 * 1024);
        Assert.True(char.IsLowSurrogate(visible[^1]));
    }

    [Fact]
    public void HonorsCancellationAndCheapZipBudgetBeforeOpeningAnEntry()
    {
        using var token = new CancellationTokenSource();
        token.Cancel();
        using var ordinary = OneChapter("<html><body>Text</body></html>");
        Assert.Throws<OperationCanceledException>(() => EpubPreviewReader.Read(ordinary, token.Token));
        using var oversized = new MemoryStream(new byte[EpubPreviewReader.MaximumArchiveBytes + 1]);
        Assert.Throws<InvalidDataException>(() => EpubPreviewReader.Read(oversized));
    }

    private static MemoryStream OneChapter(string source, params (string Path, string Text)[] extras) =>
        Package("book.opf", """<item id="one" href="one.xhtml" media-type="application/xhtml+xml"/>""",
            """<itemref idref="one"/>""", [("one.xhtml", source), .. extras]);

    private static MemoryStream Package(string opf, string manifest, string spine, (string Path, string Text)[] files)
    {
        var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            Entry("META-INF/container.xml", $"<container><rootfiles><rootfile full-path=\"{opf}\"/></rootfiles></container>");
            Entry(opf, $"<package><manifest>{manifest}</manifest><spine>{spine}</spine></package>");
            foreach (var (path, text) in files) Entry(path, text);

            void Entry(string path, string text)
            {
                using var content = zip.CreateEntry(path).Open();
                content.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        result.Position = 0;
        return result;
    }
}
