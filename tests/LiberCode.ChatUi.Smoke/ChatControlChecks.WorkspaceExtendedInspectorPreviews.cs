using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeEpubChapterNavigation() => WorkspaceExtendedInspectorPreviews(epubOnly: true);

    private static void WorkspaceExtendedInspectorPreviews(bool epubOnly = false)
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
            var xlsx = Path.Combine(root, "workbook.xlsx");
            const string secondSheetRow = "Second XLSX sheet saved value\t17";
            WriteArchive(xlsx,
                ("[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                      <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                      <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                      <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                    </Types>
                    """),
                ("_rels/.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                    </Relationships>
                    """),
                ("xl/workbook.xml", """
                    <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                              xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                      <sheets><sheet name="Budget 2027" sheetId="2" r:id="rId2"/>
                              <sheet name="Not selected" sheetId="1" r:id="rId1"/></sheets>
                    </workbook>
                    """),
                ("xl/_rels/workbook.xml.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                      <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
                      <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                    </Relationships>
                    """),
                ("xl/styles.xml", """
                    <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                      <cellXfs count="2"><xf numFmtId="0"/><xf numFmtId="14" applyNumberFormat="1"/></cellXfs>
                    </styleSheet>
                    """),
                ("xl/worksheets/sheet1.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1">
                      <c r="A1" t="inlineStr"><is><t>Second XLSX sheet saved value</t></is></c><c r="B1"><v>17</v></c>
                    </row></sheetData></worksheet>
                    """),
                ("xl/worksheets/sheet2.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1">
                      <c r="A1" t="inlineStr"><is><t>Research &amp; design XLSX</t></is></c>
                      <c r="B1"><v>42</v></c><c r="C1"><f>1+1</f><v>99</v></c>
                    </row><row r="2">
                      <c r="A2" s="1"><v>46023</v></c><c r="B2"><v>46023</v></c>
                    </row></sheetData></worksheet>
                    """));
            var xlsxBytes = File.ReadAllBytes(xlsx);

            var csv = Path.Combine(root, "two.csv");
            File.WriteAllText(csv, "name,count\nAda,1\nGrace,2\n");
            var mixedTar = Path.Combine(root, "mixed.tar");
            var gzipTar = Path.Combine(root, "backup.gz");
            var gzipPlain = Path.Combine(root, "notes.gz");
            File.WriteAllBytes(mixedTar, LiberCode.TestFixtures.LocalTarFixture.Mixed());
            File.WriteAllBytes(gzipTar, LiberCode.TestFixtures.LocalTarFixture.GzipTar());
            File.WriteAllBytes(gzipPlain, LiberCode.TestFixtures.LocalTarFixture.GzipNonTar());
            store.WriteSetting("project.location:extended-preview", root);
            var thread = store.CreateThread("extended-preview", "Fixture", "Extended preview", Selection);
            vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var inspector = new RightPanelTabs();
            var rtfChip = Chip(rtf);
            var odsChip = Chip(ods);
            var xlsxChip = Chip(xlsx);
            var odtChip = Chip(odt);
            var odpChip = Chip(odp);
            var epubChip = Chip(epub);
            var csvChip = Chip(csv);
            var tarChip = Chip(mixedTar);
            var gzipTarChip = Chip(gzipTar);
            var gzipPlainChip = Chip(gzipPlain);
            var links = new StackPanel { Children = { rtfChip, odsChip, xlsxChip, odtChip, odpChip, epubChip, csvChip, tarChip, gzipTarChip, gzipPlainChip } };
            var host = new Grid { ColumnDefinitions = new("250,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 950, Height = 550, Content = host, DataContext = vm };
            window.Show();
            Pump(160);

            if (epubOnly)
            {
                var epubBytes = File.ReadAllBytes(epub);
                Click(window, (Button)epubChip.Content!);
                const string firstSpine = "The first spine entry";
                const string firstManifest = "The first manifest entry";
                bool Shows(string text) => vm.InspectorFileText.Contains(text, StringComparison.Ordinal);
                var epubLines = inspector.FindControl<ItemsControl>("FileLines")!;
                bool Seen(string text) => epubLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text?.EndsWith(text, StringComparison.Ordinal) == true);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == epub && Shows(firstSpine) && Shows(firstManifest) &&
                    Seen(firstSpine) && Seen(firstManifest),
                    "real EPUB defaults to the admitted complete plain text with both spine chapters");
                Require(vm.InspectorFileText.IndexOf(firstSpine, StringComparison.Ordinal) <
                    vm.InspectorFileText.IndexOf(firstManifest, StringComparison.Ordinal) &&
                    !Shows("Never-visible script body") && !vm.CanStartInspectorTextEdit,
                    "the old preview already resolves reversed spine safely, independently of manifest order");
                var chapters = inspector.FindControl<ComboBox>("InspectorEpubChapterChoice");
                Require(chapters is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "native EPUB chapter picker old red: the visible read-only preview needs independently selectable spine chapters");
                WaitFor(() => chapters!.Items.Cast<object>().Select(SheetLabel).Skip(1).SequenceEqual(["1. Two", "2. One"]),
                    "actual EPUB choices preserve explicit spine order, not archive or manifest order");
                PickPreviewChoice(chapters!, "1. Two");
                WaitFor(() => SheetLabel(chapters!.SelectedItem) == "1. Two" && Shows(firstSpine) && !Shows(firstManifest) && Seen(firstSpine) && !Seen(firstManifest),
                    "physical click on the first spine choice isolates the exact Two chapter");
                PickPreviewChoice(chapters!, "2. One");
                WaitFor(() => SheetLabel(chapters!.SelectedItem) == "2. One" && Shows(firstManifest) && !Shows(firstSpine) && Seen(firstManifest) && !Seen(firstSpine),
                    "physical click on the second spine choice isolates the exact One chapter");
                Require(!Shows("Never-visible script body") && !vm.CanStartInspectorTextEdit &&
                    vm.InspectorStyledDocument is null && File.ReadAllBytes(epub).SequenceEqual(epubBytes),
                    "chapter navigation uses the verified inert snapshot without editing the archive");
                Click(window, (Button)csvChip.Content!);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == csv && !chapters!.IsEffectivelyVisible &&
                    chapters.ItemCount == 0 && !Shows(firstManifest), "leaving EPUB clears the hidden chapter state");
                Click(window, (Button)epubChip.Content!);
                WaitFor(() => chapters!.IsEffectivelyVisible && Shows(firstSpine) && Shows(firstManifest) &&
                    SheetLabel(chapters.SelectedItem) is "All chapters" or "全部章节",
                    "reopening the saved local book starts at the all-chapters view, not the old selection");
                Console.WriteLine("Native EPUB chapters: physical reversed spine selection, inert read-only source, clear and reopen all.");
                return;
            }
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
            Click(window, (Button)xlsxChip.Content!);
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            var workbookRow = "Research & design XLSX\t42\t99";
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx &&
                fileLines.IsEffectivelyVisible &&
                fileLines.GetVisualDescendants().OfType<FindTextBlock>()
                    .Any(line => line.IsEffectivelyVisible && line.Text?.EndsWith(workbookRow, StringComparison.Ordinal) == true),
                "native XLSX worksheet red: the mounted read-only file preview renders the first declared sheet's saved values");
            Require(fileLines.GetVisualDescendants().OfType<FindTextBlock>()
                    .Any(line => line.IsEffectivelyVisible && line.Text?.EndsWith("Budget 2027", StringComparison.Ordinal) == true) &&
                !vm.InspectorFileText.Contains(secondSheetRow, StringComparison.Ordinal) &&
                !vm.InspectorFileText.Contains("1+1", StringComparison.Ordinal) &&
                !vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing &&
                File.ReadAllBytes(xlsx).SequenceEqual(xlsxBytes),
                "XLSX respects the workbook's first declared sheet, shows cached values only, and never edits the file");
            Require(fileLines.GetVisualDescendants().OfType<FindTextBlock>()
                    .Any(line => line.IsEffectivelyVisible && line.Text?.EndsWith("1/1/2026\t46023", StringComparison.Ordinal) == true),
                "native XLSX cached date red: built-in short-date serial 46023 displays January 1 beside the same ordinary number");

            var sheetPicker = inspector.FindControl<ComboBox>("InspectorXlsxSheetChoice");
            Require(sheetPicker is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "native XLSX worksheet switch red: a real mounted read-only workbook offers a worksheet chooser");
            var picker = sheetPicker!;
            WaitFor(() => picker.Items.Cast<object>().Select(SheetLabel).SequenceEqual(["Budget 2027", "Not selected"]) &&
                ShowsSelectedSheet("Budget 2027"),
                "the actual chooser initially shows the first named sheet and offers both options in exact workbook order");
            PickSheet("Not selected");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && ShowsSelectedSheet("Not selected") &&
                HasWorkbookLine("Not selected") && HasWorkbookLine(secondSheetRow) && !HasWorkbookLine(workbookRow),
                "physically selecting the second option replaces the first sheet with its own named saved values");
            Require(!vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing && File.ReadAllBytes(xlsx).SequenceEqual(xlsxBytes),
                "switching to the other worksheet stays read-only and preserves workbook bytes");
            PickSheet("Budget 2027");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && ShowsSelectedSheet("Budget 2027") &&
                HasWorkbookLine("Budget 2027") && HasWorkbookLine(workbookRow) && !HasWorkbookLine(secondSheetRow),
                "physically selecting the first option again restores its exact named saved values only");
            Require(!vm.InspectorFileText.Contains("1+1", StringComparison.Ordinal) && !vm.CanStartInspectorTextEdit &&
                File.ReadAllBytes(xlsx).SequenceEqual(xlsxBytes), "returning to the first worksheet uses cached 99 without evaluating its formula");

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
            Require(!picker.IsEffectivelyVisible && !picker.IsDropDownOpen && picker.ItemCount == 0 &&
                !vm.InspectorFileText.Contains(workbookRow, StringComparison.Ordinal) &&
                !vm.InspectorFileText.Contains(secondSheetRow, StringComparison.Ordinal) &&
                File.ReadAllBytes(xlsx).SequenceEqual(xlsxBytes),
                "leaving XLSX for real ODT clears the hidden worksheet choices and stale workbook contents without altering the file");

            bool HasWorkbookLine(string text) => fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                line.IsEffectivelyVisible && line.Text?.EndsWith(text, StringComparison.Ordinal) == true);
            bool ShowsSelectedSheet(string name) => !picker.IsDropDownOpen && SheetLabel(picker.SelectedItem) == name &&
                picker.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == name);
            static string? SheetLabel(object? item) => item as string ?? item?.GetType().GetProperty("Name")?.GetValue(item) as string;

            void PickSheet(string name) => PickPreviewChoice(picker, name);
            void PickPreviewChoice(ComboBox chooser, string name)
            {
                // Files shares this viewport across document previews. A mounted
                // selector can be clipped while the old document's offset settles.
                chooser.BringIntoView();
                var at = PhysicalHit(chooser, window!, "the actual document chooser owns the physical pointer hit");
                window!.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                ComboBoxItem? item = null;
                WaitFor(() => chooser.IsDropDownOpen && (item = window.OpenedPopups.Select(popup => popup.Child).OfType<Visual>()
                    .SelectMany(popupRoot => popupRoot.GetVisualDescendants()).Concat(chooser.GetVisualDescendants()).OfType<ComboBoxItem>()
                    .Distinct().SingleOrDefault(choice => choice.IsEffectivelyVisible && SheetLabel(choice.Content) == name)) is
                        { Bounds: { Width: > 0, Height: > 0 } }, "the exact worksheet choice mounts as a real native popup target");
                var itemHost = TopLevel.GetTopLevel(item!) ?? throw new InvalidOperationException("Worksheet choice has no popup host.");
                var click = PhysicalHit(item!, itemHost, "the actual popup pointer hits the requested worksheet row");
                itemHost.MouseMove(click); itemHost.MouseDown(click, MouseButton.Left); itemHost.MouseUp(click, MouseButton.Left);
            }

            static Point PhysicalHit(Control surface, TopLevel top, string reason)
            {
                Point? located = null;
                string? observed = null;
                try
                {
                    WaitFor(() =>
                    {
                        if (surface is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } })
                            return false;
                        double[] fractions = [.5, .85, .15];
                        var samples = new List<string>();
                        foreach (var y in fractions)
                            foreach (var x in fractions)
                            {
                                if (surface.TranslatePoint(new Point(surface.Bounds.Width * x, surface.Bounds.Height * y), top) is not { } point)
                                    continue;
                                var hit = top.InputHitTest(point) as Visual;
                                if (hit is not null && (ReferenceEquals(hit, surface) || surface.IsVisualAncestorOf(hit)))
                                {
                                    located = point;
                                    return true;
                                }
                                samples.Add(hit is Control control ? $"{control.GetType().Name}/{control.Name}" : hit?.GetType().Name ?? "none");
                            }
                        observed = string.Join(", ", samples);
                        return false;
                    }, reason);
                }
                catch (InvalidOperationException)
                {
                    Console.WriteLine($"Native worksheet pointer geometry: expected {surface.Name}, bounds {surface.Bounds}; " +
                        $"top client {top.ClientSize}, observed hits {observed ?? "unrealized"}.");
                    throw;
                }
                return located!.Value;
            }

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
            var filesBefore = Directory.GetFiles(root).Order(StringComparer.Ordinal).ToArray();
            var members = inspector.FindControl<ListBox>("InspectorArchiveMembers");
            var entryText = inspector.FindControl<SelectableTextBlock>("InspectorArchiveEntryText");
            var entryStatus = inspector.FindControl<TextBlock>("InspectorArchiveEntryStatus");
            OpenArchive(tarChip, ["before.txt", "large.txt", "empty.txt", "large-link.txt", "after.txt"]);
            SelectArchiveEntry(0);
            Require(entryText?.Text == "before", "the native inspector reads the first TAR member without extraction");
            SelectArchiveEntry(1);
            Require(string.IsNullOrEmpty(entryText?.Text) && entryStatus?.Text is ("Archive entry is too large to preview." or "归档条目过大，无法预览。"),
                "the oversized TAR member cannot render");
            SelectArchiveEntry(2);
            Require(string.IsNullOrEmpty(entryText?.Text) && entryStatus?.Text is ("Empty archive entry." or "空归档条目。"),
                "the empty TAR member is not mistaken for a missing payload");
            SelectArchiveEntry(3);
            Require(string.IsNullOrEmpty(entryText?.Text) && entryStatus?.Text is ("Archive entry is too large to preview." or "归档条目过大，无法预览。"),
                "the linked oversized TAR member has the same budget");
            SelectArchiveEntry(4);
            Require(entryText?.Text == "after", "later TAR entries still open after an oversized member");
            OpenArchive(gzipTarChip, ["notes.txt"]);
            Require(string.IsNullOrEmpty(entryText?.Text), "switching archive clears the previous member text");
            SelectArchiveEntry(0);
            Require(entryText?.Text == "hi\n", "a valid TAR header inside a plain .gz selects TAR member preview");
            OpenArchive(gzipPlainChip, ["notes"]);
            Require(string.IsNullOrEmpty(entryText?.Text) && Directory.GetFiles(root).Order(StringComparer.Ordinal).SequenceEqual(filesBefore),
                "gzip lookalike uses a plain member and no file is extracted");

            void OpenArchive(InlineFileChip chip, string[] expected)
            {
                Click(window!, (Button)chip.Content!);
                bool IsCurrentArchive() => vm.ActiveInspectorFile?.FullPath == chip.File?.FullPath &&
                    members is { IsEffectivelyVisible: true } && members.Items.Select(row =>
                        (string?)row?.GetType().GetProperty("Path")?.GetValue(row)).SequenceEqual(expected);
                for (var i = 0; i < 100 && !IsCurrentArchive(); i++) Pump(25);
                Require(IsCurrentArchive(), "the real Files inspector lists the bounded TAR/GZIP archive members");
            }

            void SelectArchiveEntry(int index) { members!.SelectedIndex = index; Pump(30); }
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
