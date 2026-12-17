using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDocxEmbeddedImages()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string name = "mixed-images.docx";
        const string control = "plain.txt";
        const string draft = "Unrelated draft";
        const string before = "Body before unsafe images";
        const string between = "Body before valid image";
        const string after = "Body after valid image";
        const string plain = "Ordinary sibling source";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, name);
        File.WriteAllText(Path.Combine(checkout.FullName, control), plain);
        CreatePackage(path);
        var original = File.ReadAllBytes(path);
        using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-docx-embedded-images";
        db.WriteSetting("providers.enableUpdateChecks", "false");
        db.WriteSetting("providers.configured", "[]");
        db.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = db.CreateThread(project, "Fixture", "Read-only embedded images", Selection);
        db.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(db) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 900, Height = 800, Content = panel, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            Open(name);
            var preview = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            bool BodyMounted() => preview is { IsEffectivelyVisible: true, Document: not null } &&
                preview.Inlines!.OfType<Run>().Select(run => run.Text).Where(text => text is before or between or after)
                    .SequenceEqual([before, between, after]);
            WaitFor(BodyMounted, "W1122 preflight: mixed-image package mounts all three body paragraphs in order.");
            Console.WriteLine("W1122 native preflight: mixed-image package mounts all three body paragraphs in order.");
            if (panel.FindControl<Control>("InspectorDocxEmbeddedImages") is null)
                Console.WriteLine("W1122 native old outcome: the mounted DOCX renders text only without an embedded-image host.");
            WaitFor(() => ImageRows().Any(image => image.Source is Bitmap && image.Bounds.Width > 0 && image.Bounds.Height > 0),
                "W1122 red: native Files must mount the valid embedded PNG after rejected DOCX drawings.");
            var images = ImageRows();
            Require(BodyMounted() && images.Length == 1 && images[0] is { Source: Bitmap bitmap, IsHitTestVisible: false } &&
                bitmap.PixelSize.Width == 2 && bitmap.PixelSize.Height == 3,
                "only the valid 2 by 3 PNG is actually mounted with all surrounding body text intact");
            var omitted = panel.FindControl<TextBlock>("InspectorDocxImageOmission");
            Require(omitted is { IsEffectivelyVisible: true, Bounds.Height: > 0 } && !string.IsNullOrWhiteSpace(omitted.Text),
                "the actual DOCX surface visibly explains omitted images");
            Require(!vm.CanStartInspectorTextEdit && File.ReadAllBytes(path).AsSpan().SequenceEqual(original),
                "the mounted mixed DOCX is read-only and leaves the package intact");

            // Read the package through the actual Core projection too. Reflection
            // keeps the same regression witness executable on the text-only predecessor.
            using (var package = File.OpenRead(path))
            {
                var document = DocxDocumentPreview.Read(package);
                var entries = ((System.Collections.IEnumerable)typeof(DocxDocumentPreview)
                    .GetProperty("EmbeddedPngs")!.GetValue(document)!).Cast<object>().ToArray();
                Require(entries.Length == 1 && entries[0].GetType().GetProperty("Width")!.GetValue(entries[0]) is 2 &&
                    entries[0].GetType().GetProperty("Height")!.GetValue(entries[0]) is 3 &&
                    typeof(DocxDocumentPreview).GetProperty("HasOmittedEmbeddedImages")!.GetValue(document) is true,
                    "only the valid PNG is admitted to the Core renderer payload; oversized and malformed headers are omitted");
            }

            var stale = panel.FindControl<TextBlock>("InspectorDocxStaleNotice")!;
            Require(!stale.IsEffectivelyVisible, "the verified initial package is not already marked stale");
            var retained = images[0].Source;
            File.WriteAllBytes(path, "Corrupt DOCX revision"u8.ToArray());
            WaitFor(() => stale.IsEffectivelyVisible, "a changed unreadable package marks the old image and text stale");
            Require(BodyMounted() && ReferenceEquals(images[0].Source, retained),
                "stale read keeps the originating mounted image and body");
            File.WriteAllBytes(path, original);
            WaitFor(() => !stale.IsEffectivelyVisible, "restoring exact package bytes clears the stale status");
            Require(BodyMounted() && ReferenceEquals(images[0].Source, retained),
                "restoring the identical package does not decode or remount the original PNG");

            var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand));
            Click(window, back);
            WaitFor(() => !vm.IsFileViewerVisible, "the actual Files back control leaves the DOCX owner");
            Open(control);
            WaitFor(() => panel.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                line.IsEffectivelyVisible && line.Text == plain), "the ordinary sibling mounts in the same Files surface");
            Require(ImageRows().Length == 0 && omitted is not { IsEffectivelyVisible: true } &&
                (!images[0].IsAttachedToVisualTree() || !images[0].IsEffectivelyVisible) && images[0].Source is null &&
                File.ReadAllBytes(path).AsSpan().SequenceEqual(original) &&
                db.ReadComposerDraft(thread.ThreadId) == draft && db.ReadComposerQueue().Count == 0 &&
                db.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the retired DOCX cannot display an image or status for the next owner, edit sources/drafts, or send");
            Console.WriteLine("W1122 native DOCX images: safe later PNG, malformed/oversize omission, surrounding body, owner retirement.");

            Image[] ImageRows() => panel.FindControl<Control>("InspectorDocxEmbeddedImages") is { IsEffectivelyVisible: true } host
                ? host.GetVisualDescendants().OfType<Image>().Where(image => image.IsEffectivelyVisible).ToArray()
                : [];
            void Open(string filename)
            {
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == filename);
                WaitFor(() => Row() is not null, "actual local Files mounts " + filename);
                Click(window, Row()!);
                WaitFor(() => vm.IsFilesTab && vm.IsFileViewerVisible &&
                    vm.ActiveInspectorFile?.FullPath == Path.Combine(checkout.FullName, filename),
                    "the physical row click selects only the exact expected file");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static void CreatePackage(string target)
        {
            const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            const string wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
            const string a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            const string pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
            const string opc = "http://schemas.openxmlformats.org/package/2006/relationships";
            const string types = "http://schemas.openxmlformats.org/package/2006/content-types";
            byte[] tiny = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAEUlEQVR4nGP4Lyn5HwQZMBgArpkNIQ0cE0AAAAAASUVORK5CYII=");
            var huge = (byte[])tiny.Clone();
            // Syntactically correct IHDR and CRC, over-budget dimensions, tiny payload. No bomb content.
            BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(16, 4), 12_000);
            BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(20, 4), 12_000);
            uint crc = uint.MaxValue;
            foreach (var value in huge.AsSpan(12, 17))
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(29, 4), ~crc);
            using var doc = ZipFile.Open(target, ZipArchiveMode.Create);
            PutText("[Content_Types].xml", $"<Types xmlns=\"{types}\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            PutText("_rels/.rels", $"<Relationships xmlns=\"{opc}\">" +
                $"<Relationship Id=\"root\" Type=\"{r}/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            PutText("word/_rels/document.xml.rels", $"<Relationships xmlns=\"{opc}\">" +
                string.Concat(new[] { "large", "broken", "valid" }.Select(id =>
                    $"<Relationship Id=\"{id}\" Type=\"{r}/image\" Target=\"media/{id}.png\"/>")) + "</Relationships>");
            PutText("word/document.xml", $"<w:document xmlns:w=\"{w}\" xmlns:r=\"{r}\" xmlns:wp=\"{wp}\" xmlns:a=\"{a}\" xmlns:pic=\"{pic}\">" +
                "<w:body>" + Para(before) + Drawing("large", 1) + Drawing("broken", 2) + Para(between) +
                Drawing("valid", 3) + Para(after) + "<w:sectPr/></w:body></w:document>");
            Put("word/media/large.png", huge);
            Put("word/media/broken.png", tiny.AsSpan(0, 15));
            Put("word/media/valid.png", tiny);
            static string Para(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";
            static string Drawing(string id, int index) => "<w:p><w:r><w:drawing><wp:inline>" +
                $"<wp:extent cx=\"9525\" cy=\"9525\"/><wp:docPr id=\"{index}\" name=\"{id}\" descr=\"{id}\"/>" +
                $"<a:graphic><a:graphicData uri=\"{pic}\"><pic:pic><pic:blipFill><a:blip r:embed=\"{id}\"/>" +
                "</pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";
            void PutText(string entry, string xml) => Put(entry, Encoding.UTF8.GetBytes(xml));
            void Put(string entry, ReadOnlySpan<byte> bytes)
            {
                using var stream = doc.CreateEntry(entry, CompressionLevel.NoCompression).Open();
                stream.Write(bytes);
            }
        }
    }
}
