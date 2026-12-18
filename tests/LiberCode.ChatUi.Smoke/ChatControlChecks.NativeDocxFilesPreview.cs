using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDocxFilesPreview()
    {
        // Frozen ordinary parts, python-docx package, and default template
        // styles from AttachmentFilePreview.office.browser.test.tsx:176.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Keep this separate draft.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        const string control = "00-control.txt";
        File.WriteAllText(Path.Combine(checkout.FullName, control), "ordinary native local source\n");
        var names = new[] { "01-ordinary-parts.docx", "02-python-package.docx", "03-default-template.docx" };
        var originalHashes = new byte[names.Length][];
        var originalMtimes = new DateTime[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var file = Path.Combine(checkout.FullName, names[i]);
            CreateDocxFixture(file, i);
            using (var package = ZipFile.OpenRead(file))
            using (var part = package.GetEntry("word/document.xml")!.Open())
            {
                var xml = XDocument.Load(part);
                Require(xml.Descendants().Where(node => node.Name.LocalName == "t").Select(node => node.Value)
                        .Take(2).SequenceEqual(["ordinary body", "styled body"]),
                    "independent fixture read proves the real OPC archive has exact native body input");
            }
            originalHashes[i] = SHA256.HashData(File.ReadAllBytes(file));
            originalMtimes[i] = File.GetLastWriteTimeUtc(file);
        }

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-docx-preview";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Read-only DOCX Files", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 900, Height = 750, Content = panel, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var preview = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            var edit = panel.FindControl<Button>("EditInspectorText")!;
            Open(control);
            WaitFor(() => panel.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                line.IsEffectivelyVisible && line.Text == "ordinary native local source"),
                "real native Files opens the ordinary local source and visibly renders its text");
            Back();

            for (var i = 0; i < names.Length; i++)
            {
                var name = names[i];
                Open(name);
                WaitFor(() => preview is { IsEffectivelyVisible: true, Document: not null } ||
                    vm.InspectorFileLines.Any(line => !string.IsNullOrWhiteSpace(line.Text)),
                    "the exact selected document finishes the ordinary native Files preview route");
                Require(!vm.IsInspectorTextEditing && !vm.CanEditInspectorText && !edit.IsEffectivelyVisible &&
                    File.ReadAllBytes(Path.Combine(checkout.FullName, name)).AsSpan().StartsWith("PK"u8) &&
                    store.ReadComposerDraft(thread.ThreadId) == draft && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "the genuine selected Word package cannot open an editor or change the owning conversation/draft");
                if (i == 0)
                    Console.WriteLine("Native DOCX preflight: ordinary native Files source and exact read-only local Word package selected.");
                WaitFor(() => preview.IsEffectivelyVisible && preview.Bounds.Height > 0 &&
                    Runs().Any(run => run.Text == "ordinary body") &&
                    Runs().Any(run => run.Text == "styled body"),
                    i == 0 ? "W1066 red: mounted Files must render the selected Word package as native styled document text." :
                    "the actual native preview renders both known body paragraphs for " + name);
                var runs = Runs();
                Require(runs.Single(run => run.Text == "ordinary body").FontWeight != FontWeight.Bold &&
                    runs.Single(run => run.Text == "styled body").FontWeight == FontWeight.Bold,
                    "native rendered inline weights distinguish ordinary from styled Word paragraph text");
                if (i == 0)
                    foreach (var role in new[] { "header", "footer", "footnotes", "endnotes", "comments" })
                        Require(runs.Count(run => run.Text?.Contains(role + " retained", StringComparison.Ordinal) == true) == 1,
                            "exact referenced Word " + role + " is physically rendered once");
                if (i == 1)
                    Require(runs.All(run => run.Text?.Contains("fixture metadata", StringComparison.Ordinal) != true),
                        "normal package properties remain ancillary and do not become main document text");
                if (i == 2)
                    Require(runs.Single(run => run.Text == "styled cell").FontWeight == FontWeight.Bold,
                        "last default-template table style survives the bounded import and paints the actual bold cell");
                var file = Path.Combine(checkout.FullName, name);
                Require(SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(originalHashes[i]) &&
                    File.GetLastWriteTimeUtc(file) == originalMtimes[i] && !vm.IsInspectorTextEditing,
                    "preview does not rewrite exact physical bytes or modification time");
                Back();
            }

            Require(vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0,
                "three exact local ordinary document routes neither send nor touch the user draft");
            Console.WriteLine("Native DOCX Files preview: ordinary parts, python-style package, and default template render read-only.");

            Run[] Runs() => preview.Inlines.OfType<Run>().ToArray();
            void Back()
            {
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Command == vm.BackToInspectorFileTreeCommand);
                Click(window, back);
                WaitFor(() => !vm.IsFileViewerVisible, "the actual Files back button returns to the owned tree");
            }
            void Open(string name)
            {
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name);
                WaitFor(() => Row() is not null, "actual local Files mounts " + name);
                Click(window, Row()!);
                WaitFor(() => vm.IsFilesTab && vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == Path.Combine(checkout.FullName, name) &&
                    title.IsEffectivelyVisible && title.Text == name,
                    "physical Files click owns exactly the intended real bounded document path");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }

    internal static void NativeDocxExternalRevision(bool checkStale = false)
    {
        // Frozen FilePreviewPanel.browser.test.tsx:712, 277bbcc4daeb419e.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string name = "report.docx", siblingName = "00-sibling.txt", draft = "Unrelated composer draft";
        const string first = "Report revision A", second = "Report revision B", third = "Report revision C", fourth = "Report revision D";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, name);
        var sibling = Path.Combine(checkout.FullName, siblingName);
        var bytes2 = Path.Combine(fixture.Root.FullName, "revision-2.docx");
        var replacement = Path.Combine(checkout.FullName, "report.replacement.tmp");
        var bytes4 = Path.Combine(fixture.Root.FullName, "revision-4.docx");
        CreateDocxFixture(path, 0, first, CompressionLevel.NoCompression, 256 * 1024);
        CreateDocxFixture(bytes2, 0, second, CompressionLevel.NoCompression, 256 * 1024);
        CreateDocxFixture(replacement, 0, third, CompressionLevel.NoCompression, 256 * 1024);
        CreateDocxFixture(bytes4, 0, fourth, CompressionLevel.NoCompression, 256 * 1024);
        File.WriteAllText(sibling, "initial sibling\n");
        var revisions = new[] { path, bytes2, replacement, bytes4 }.Select(File.ReadAllBytes).ToArray();
        Require(revisions.All(bytes => bytes.Length == revisions[0].Length &&
            bytes.Length is > 64 * 1024 and < 16 * 1024 * 1024) &&
            Enumerable.Range(1, revisions.Length - 1).All(i => !revisions[i - 1].AsSpan().SequenceEqual(revisions[i])),
            "four distinct same-size ordinary Word packages above the search-reader limit");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-docx-external-revision";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Owned document revision", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 900, Height = 750, Content = panel, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var preview = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            Open(name);
            WaitFor(() => Mounted(first), "W1069 preflight: actual native DOCX Files renders the first ordinary revision.");
            var original = preview.Document;
            var originalRun = preview.Inlines!.OfType<Run>().Single(run => run.Text == first);
            File.WriteAllText(sibling, "unrelated file changed\n");
            Pump(850);
            Require(Mounted(first) && ReferenceEquals(preview.Document, original) &&
                preview.Inlines!.OfType<Run>().Any(run => ReferenceEquals(run, originalRun)),
                "an unrelated real sibling write does not remount a Word document");
            Console.WriteLine("Native document revision preflight: first owned DOCX renders, unrelated sibling write leaves it mounted.");
            if (checkStale)
            {
                bool NoticeVisible() => panel.FindControl<TextBlock>("InspectorDocxStaleNotice") is
                    { IsEffectivelyVisible: true, Bounds.Height: > 0 };
                Require(!NoticeVisible(), "W1118 preflight: a successfully mounted revision is not stale.");
                var corrupt = Path.Combine(checkout.FullName, "report.corrupt.tmp");
                var corruptBytes = "Not a readable Word package."u8.ToArray();
                File.WriteAllBytes(corrupt, corruptBytes);
                File.Move(corrupt, path, overwrite: true);
                WaitForRevision(NoticeVisible, "W1118 red: an unreadable replacement must mark the mounted last-good Word preview as stale.");
                Require(Mounted(first) && ReferenceEquals(preview.Document, original) &&
                    preview.Inlines!.OfType<Run>().Any(run => ReferenceEquals(run, originalRun)) &&
                    File.ReadAllBytes(path).AsSpan().SequenceEqual(corruptBytes),
                    "the stale notice keeps the actual last-good document and leaves the corrupt source alone");

                OverwriteExisting(revisions[0]);
                WaitForRevision(() => !NoticeVisible(), "restoring identical valid bytes clears the stale notice without a remount");
                Require(Mounted(first) && ReferenceEquals(preview.Document, original) &&
                    preview.Inlines!.OfType<Run>().Any(run => ReferenceEquals(run, originalRun)),
                    "unchanged restored bytes retain the same mounted document and inlines");

                OverwriteExisting(corruptBytes);
                WaitForRevision(NoticeVisible, "an in-place corrupt write also marks the displayed document stale");
                File.Move(replacement, path, overwrite: true);
                WaitForRevision(() => Mounted(third) && !NoticeVisible(),
                    "a different valid replacement refreshes the same preview and clears the stale notice");
                Require(!Mounted(first) && ReferenceEquals(panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview"), preview) &&
                    !vm.IsInspectorTextEditing && !vm.CanEditInspectorText &&
                    File.ReadAllBytes(path).AsSpan().SequenceEqual(revisions[2]) &&
                    store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0,
                    "recovering the last-good preview does not navigate, write bytes, edit a draft, or queue a turn");
                OverwriteExisting(corruptBytes);
                WaitForRevision(NoticeVisible, "mount a known stale preview before leaving its owner");
                Back();
                Open(siblingName);
                WaitForRevision(() => !NoticeVisible(), "a retired stale DOCX cannot mark another file stale");
                Console.WriteLine("W1118 native DOCX stale preview: exact old render, same and changed recovery, retired selection clear.");
                return;
            }
            OverwriteExisting(revisions[1]);
            WaitForRevision(() => Mounted(second), "W1069 red: the same open native DOCX must render the newly written revision without another click or reload.");
            Require(!Mounted(first) && !ReferenceEquals(preview.Document, original) &&
                ReferenceEquals(panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview"), preview) &&
                vm.ActiveInspectorFile?.FullPath == path && title.Text == name && !vm.IsInspectorTextEditing && !vm.CanEditInspectorText &&
                File.ReadAllBytes(path).AsSpan().SequenceEqual(revisions[1]),
                "the refreshed preview keeps the same path and view, and writes no bytes");
            var overwrittenRevision = preview.Document;
            File.Move(replacement, path, overwrite: true);
            WaitForRevision(() => Mounted(third), "W1069 atomic red: a same-directory atomic DOCX replacement must refresh the mounted preview without another click or reload.");
            Require(!Mounted(second) && !ReferenceEquals(preview.Document, overwrittenRevision) &&
                ReferenceEquals(panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview"), preview) &&
                vm.ActiveInspectorFile?.FullPath == path && title.Text == name && !vm.IsInspectorTextEditing && !vm.CanEditInspectorText &&
                !File.Exists(replacement) && File.ReadAllBytes(path).AsSpan().SequenceEqual(revisions[2]),
                "the atomic replacement refresh retains the view and literal path without modifying the replacement");
            var visibleRevision = preview.Document;
            var fileReference = vm.ActiveInspectorFile;
            Back();
            OverwriteExisting(revisions[3]);
            Pump(2300);
            Require(!preview.IsEffectivelyVisible && ReferenceEquals(preview.Document, visibleRevision),
                "a hidden Files tree does not publish updated document text");
            Open(name);
            Require(ReferenceEquals(vm.ActiveInspectorFile, fileReference),
                "the actual click reopened the same file reference without a fresh selection fallback");
            WaitForRevision(() => Mounted(fourth), "the same file row reopens on the newest securely re-observed revision");
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(revisions[3]), "resumed read-only preview does not mutate the document");
            Back();
            Open(siblingName);
            WaitFor(() => panel.GetVisualDescendants().OfType<FindTextBlock>().Any(line => line.IsEffectivelyVisible &&
                line.Text == "unrelated file changed"), "real sibling source visibly renders");
            OverwriteExisting(revisions[0]);
            Pump(2300);
            Require(vm.ActiveInspectorFile?.FullPath == sibling && title.Text == siblingName && !preview.IsEffectivelyVisible &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0,
                "later document writes cannot reactivate a retired source or mutate the current conversation");
            Console.WriteLine("Native DOCX revision: mounted large in-place and atomic replacement refreshes, unrelated and hidden files stay inert, reopen catches up.");

            static void WaitForRevision(Func<bool> ready, string message)
            {
                for (var i = 0; i < 300 && !ready(); i++) Pump(20);
                Require(ready(), message);
            }
            bool Mounted(string text) => preview is { IsEffectivelyVisible: true, Document: not null } &&
                preview.Bounds.Height > 0 && preview.Inlines!.OfType<Run>().Any(run => run.Text == text) &&
                vm.ActiveInspectorFile?.FullPath == path;
            void OverwriteExisting(byte[] newBytes)
            {
                using var target = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                target.Write(newBytes);
                target.SetLength(newBytes.Length);
                target.Flush(flushToDisk: true);
            }
            void Back()
            {
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Command == vm.BackToInspectorFileTreeCommand);
                Click(window, back);
                WaitFor(() => !vm.IsFileViewerVisible, "the actual native Files back button leaves Word preview");
            }
            void Open(string filename)
            {
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == filename);
                WaitFor(() => Row() is not null, "actual local Files mounts " + filename);
                Click(window, Row()!);
                WaitFor(() => vm.IsFilesTab && vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == Path.Combine(checkout.FullName, filename) &&
                    title.IsEffectivelyVisible && title.Text == filename, "physical click selects only the exact expected file");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }

    private static void CreateDocxFixture(string target, int variant, string openingParagraph = "ordinary body",
        CompressionLevel compression = CompressionLevel.Optimal, int fixturePadding = 0)
    {
        const string word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string opc = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string types = "http://schemas.openxmlformats.org/package/2006/content-types";
        const string mime = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
        var ordinary = variant == 0;
        var python = variant == 1;
        var template = variant == 2;
        string[] optional = ordinary ? new[] { "header", "footer", "footnotes", "endnotes", "comments" } : [];
        var parts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["[Content_Types].xml"] = $"<Types xmlns=\"{types}\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"jpeg\" ContentType=\"image/jpeg\"/>" +
                $"<Override PartName=\"/word/document.xml\" ContentType=\"{mime}document.main+xml\"/>" +
                string.Concat(optional.Append("styles").Select(kind => $"<Override PartName=\"/word/{kind}.xml\" ContentType=\"{mime}{kind}+xml\"/>")) +
                "</Types>",
            ["_rels/.rels"] = $"<Relationships xmlns=\"{opc}\">" + Rel("doc", r + "/officeDocument", "word/document.xml") +
                (python ? Rel("properties", r + "/extended-properties", "docProps/app.xml") +
                    Rel("core", opc + "/metadata/core-properties", "docProps/core.xml") +
                    Rel("thumb", opc + "/metadata/thumbnail", "docProps/thumbnail.jpeg") : "") + "</Relationships>",
            ["word/_rels/document.xml.rels"] = $"<Relationships xmlns=\"{opc}\">" + Rel("styles", r + "/styles", "styles.xml") +
                string.Concat(optional.Select(role => Rel(role, r + "/" + role, role + ".xml"))) + "</Relationships>",
            ["word/document.xml"] = $"<w:document xmlns:w=\"{word}\" xmlns:r=\"{r}\"><w:body>" + Paragraph(openingParagraph) +
                "<w:p><w:pPr><w:pStyle w:val=\"s19\"/></w:pPr><w:r><w:t>styled body</w:t></w:r>" +
                (ordinary ? "<w:r><w:footnoteReference w:id=\"1\"/><w:footnoteReference w:id=\"1\"/><w:endnoteReference w:id=\"1\"/><w:commentReference w:id=\"1\"/></w:r>" : "") + "</w:p>" +
                (template ? "<w:tbl><w:tblPr><w:tblStyle w:val=\"Table99\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/></w:tblGrid><w:tr><w:tc>" +
                    Paragraph("styled cell") + "</w:tc></w:tr></w:tbl>" : "") +
                "<w:sectPr>" + (ordinary ? "<w:headerReference w:type=\"default\" r:id=\"header\"/><w:footerReference w:type=\"default\" r:id=\"footer\"/>" : "") +
                "</w:sectPr></w:body></w:document>",
            ["word/styles.xml"] = $"<w:styles xmlns:w=\"{word}\"><w:docDefaults/>" +
                (template ? "<w:latentStyles>" + string.Concat(Enumerable.Range(0, 276).Select(i =>
                    $"<w:lsdException w:name=\"Latent {i}\" w:semiHidden=\"0\"/>")) + "</w:latentStyles>" : "") +
                "<w:style w:styleId=\"Normal\" w:type=\"paragraph\"/>" +
                "<w:style w:styleId=\"s19\" w:type=\"paragraph\"><w:basedOn w:val=\"Normal\"/><w:rPr><w:b/><w:color w:val=\"123456\"/></w:rPr></w:style>" +
                (template ? string.Concat(Enumerable.Range(0, 61).Select(i =>
                    $"<w:style w:styleId=\"Paragraph{i}\" w:type=\"paragraph\"><w:basedOn w:val=\"Normal\"/><w:rPr><w:color w:val=\"123456\"/></w:rPr></w:style>")) : "") +
                (template ? string.Concat(Enumerable.Range(0, 100).Select(i =>
                    $"<w:style w:styleId=\"Table{i}\" w:type=\"table\"><w:rPr><w:b/></w:rPr><w:tblStylePr w:type=\"wholeTable\"><w:rPr><w:b/></w:rPr></w:tblStylePr></w:style>")) : "") +
                "</w:styles>"
        };

        if (ordinary)
        {
            Add("header", "hdr", null);
            Add("footer", "ftr", null);
            Add("footnotes", "footnotes", "footnote");
            Add("endnotes", "endnotes", "endnote");
            Add("comments", "comments", "comment");
        }
        if (python)
        {
            parts["docProps/app.xml"] = "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>fixture metadata</Application></Properties>";
            parts["docProps/core.xml"] = "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\"/>";
        }
        using var zip = ZipFile.Open(target, ZipArchiveMode.Create);
        foreach (var (name, text) in parts)
        {
            using var output = zip.CreateEntry(name, compression).Open();
            output.Write(Encoding.UTF8.GetBytes(name == "word/styles.xml" && fixturePadding > 0
                ? "<!--" + new string('x', fixturePadding) + "-->" + text
                : text));
        }
        if (python)
        {
            using var thumbnail = zip.CreateEntry("docProps/thumbnail.jpeg", CompressionLevel.NoCompression).Open();
            thumbnail.Write(new byte[] { 0xff, 0xd8, 0xff, 0xe0, 0, 0x10, 0x4a, 0x46, 0x49, 0x46 });
        }

        void Add(string kind, string root, string? child) =>
            parts["word/" + kind + ".xml"] = $"<w:{root} xmlns:w=\"{word}\">" +
                (child is null ? "" : $"<w:{child} w:id=\"1\">") + Paragraph(kind + " retained") +
                (child is null ? "" : $"</w:{child}>") + $"</w:{root}>";
        static string Rel(string id, string type, string path) =>
            $"<Relationship Id=\"{id}\" Type=\"{type}\" Target=\"{path}\"/>";
        static string Paragraph(string text) => "<w:p><w:r><w:t>" + text + "</w:t></w:r></w:p>";
    }
}
