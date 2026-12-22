using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeHtmlStaticTable()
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
            Console.WriteLine("native HTML table preflight: actual local Files control and exact HTML bytes selected with untouched file and draft");
            if (!HasRenderedTableCell() && SourceLine(table) && SourceLine(list))
                Console.WriteLine("native HTML table old outcome: literal source shows table and list tags but not a mounted Research cell");
            Require(HasRenderedTableCell(),
                "native HTML table red: the selected document must expose Research as an inert native table cell");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
