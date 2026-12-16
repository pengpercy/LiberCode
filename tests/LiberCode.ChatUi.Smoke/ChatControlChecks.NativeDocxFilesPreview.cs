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

    private static void CreateDocxFixture(string target, int variant)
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
            ["word/document.xml"] = $"<w:document xmlns:w=\"{word}\" xmlns:r=\"{r}\"><w:body>" + Paragraph("ordinary body") +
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
            using var output = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
            output.Write(Encoding.UTF8.GetBytes(text));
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
