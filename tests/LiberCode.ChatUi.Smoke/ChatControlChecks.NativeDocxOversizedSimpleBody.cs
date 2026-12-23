using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDocxOversizedSimpleBody()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-docx-oversized-simple-body";
        const string name = "huge.docx";
        const string peer = "ordinary.txt";
        const string first = "Displayed prefix sentinel";
        const string last = "Omitted tail sentinel";
        const string draft = "Keep my independent draft.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, name);
        var peerPath = Path.Combine(checkout.FullName, peer);
        var head = "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>";
        const string tail = "<w:sectPr><w:pgSz w:w=\"16838\" w:h=\"11906\" w:orient=\"landscape\"/><w:pgMar w:top=\"1440\" w:left=\"1440\" w:bottom=\"1440\" w:right=\"1440\"/></w:sectPr></w:body></w:document>";
        static string Paragraph(string text) => "<w:p><w:r><w:t>" + text + "</w:t></w:r></w:p>";
        using (var destination = File.Create(path))
        using (var zip = new ZipArchive(destination, ZipArchiveMode.Create))
        using (var member = zip.CreateEntry("word/document.xml", CompressionLevel.Optimal).Open())
        {
            member.Write(Encoding.ASCII.GetBytes(head + Paragraph(first)));
            var row = Encoding.ASCII.GetBytes(Paragraph("x"));
            for (var i = 0; i < 199_998; i++) member.Write(row);
            member.Write(Encoding.ASCII.GetBytes(Paragraph(last) + tail));
        }
        File.WriteAllText(peerPath, "Ordinary peer file text.");
        var original = File.ReadAllBytes(path);
        var peerBytes = File.ReadAllBytes(peerPath);
        var archive = LocalArchivePreview.Open("document.zip", original);
        var entry = archive.Entries.Single();
        Require(entry.Path == "word/document.xml" && entry.Size ==
            head.Length + Paragraph(first).Length + 199_998 * Paragraph("x").Length + Paragraph(last).Length + tail.Length &&
            entry.Size > 2 * 1024 * 1024 && entry.Size <= 7 * 1024 * 1024 &&
            archive.ReadEntry(entry.Path, out var verified) == LocalArchiveEntryResult.Available &&
            verified.Span.StartsWith(Encoding.ASCII.GetBytes(head + Paragraph(first))) &&
            verified.Span.EndsWith(Encoding.ASCII.GetBytes(Paragraph(last) + tail)),
            "verified exact synthetic archive has 200,000 explicit paragraphs and immutable oversized source");

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Oversized Word body", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "local inert fixture disables app updates");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 950, Height = 700, Content = panel, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var styled = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            Open(peer);
            WaitFor(() => vm.InspectorFileText.Contains("Ordinary peer file text.", StringComparison.Ordinal),
                "ordinary file is a real positive preview");
            Return();
            Open(name);
            WaitFor(() => styled.IsEffectivelyVisible && styled.Document is not null &&
                styled.Inlines.OfType<Run>().Any(run => run.Text == first),
                "native Files mounts actual oversized Word complete prefix rather than an unavailable message");
            var rendered = string.Concat(styled.Inlines.Select(inline =>
                inline is LineBreak ? "\n" : inline is Run run ? run.Text : ""));
            var localText = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.UiText")!
                .GetMethod("T", BindingFlags.Static | BindingFlags.Public)!;
            var notice = (string)localText.Invoke(null, ["内容过长，预览已截断。"])!;
            Require(rendered.StartsWith(first, StringComparison.Ordinal) &&
                rendered.Split('\n').Count(line => line == "x") == 998 &&
                rendered.EndsWith(notice, StringComparison.Ordinal) &&
                rendered.IndexOf(notice, StringComparison.Ordinal) == rendered.LastIndexOf(notice, StringComparison.Ordinal) &&
                !rendered.Contains(last, StringComparison.Ordinal) && rendered.Length <= 128 * 1024 &&
                !vm.CanEditInspectorText && !vm.IsInspectorTextEditing,
                "actual bounded native Word preview has the exact prefix and one localized truncation notice, no omitted tail or editing");
            Require(Immutable(), "actual oversized Word preview leaves original file, peer, draft and history unchanged");
            Return();
            Open(peer);
            WaitFor(() => vm.InspectorFileText.Contains("Ordinary peer file text.", StringComparison.Ordinal) &&
                !styled.IsEffectivelyVisible && styled.Document is null,
                "switching to the ordinary peer removes the previous Word document and truncation notice");
            Require(Immutable(), "switching previews never writes the original source or independent draft");
            Console.WriteLine("native oversized DOCX accepted: actual bounded complete prefix and localized truncation notice, tail omitted, peer clears previous projection, immutable source and draft");

            bool Immutable() => File.ReadAllBytes(path).SequenceEqual(original) && File.ReadAllBytes(peerPath).SequenceEqual(peerBytes) &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.GetThread(thread.ThreadId)!.Turns.Count == 0;

            void Open(string file)
            {
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.IsEffectivelyVisible &&
                    button.Classes.Contains("file-tree-row") && button.CommandParameter is FileTreeNode { IsDirectory: false } node &&
                    node.Name == file);
                WaitFor(() => Row() is not null, "mount exactly the requested Files row");
                Click(window, Row()!);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == Path.Combine(checkout.FullName, file) &&
                    vm.IsFileViewerVisible && title.Text == file, "physical click selects exactly the authorized file");
            }

            void Return()
            {
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Command == vm.BackToInspectorFileTreeCommand);
                Click(window, back);
                WaitFor(() => vm.IsFilesTab && !vm.IsFileViewerVisible, "physical back returns to the Files tree");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
