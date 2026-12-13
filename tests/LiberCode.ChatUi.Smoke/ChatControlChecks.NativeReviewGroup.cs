using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeReviewGroup()
    {
        // Frozen diffFileOrder.test.ts:61. Only an already loaded in-memory snapshot.
        string[] paths = ["server/device/Host.ts", "web/settings.ts", "server/ws.ts",
            "server/device/Host.test.ts", "web/settings.test.ts"];
        var entries = paths.Select(path => new GitFileDiffEntry("M", path, 1, 0, [new("1", "+", "content " + path)])).ToArray();
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("review-group", "Fixture", "Review", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = thread };
        vm.SelectInspectorTabCommand.Execute("Diff");
        var apply = typeof(MainWindowViewModel).GetMethod("ApplyInspectorDiffRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 760, Height = 680, Content = panel };
        window.Show();
        try
        {
            Publish(entries);
            var source = vm.InspectorDiffFiles.ToArray();
            var rows = Visible();
            Require(rows.Length == 5 && rows.All(row => row.Bounds.Height > 0 && row.TranslatePoint(default, panel) is { Y: >= 0 }) &&
                rows.Select(row => row.DataContext).ToHashSet().SetEquals(source) &&
                source.Select(row => row.RelativePath).SequenceEqual(paths), "the actual Changes list presents all five loaded identities");
            var physical = rows.Select(row => ((DiffFileGroupViewModel)row.DataContext!).RelativePath).ToArray();
            Require(physical.SequenceEqual([paths[0], paths[3], paths[2], paths[1], paths[4]]),
                "Changes review order: " + string.Join(" | ", physical));

            var test = rows[1].GetVisualDescendants().OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand));
            Click(window, test);
            Require(source[3].IsExpanded && TestBody(), "the moved test header still expands its own content");
            var toggle = panel.FindControl<ToggleButton>("HideDiffTestFilesToggle")!;
            Click(window, toggle);
            Require(vm.HideDiffTestFiles && !TestBody() && Order(source[0], source[2], source[1]),
                "hiding test files retains review order for their source siblings");
            Click(window, toggle);
            Require(!vm.HideDiffTestFiles && TestBody() && Order(source[0], source[3], source[2], source[1], source[4]),
                "revealing tests restores both identities and expansion");

            Publish([entries[1], entries[0], entries[2], entries[3], entries[4]]);
            Require(Order(source[1], source[4], source[0], source[3], source[2]) && source[3].IsExpanded && TestBody() &&
                vm.ActiveInspectorFile is null && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "a different first-seen directory moves its entire group without replacing loaded rows or opening files");

            void Publish(GitFileDiffEntry[] snapshot)
            {
                apply.Invoke(vm, ["fixture-checkout", "HEAD", snapshot, null, null]);
                Pump(160);
            }

            StackPanel[] Visible() => panel.GetVisualDescendants().OfType<StackPanel>()
                .Where(item => item.Name == "DiffChangeFileRow" && item.IsEffectivelyVisible)
                .OrderBy(item => item.TranslatePoint(default, panel)!.Value.Y).ToArray();

            bool Order(params DiffFileGroupViewModel[] expected) =>
                Visible().Select(row => (DiffFileGroupViewModel)row.DataContext!).SequenceEqual(expected);

            bool TestBody() => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Text == "content " + paths[3]);
        }
        finally { window.Close(); }
    }
}
