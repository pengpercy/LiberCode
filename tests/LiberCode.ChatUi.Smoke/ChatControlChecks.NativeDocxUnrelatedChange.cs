using System.ComponentModel;
using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen FilePreviewPanel.browser.test.tsx:699, 3d020560e22dcf9c.
    // Native Linux local watcher/presentation equivalent only; not a browser
    // URL-mint protocol or proof of an exact number of initial file reads.
    internal static void NativeDocxUnrelatedChange()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-docx-unrelated-change", name = "report.docx", draft = "Keep independent draft.";
        const string siblingName = "sibling.txt";
        var body = string.Join(" ", Enumerable.Range(1, 200).Select(i => $"Line {i:D3} exact local report text."));
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, name);
        var sibling = Path.Combine(checkout.FullName, siblingName);
        CreateDocxFixture(path, 0, body, CompressionLevel.NoCompression, 256 * 1024);
        File.WriteAllText(sibling, "original sibling\n");
        var expectedBytes = File.ReadAllBytes(path);
        var mtime = File.GetLastWriteTimeUtc(path);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var thread = store.CreateThread(project, "Fixture", "Owned DOCX preview", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "only local disposable fixture; no configured providers");
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 900, Height = 660, Content = panel, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var preview = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name);
            WaitFor(() => Row() is not null, "actual local Files row for ordinary bounded Word document");
            Click(window, Row()!);
            var watchField = typeof(MainWindowViewModel).GetField("_inspectorDocxWatch", hidden)!;
            WaitFor(() => Mounted() && watchField.GetValue(vm) is not null &&
                viewport.Viewport.Height > 100 && viewport.Extent.Height - viewport.Viewport.Height > 200,
                "actual owned Word preview and real scrollable native text with selected watcher mount");
            var watch = watchField.GetValue(vm)!;
            var watcher = (FileSystemWatcher)watch.GetType().GetField("Watcher", hidden)!.GetValue(watch)!;
            var versionField = watch.GetType().GetField("Version", hidden)!;
            var queuedField = watch.GetType().GetField("Queued", hidden)!;
            int Version() => (int)versionField.GetValue(watch)!;
            int Queued() => (int)queuedField.GetValue(watch)!;
            WaitFor(() => ReferenceEquals(watch, watchField.GetValue(vm)) && watcher.EnableRaisingEvents && Queued() == 0,
                "initial actual selected DOCX watcher settles; no pending observation");
            var point = Center(viewport, window);
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, viewport) || viewport.IsVisualAncestorOf(hit)),
                "real preview viewport owns the physical wheel point");
            window.MouseWheel(point, new Vector(0, -6), default);
            WaitFor(() => viewport.Offset.Y > 25, "physical wheel establishes a nonzero native document reading position");
            Pump(180);
            var position = viewport.Offset;
            var selection = vm.ActiveInspectorFile;
            var document = preview.Document;
            var modelDocument = vm.InspectorStyledDocument;
            var inlines = preview.Inlines;
            var runs = inlines!.OfType<Run>().ToArray();
            var version = Version();
            Require(ReferenceEquals(document, modelDocument) && runs.Length > 1 &&
                runs.Any(run => run.Text == body) && Queued() == 0 && BornUnchanged(),
                "the exact document model and real run objects are mounted, original source and draft unchanged");
            var siblingEvents = 0;
            var queuedDuringSiblingEvent = 0;
            var versionDuringSiblingEvent = 0;
            var publications = 0;
            // Observation only: subscribe to the very watcher already mounted
            // by production. Its original handlers remain installed, first.
            FileSystemEventHandler observed = (_, args) =>
            {
                if (!string.Equals(args.FullPath, sibling, StringComparison.Ordinal)) return;
                if (Queued() != 0) Interlocked.Increment(ref queuedDuringSiblingEvent);
                if (Version() != version) Interlocked.Increment(ref versionDuringSiblingEvent);
                Interlocked.Increment(ref siblingEvents);
            };
            PropertyChangedEventHandler published = (_, args) =>
            {
                if (args.PropertyName is nameof(MainWindowViewModel.InspectorStyledDocument) or
                    nameof(MainWindowViewModel.InspectorFileText) or nameof(MainWindowViewModel.InspectorFileLines) or
                    nameof(MainWindowViewModel.IsInspectorDocxPreviewStale))
                    Interlocked.Increment(ref publications);
            };
            watcher.Changed += observed;
            vm.PropertyChanged += published;
            try
            {
                File.WriteAllText(sibling, "a real unrelated sibling revision\n");
                WaitFor(() => Volatile.Read(ref siblingEvents) > 0,
                    "the actual currently selected production FileSystemWatcher independently delivers the real sibling mutation");
                Pump(850);
                Require(ReferenceEquals(watchField.GetValue(vm), watch) && watcher.EnableRaisingEvents &&
                    Volatile.Read(ref queuedDuringSiblingEvent) == 0 && Volatile.Read(ref versionDuringSiblingEvent) == 0 &&
                    Version() == version && Queued() == 0 && Volatile.Read(ref publications) == 0,
                    "actual unrelated notification does not schedule a selected DOCX observation or publish another preview");
                var afterRuns = preview.Inlines!.OfType<Run>().ToArray();
                Require(Mounted() && ReferenceEquals(vm.ActiveInspectorFile, selection) &&
                    ReferenceEquals(panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview"), preview) &&
                    ReferenceEquals(preview.Document, document) && ReferenceEquals(vm.InspectorStyledDocument, modelDocument) &&
                    ReferenceEquals(preview.Inlines, inlines) && afterRuns.Length == runs.Length &&
                    afterRuns.Zip(runs).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                    Math.Abs(viewport.Offset.Y - position.Y) < .5 && Math.Abs(viewport.Offset.X - position.X) < .5 &&
                    File.ReadAllText(sibling) == "a real unrelated sibling revision\n" && BornUnchanged(),
                    "same actual preview, model, all run objects, selected owner and physical reading position survive a delivered unrelated change");
                Console.WriteLine("native DOCX unrelated change accepted: actual sibling watcher notification, no selected revision observation/publication, identical mounted preview/model/runs and reading offset, original document and draft unchanged");
            }
            finally { watcher.Changed -= observed; vm.PropertyChanged -= published; }

            bool Mounted() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFilesTab && vm.IsFileViewerVisible &&
                title.IsEffectivelyVisible && title.Text == name && preview is { IsEffectivelyVisible: true, Document: not null } &&
                preview.Bounds.Height > 0 && preview.Inlines?.OfType<Run>().Any(run => run.Text == body) == true;
            bool BornUnchanged() => File.ReadAllBytes(path).AsSpan().SequenceEqual(expectedBytes) &&
                File.GetLastWriteTimeUtc(path) == mtime &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && !vm.IsInspectorTextEditing && !vm.CanEditInspectorText &&
                !vm.IsInspectorDocxPreviewStale && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
