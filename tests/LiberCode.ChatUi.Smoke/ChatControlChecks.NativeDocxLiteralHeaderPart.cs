using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDocxLiteralHeaderPart()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-docx-literal-header-part";
        const string draft = "Keep my draft.";
        const string word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string package = "http://schemas.openxmlformats.org/package/2006/relationships";
        var variants = new[] { "header 1.xml", "/word/header 1.xml", "%2E%2E/word/header 1.xml" };
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var names = variants.Select((_, i) => $"literal-header-{i}.docx").ToArray();
        var exact = new byte[names.Length][];
        for (var i = 0; i < variants.Length; i++)
        {
            var path = Path.Combine(checkout.FullName, names[i]);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Put("word/document.xml", $"""
                    <w:document xmlns:w="{word}" xmlns:r="{relationship}"><w:body>
                    <w:p><w:r><w:t>Body text</w:t></w:r></w:p>
                    <w:sectPr><w:headerReference w:type="default" r:id="hdr"/></w:sectPr>
                    </w:body></w:document>
                    """);
                Put("word/_rels/document.xml.rels", $"""
                    <Relationships xmlns="{package}"><Relationship Id="hdr" Type="{relationship}/header" Target="{variants[i]}"/></Relationships>
                    """);
                Put("word/header 1.xml", $"<w:hdr xmlns:w=\"{word}\"><w:p><w:r><w:t>Header text</w:t></w:r></w:p></w:hdr>");
                void Put(string name, string xml)
                {
                    using var member = archive.CreateEntry(name).Open();
                    member.Write(Encoding.UTF8.GetBytes(xml));
                }
            }
            using (var verify = ZipFile.OpenRead(path))
            {
                using var rel = verify.GetEntry("word/_rels/document.xml.rels")!.Open();
                using var member = verify.GetEntry("word/header 1.xml")!.Open();
                var target = XDocument.Load(rel).Root!.Elements().Single().Attribute("Target")?.Value;
                var header = XDocument.Load(member).Descendants(XName.Get("t", word)).Single().Value;
                Require(target == variants[i] && header == "Header text",
                    "real local archive independently contains the exact variant and literal spaced member");
            }
            exact[i] = File.ReadAllBytes(path);
        }

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Read literal Word header", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 880, Height = 690, DataContext = vm, Content = panel };
        window.Show();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var styled = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            for (var i = 0; i < names.Length; i++)
            {
                var file = names[i];
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode { IsDirectory: false } node && node.Name == file);
                Await(() => Row() is not null);
                Require(Row() is not null, "the actual Files panel mounts the exact fixture");
                Click(window, Row()!);
                Await(() => styled.Document is not null && styled.IsEffectivelyVisible && title.Text == file);
                Require(vm.ActiveInspectorFile?.FullPath == Path.Combine(checkout.FullName, file) &&
                    styled.IsEffectivelyVisible && styled.Inlines.OfType<Run>().Count(run => run.Text == "Body text") == 1,
                    "ordinary owned Word body text mounts from the exact archive");
                Console.WriteLine($"Native literal DOCX header preflight {i}: real local package with mounted body and independently read header part.");
                Require(styled.Inlines.OfType<Run>().Count(run => run.Text == "Header text") == 1,
                    "the literal package-owned Word header displays once alongside body text");
                Require(!vm.CanEditInspectorText && File.ReadAllBytes(Path.Combine(checkout.FullName, file)).SequenceEqual(exact[i]),
                    "native header preview never rewrites the selected file bytes");
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Command == vm.BackToInspectorFileTreeCommand);
                Click(window, back);
                Await(() => !vm.IsFileViewerVisible);
                Require(!vm.IsFileViewerVisible, "native Files back retires each exact preview owner");
            }
            Require(store.ReadComposerDraft(thread.ThreadId) == draft && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "preview does not change any draft or start a turn");
            Console.WriteLine("Native literal DOCX header accepted: all three frozen internal aliases render the single verified package header.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
        static void Await(Func<bool> condition)
        {
            for (var i = 0; i < 150 && !condition(); i++) Pump(20);
        }
    }
}
