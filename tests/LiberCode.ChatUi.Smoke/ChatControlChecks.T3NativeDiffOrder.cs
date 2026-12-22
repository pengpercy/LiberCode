using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeDiffOrder()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("diff-order-fixture", "Fixture", "Fixture review", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        workspace.SelectInspectorTabCommand.Execute("Diff");
        var apply = typeof(MainWindowViewModel).GetMethod("ApplyInspectorDiffRows", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Structured diff publication method not found.");

        var other = new GitFileDiffEntry("M", "CLAUDE.md", 1, 0, [new("1", "+", "# Claude")]);
        var deleted = new GitFileDiffEntry("D", "AGENTS.md", 0, 1, [new("1", "-", "# Agents")]);
        var added = new GitFileDiffEntry("A", "AGENTS.md", 1, 0, [new("1", "+", "CLAUDE.md")]);
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 700, Height = 810, Content = panel };
        window.Show();
        try
        {
            Publish(other, deleted, added);
            var original = workspace.InspectorDiffFiles.ToArray();
            Require(original.Select(row => (row.RelativePath, row.Status)).SequenceEqual(
                [("CLAUDE.md", "M"), ("AGENTS.md", "D"), ("AGENTS.md", "A")]),
                "native Diff keeps both same-path changes without replacing or merging the snapshot order");

            original[1].IsExpanded = true;
            original[2].IsExpanded = true;
            Pump(120);
            Require(ContainsText("# Agents") && ContainsText("CLAUDE.md") &&
                original[1].Lines.Single().IsRemoval && original[2].Lines.Single().IsAddition,
                "the actual native changed rows render the distinct removal and addition text as inert data");

            Publish(deleted, added, other);
            Require(workspace.InspectorDiffFiles.SequenceEqual([original[1], original[2], original[0]]) &&
                original[1].IsExpanded && original[2].IsExpanded &&
                ContainsText("# Agents") && ContainsText("CLAUDE.md"),
                "reordering a synthetic snapshot preserves each same-path row and its expansion");

            var first = new GitFileDiffEntry("M", "same.ts", 1, 0, [new("1", "+", "first occurrence")]);
            var second = new GitFileDiffEntry("M", "same.ts", 1, 0, [new("1", "+", "same repeated text")]);
            var third = new GitFileDiffEntry("M", "same.ts", 1, 0, [new("1", "+", "same repeated text")]);
            window.Activate();
            PublishRepeated(first, second, third);
            var occurrences = workspace.InspectorDiffFiles.ToArray();
            Require(occurrences.Length == 3 && occurrences.Distinct().Count() == 3 && occurrences[0].IsExpanded,
                "the real Changes view has distinct bodies for three same-path patch entries");
            Toggle(occurrences[1], true);
            Toggle(occurrences[2], true);
            Toggle(occurrences[1], false);
            Require(occurrences[0].IsExpanded && !occurrences[1].IsExpanded && occurrences[2].IsExpanded,
                "a physical disclosure click affects only the second exact occurrence");
            PublishRepeated(second, third, first);
            Require(workspace.InspectorDiffFiles.SequenceEqual([occurrences[1], occurrences[2], occurrences[0]]) &&
                occurrences[0].IsExpanded && !occurrences[1].IsExpanded && occurrences[2].IsExpanded,
                "native repeated diff disclosure red: original patch variants retain their exact native rows and disclosure after reorder");

            void PublishRepeated(params GitFileDiffEntry[] snapshot)
            {
                apply.Invoke(workspace, ["fixture-checkout", "repeat-ref", snapshot, null, null]);
                Pump(160);
            }

            void Toggle(DiffFileGroupViewModel row, bool expected)
            {
                var button = panel.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && ReferenceEquals(b.Command, workspace.ToggleDiffFileExpandedCommand) &&
                    ReferenceEquals(b.CommandParameter, row));
                button.BringIntoView();
                Pump(60);
                Require(window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "the native mounted disclosure has the exact event target");
                Click(window, button);
                WaitFor(() => row.IsExpanded == expected, "only that native row reflects the requested disclosure");
            }
        }
        finally { window.Close(); }

        bool ContainsText(string expected) => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Any(text => text.IsEffectivelyVisible && text.Text == expected);

        void Publish(params GitFileDiffEntry[] snapshot)
        {
            apply.Invoke(workspace, ["fixture-checkout", "HEAD", snapshot, null, null]);
            Pump(125);
        }
    }
}
