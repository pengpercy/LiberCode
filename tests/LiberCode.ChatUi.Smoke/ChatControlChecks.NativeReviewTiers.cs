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
    internal static void NativeReviewTiers()
    {
        // Frozen diffFileOrder.test.ts:20. Use only the supplied display paths, not a checkout.
        string[] source = ["src/app.ts", "src/dist.ts", "src/testing.ts"];
        string[] tests = ["src/__tests__/app.ts", "src/app.spec.tsx", "src/app.test.ts", "test/app.ts", "tests/helpers/app.ts"];
        string[] generated = ["apps/web/package-lock.json", "dist/app.js", "packages/core/vendor/lib.js", "pnpm-lock.yaml",
            "public/app.min.js", "src/__snapshots__/app.ts", "src/api.generated.ts", "src/app.test.ts.snap"];
        string[] expected = [.. source, .. tests[..3], .. generated[5..], .. tests[3..], .. generated[..5]];
        var input = generated.Concat(tests).Concat(source).Reverse().Select(path =>
            new GitFileDiffEntry("M", path, 1, 0, [new("1", "+", "loaded " + path)])).ToArray();
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("review-tiers", "Fixture", "Review", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        vm.SelectInspectorTabCommand.Execute("Diff");
        var apply = typeof(MainWindowViewModel).GetMethod("ApplyInspectorDiffRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 760, Height = 1040, Content = panel };
        window.Show();
        try
        {
            Publish(input);
            var snapshot = vm.InspectorDiffFiles.ToArray();
            var before = Rows();
            Require(before.Length == 16 && before[0] == snapshot[0] && before[0].RelativePath == "src/testing.ts" &&
                before.ToHashSet().SetEquals(snapshot) && !Ordered(), "all original Changes rows are mounted in first-seen order");
            var toggle = panel.FindControl<ToggleButton>("SourceFirstDiffToggle");
            Require(toggle is { IsEffectivelyVisible: true, IsEnabled: true, IsChecked: false, Bounds.Height: > 0 },
                $"Changes source-first action missing; rows={before.Length}, first={before[0].RelativePath}.");
            Click(window, toggle!);
            Require(toggle!.IsChecked == true && Ordered() && snapshot.SequenceEqual(vm.InspectorDiffFiles),
                "the visible source, test and generated tiers match the 16 paths, keeping generated children inside src");
            var target = snapshot.Single(row => row.RelativePath == "src/app.test.ts");
            var button = Panels().Single(p => ReferenceEquals(p.DataContext, target)).GetVisualDescendants()
                .OfType<Button>().Single(b => ReferenceEquals(b.Command, vm.ToggleDiffFileExpandedCommand));
            Click(window, button);
            Require(target.IsExpanded && TestBody(), "the re-ordered header expands the test, not the adjacent source or snapshot");
            Click(window, toggle!);
            Require(Rows().SequenceEqual(before) && target.IsExpanded && TestBody(), "opting out restores the previous order and disclosure");
            Click(window, toggle!);
            Publish(input.Reverse().ToArray());
            Require(Ordered() && Rows().ToHashSet().SetEquals(snapshot) && target.IsExpanded && TestBody() &&
                vm.InspectorDiffFiles.SequenceEqual(snapshot.Reverse()), "refresh preserves source-first display and original row identities");

            var deleted = new GitFileDiffEntry("D", "AGENTS.md", 0, 1, [new("1", "-", "# Agents")]);
            var added = new GitFileDiffEntry("A", "AGENTS.md", 1, 0, [new("1", "+", "CLAUDE.md")]);
            Publish([input[0], deleted, added]);
            var raw = vm.InspectorDiffFiles;
            Require(Rows().SequenceEqual([raw[1], raw[2], raw[0]]) && vm.ActiveInspectorFile is null &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0, "equal paths retain each identity without opening files or editing a thread");
        }
        finally { window.Close(); }

        void Publish(GitFileDiffEntry[] entries)
        {
            apply.Invoke(vm, ["fixture-checkout", "HEAD", entries, null, null]);
            Pump(190);
        }
        IEnumerable<StackPanel> Panels() => panel.GetVisualDescendants().OfType<StackPanel>()
            .Where(p => p.Name == "DiffChangeFileRow" && p.IsEffectivelyVisible && p.Bounds.Height > 0)
            .OrderBy(p => p.TranslatePoint(default, panel)!.Value.Y);
        DiffFileGroupViewModel[] Rows() => Panels().Select(p => (DiffFileGroupViewModel)p.DataContext!).ToArray();
        bool Ordered() => Rows().Select(row => row.RelativePath).SequenceEqual(expected);
        bool TestBody() => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Any(label => label.IsEffectivelyVisible && label.Text == "loaded src/app.test.ts");
    }
}
