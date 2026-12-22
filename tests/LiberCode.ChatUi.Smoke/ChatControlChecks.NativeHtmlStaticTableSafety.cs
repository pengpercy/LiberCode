using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeHtmlStaticTableSafety()
    {
        // Frozen static table, ordered-list and resource markers from
        // AttachmentFilePreview.browser.test.tsx:390. The host is deliberately
        // a reserved invalid fixture domain; never activate a resource or link.
        const string table = "<table><tr><td>Research</td></tr></table>";
        const string list = "<ol start=\"5\" reversed=\"\" type=\"i\"><li value=\"4\">Step</li></ol>";
        const string source = """
            <script>alert(1)</script>
            <style>@import "https://fixture.invalid/style.css";</style>
            <iframe src="https://fixture.invalid"></iframe>
            <img src="https://fixture.invalid/tracker.png" onerror="alert(1)">
            <img src="data:image/svg+xml;base64,PHN2Zz4=
            ">
            <img src="data:image/png;base64,iVBORw0KGgo =">
            <img src="data:image/png;base64,iVBORw0KGgo=">
            <img src="data:image/png;base64,iVBORw0K
            Ggo=
            ">
            """ + "\n" + table + "\n" + list + "\n" + "<a href=\"https://fixture.invalid\">Results</a>";
        const string draft = "Separate unsent draft";
        const string control = "00-control.txt";
        const string report = "01-Research.html";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        File.WriteAllText(Path.Combine(checkout.FullName, control), "ordinary native local source\n");
        const string unsupported = "02-Unsupported.html";
        const string unsupportedSource = "<section><table><tr><td>Must remain source</td></tr></table></section>";
        File.WriteAllText(Path.Combine(checkout.FullName, unsupported), unsupportedSource);
        var path = Path.Combine(checkout.FullName, report);
        File.WriteAllText(path, source, new UTF8Encoding(false));
        var bytes = File.ReadAllBytes(path);
        var digest = SHA256.HashData(bytes);
        var mtime = File.GetLastWriteTimeUtc(path);

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-html-static-preview";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "HTML document", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var otherThread = store.CreateThread(project, "Fixture", "Other draft visit", Selection);
        store.WriteComposerDraft(otherThread.ThreadId, "Independent second draft");
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "fixture requires both application update paths disabled before constructing the workspace");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 900, Height = 850, Content = panel, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            bool SourceLine(string text) => panel.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                line.IsEffectivelyVisible && line.IsSourceLine && line.Bounds.Height > 0 && line.Text == text);
            bool HasRenderedTableCell() => panel.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.Bounds.Height > 0 && label.Text == "Research" &&
                label.GetVisualAncestors().OfType<Border>().Any(border =>
                    border.GetVisualAncestors().OfType<Grid>().Any() && border.Bounds.Height >= label.Bounds.Height));
            void Open(string name)
            {
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEnabled && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name);
                WaitFor(() => Row() is not null, "physical native Files mounts " + name);
                Click(window, Row()!);
                WaitFor(() => vm.IsFilesTab && vm.IsFileViewerVisible &&
                    vm.ActiveInspectorFile?.FullPath == Path.Combine(checkout.FullName, name) &&
                    title.IsEffectivelyVisible && title.Text == name,
                    "physical Files click opens exactly the authorized fixture file");
            }

            Open(control);
            WaitFor(() => SourceLine("ordinary native local source"), "ordinary native source is actually mounted");
            var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Command == vm.BackToInspectorFileTreeCommand);
            Require(back is { IsEffectivelyVisible: true, IsEnabled: true }, "actual return-to-Files action is visible");
            Click(window, back);
            WaitFor(() => vm.IsFilesTab && !vm.IsFileViewerVisible, "actual Files return restores file tree");
            Open(report);
            var selectableSource = typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden);
            Require(selectableSource is not null && selectableSource.PropertyType == typeof(string),
                "existing verified local source snapshot accessor is present");
            WaitFor(() => selectableSource!.GetValue(vm) is string exactSource && exactSource == source &&
                (SourceLine(table) && SourceLine(list) || HasRenderedTableCell()),
                "authorized exact local HTML bytes finish existing preview route and source or structured content is mounted");
            Require(!vm.IsInspectorTextEditing && store.ReadComposerDraft(thread.ThreadId) == draft &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0 && SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(digest) &&
                File.GetLastWriteTimeUtc(path) == mtime,
                "preview owns exact local snapshot and does not write file, send, enter editor or change draft");
            var preview = panel.FindControl<InspectorStaticHtml>("InspectorHtmlStaticPreview")!;
            WaitFor(() => preview is { IsEffectivelyVisible: true, Document: not null } && preview.Bounds.Height > 0,
                "dedicated inert native static document is mounted");
            var grid = preview.GetVisualDescendants().OfType<Grid>().Single(row => row.Classes.Contains("static-html-table"));
            var cell = grid.Children.OfType<Border>().Single(row => row.Classes.Contains("static-html-cell"));
            Require(cell.Child is TextBlock { Text: "Research" } research && research.IsEffectivelyVisible &&
                research.Bounds.Height > 0 && Grid.GetRow(cell) == 0 && Grid.GetColumn(cell) == 0,
                "visible owned native table has exactly one Research text cell");
            Require(preview.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == "iv. Step") &&
                preview.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Results") &&
                preview.GetVisualDescendants().OfType<Control>().All(control =>
                    control is InspectorStaticHtml or StackPanel or Grid or Border or TextBlock or ContentPresenter),
                "ordered-list numbering and anchor label are plain native text; no actionable/resource controls");
            Require(preview.GetVisualDescendants().OfType<TextBlock>().All(label =>
                label.Text?.Contains("https://", StringComparison.Ordinal) != true &&
                label.Text?.Contains("alert(", StringComparison.Ordinal) != true),
                "raw active/resource text is not rendered inside the dedicated structural preview");
            Require(SourceLine(table) && SourceLine(list) && selectableSource!.GetValue(vm) is string raw && raw == source,
                "the original literal source remains visible and unmodified beside the dedicated projection");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("missing native clipboard");
            clipboard.SetTextAsync("sentinel").GetAwaiter().GetResult();
            var copy = panel.FindControl<Button>("CopyInspectorContents")!;
            Require(copy.IsEffectivelyVisible && copy.IsEnabled, "actual whole-source copy remains available");
            Click(window, copy);
            WaitFor(() => !vm.CopyingInspectorContents &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == source,
                "physical whole-source copy preserves every original HTML byte as text");
            Click(window, back);
            WaitFor(() => !vm.IsFileViewerVisible && preview.Document is null,
                "returning to Files retires the structured projection");
            Open(unsupported);
            WaitFor(() => SourceLine(unsupportedSource) && selectableSource.GetValue(vm) is string fallback && fallback == unsupportedSource,
                "unsupported nested HTML stays ordinary exact source");
            Require(preview.Document is null && !preview.IsEffectivelyVisible &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0 &&
                SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(digest) && File.GetLastWriteTimeUtc(path) == mtime,
                "unsupported input and navigation cannot retain structured preview or modify source/draft");
            Click(window, back);
            WaitFor(() => !vm.IsFileViewerVisible, "return to tree before visit check");
            Open(report);
            WaitFor(() => preview.IsEffectivelyVisible && preview.Document is not null, "same file can obtain a fresh structured projection");
            var visit = typeof(MainWindowViewModel).GetProperty("ComposerDraftVisit", hidden)!;
            var beforeVisit = (long)visit.GetValue(vm)!;
            // Exercise the real workspace thread transition, not a private visit-field mutation.
            vm.ActiveThread = otherThread;
            WaitFor(() => (long)visit.GetValue(vm)! != beforeVisit && preview.Document is null,
                "a different actual composer draft visit retires the structured projection");
            Require(vm.ActiveThread?.ThreadId == otherThread.ThreadId &&
                store.ReadComposerDraft(thread.ThreadId) == draft &&
                store.ReadComposerDraft(otherThread.ThreadId) == "Independent second draft" &&
                store.ReadComposerQueue().Count == 0, "the visit transition preserves each unsent draft");
            Console.WriteLine("native HTML table safety accepted: actual passive Research cell and iv. Step, exact source copy, unsupported input remains source, visit retires projection");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
