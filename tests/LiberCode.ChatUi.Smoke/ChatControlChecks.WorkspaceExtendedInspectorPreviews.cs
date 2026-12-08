using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void WorkspaceExtendedInspectorPreviews()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-extended-inspector-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var rtf = Path.Combine(root, "formatted.rtf");
            File.WriteAllText(rtf, """{\rtf1\ansi{\fonttbl hidden}Hello \b bold\b0\par \u945? <markup>}""");
            var ods = Path.Combine(root, "workbook.ods");
            using (var archive = new ZipArchive(File.Create(ods), ZipArchiveMode.Create))
            using (var content = new StreamWriter(archive.CreateEntry("content.xml").Open()))
                content.Write("""
                    <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                      xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                      xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
                      <office:body><office:spreadsheet><table:table table:name="Budget">
                        <table:table-row><table:table-cell><text:p>Research &amp; design</text:p></table:table-cell></table:table-row>
                      </table:table></office:spreadsheet></office:body>
                    </office:document-content>
                    """);

            var odt = Path.Combine(root, "styled.odt");
            WriteArchive(odt, ("content.xml", """
                <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                    xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                    xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0">
                  <office:automatic-styles>
                    <style:style style:name="Emphasis" style:family="paragraph">
                      <style:text-properties style:text-underline-style="solid"/>
                    </style:style>
                    <style:style style:name="NoLine" style:family="text">
                      <style:text-properties style:text-underline-style="none"/>
                    </style:style>
                  </office:automatic-styles>
                  <office:body><office:text>
                    <text:p text:style-name="Emphasis">underlined <text:span text:style-name="NoLine">plain span</text:span>
                      <text:note text:note-class="footnote"><text:note-citation>1</text:note-citation>
                        <text:note-body><text:p>Saved note</text:p></text:note-body></text:note>
                    </text:p>
                  </office:text></office:body>
                </office:document-content>
                """));
            var odp = Path.Combine(root, "slides.odp");
            WriteArchive(odp,
                ("content.xml", """
                    <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                       xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
                       xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
                      <office:body><office:presentation><draw:page draw:name="Slide one">
                        <draw:frame draw:layer="layout"><draw:text-box><text:p>Visible slide text</text:p></draw:text-box></draw:frame>
                        <draw:frame draw:layer="printeronly"><draw:text-box><text:p>Private print layer</text:p></draw:text-box></draw:frame>
                      </draw:page></office:presentation></office:body>
                    </office:document-content>
                    """),
                ("styles.xml", """
                    <office:document-styles xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                        xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0">
                      <office:master-styles><draw:layer-set>
                        <draw:layer draw:name="printeronly" draw:display="printer"/>
                      </draw:layer-set></office:master-styles>
                    </office:document-styles>
                    """));
            var epub = Path.Combine(root, "book.epub");
            WriteArchive(epub,
                ("META-INF/container.xml", """
                    <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0">
                      <rootfiles><rootfile full-path="EPUB/book.opf" media-type="application/oebps-package+xml"/></rootfiles>
                    </container>
                    """),
                ("EPUB/book.opf", """
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                      <manifest><item id="one" href="one.xhtml" media-type="application/xhtml+xml"/>
                        <item id="two" href="two.xhtml" media-type="application/xhtml+xml"/></manifest>
                      <spine><itemref idref="two"/><itemref idref="one"/></spine>
                    </package>
                    """),
                ("EPUB/one.xhtml", """
                    <html xmlns="http://www.w3.org/1999/xhtml"><head><title>One</title></head><body>
                      <p>The first manifest entry</p></body></html>
                    """),
                ("EPUB/two.xhtml", """
                    <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Two</title></head><body>
                      <p>The first spine entry</p><script>Never-visible script body</script>
                    </body></html>
                    """));
            var csv = Path.Combine(root, "two.csv");
            File.WriteAllText(csv, "name,count\nAda,1\nGrace,2\n");
            store.WriteSetting("project.location:extended-preview", root);
            var thread = store.CreateThread("extended-preview", "Fixture", "Extended preview", Selection);
            vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var inspector = new RightPanelTabs();
            var rtfChip = Chip(rtf);
            var odsChip = Chip(ods);
            var odtChip = Chip(odt);
            var odpChip = Chip(odp);
            var epubChip = Chip(epub);
            var csvChip = Chip(csv);
            var links = new StackPanel { Children = { rtfChip, odsChip, odtChip, odpChip, epubChip, csvChip } };
            var host = new Grid { ColumnDefinitions = new("250,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 950, Height = 550, Content = host, DataContext = vm };
            window.Show();
            Pump(160);

            Click(window, (Button)rtfChip.Content!);
            for (var i = 0; i < 100 && vm.InspectorStyledDocument is null; i++) Pump(25);
            var surface = inspector.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview");
            Require(vm.ActiveInspectorFile?.FullPath == rtf && surface?.IsEffectivelyVisible == true &&
                surface.Inlines is { } runs && runs.OfType<Run>().Any(run => run.Text == "bold" && run.FontWeight == FontWeight.Bold) &&
                runs.OfType<Run>().Any(run => run.Text?.Contains("α <markup>", StringComparison.Ordinal) == true) &&
                !vm.InspectorFileText.Contains("hidden", StringComparison.Ordinal),
                "native RTF preview shows styled Unicode and never interprets markup or destination text");

            Click(window, (Button)odsChip.Content!);
            for (var i = 0; i < 100 && !vm.InspectorFileText.Contains("Research & design", StringComparison.Ordinal); i++) Pump(25);
            Require(vm.ActiveInspectorFile?.FullPath == ods && vm.InspectorStyledDocument is null && surface?.IsEffectivelyVisible == false &&
                vm.InspectorFileText.Contains("Budget", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("Research & design", StringComparison.Ordinal),
                "native ODS preview changes from rich text to the scoped workbook and shows its saved sheet name and value");
            Click(window, (Button)odtChip.Content!);
            for (var i = 0; i < 100 && vm.InspectorStyledDocument is null; i++) Pump(25);
            Require(vm.ActiveInspectorFile?.FullPath == odt && surface?.IsEffectivelyVisible == true &&
                surface.Inlines is { } odtRuns &&
                odtRuns.OfType<Run>().Any(run => run.Text?.Contains("underlined", StringComparison.Ordinal) == true &&
                    run.TextDecorations?.Any(item => item.Location == TextDecorationLocation.Underline) == true) &&
                odtRuns.OfType<Run>().Any(run => run.Text == "plain span" && run.TextDecorations is not { Count: > 0 }) &&
                odtRuns.OfType<Run>().Any(run => run.Text == "1" && run.BaselineAlignment == BaselineAlignment.Superscript) &&
                vm.InspectorFileText.Contains("Saved note", StringComparison.Ordinal),
                "native ODT preview uses the document style, an explicit override, and a superscript note citation");

            Click(window, (Button)odpChip.Content!);
            for (var i = 0; i < 100 && !vm.InspectorFileText.Contains("Visible slide text", StringComparison.Ordinal); i++) Pump(25);
            Require(vm.ActiveInspectorFile?.FullPath == odp && vm.InspectorStyledDocument is null &&
                vm.InspectorFileText.Contains("Slide one", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("Visible slide text", StringComparison.Ordinal) &&
                !vm.InspectorFileText.Contains("Private print layer", StringComparison.Ordinal),
                "native ODP preview reads only the scoped saved visible layer");
            Click(window, (Button)epubChip.Content!);
            for (var i = 0; i < 100 && !vm.InspectorFileText.Contains("The first manifest entry", StringComparison.Ordinal); i++) Pump(25);
            var first = vm.InspectorFileText.IndexOf("The first spine entry", StringComparison.Ordinal);
            var following = vm.InspectorFileText.IndexOf("The first manifest entry", StringComparison.Ordinal);
            Require(vm.ActiveInspectorFile?.FullPath == epub && vm.InspectorStyledDocument is null &&
                first >= 0 && following > first && !vm.InspectorFileText.Contains("Never-visible script body", StringComparison.Ordinal),
                "native EPUB reads the spine order without including or executing active content");
            Click(window, (Button)csvChip.Content!);
            var summary = inspector.FindControl<TextBlock>("InspectorDelimitedStatus");
            for (var i = 0; i < 100 && summary?.IsEffectivelyVisible != true; i++) Pump(25);
            Require(vm.ActiveInspectorFile?.FullPath == csv && summary?.IsEffectivelyVisible == true &&
                summary.Text is { } status && (status.Contains("2 rows · 2 columns ·", StringComparison.Ordinal) ||
                    status.Contains("2 行 · 2 列 ·", StringComparison.Ordinal)) && status.EndsWith(" B", StringComparison.Ordinal) &&
                vm.InspectorFileLines.Any(row => row.Text.Contains("Grace", StringComparison.Ordinal)),
                "actual CSV preview shows non-header row and column counts plus size");
            Console.WriteLine("T3 rich previews: native RTF and ODT styles, saved ODS value, visible ODP layers and EPUB spine order.");
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }

        static void WriteArchive(string path, params (string Name, string Value)[] entries)
        {
            using var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
            foreach (var (name, value) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(value);
            }
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };
    }
}
