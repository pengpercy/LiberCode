using System.Reflection;
using Avalonia.Controls;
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
        var window = new Window { Width = 700, Height = 520, Content = panel };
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
