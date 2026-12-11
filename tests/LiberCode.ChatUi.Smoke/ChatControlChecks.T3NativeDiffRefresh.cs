using System.Collections.Specialized;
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
    internal static void T3NativeDiffRefresh()
    {
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("diff-refresh-fixture", "Fixture", "A", Selection);
        var second = engine.CreateThread(first.ProjectId, "Fixture", "B", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        workspace.SelectInspectorTabCommand.Execute("Diff");
        var apply = typeof(MainWindowViewModel).GetMethod("ApplyInspectorDiffRows", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Structured diff publication method not found.");

        const string readmePath = "README.md";
        const string nestedPath = "src/lib/a.ts";
        const string otherPath = "src/b.ts";
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 680, Height = 450, Content = panel };
        window.Show();
        try
        {
            Publish(File(readmePath, "first version"));
            var readme = Row(readmePath);
            Require(readme.IsExpanded, "an initial native Diff still opens the first accordion");
            readme.IsExpanded = false;
            var changes = new List<NotifyCollectionChangedAction>();
            workspace.InspectorDiffFiles.CollectionChanged += (_, e) => changes.Add(e.Action);

            Publish(File(readmePath, "first version"), File(nestedPath, "new nested file"));
            Require(changes.SequenceEqual([NotifyCollectionChangedAction.Add]) &&
                ReferenceEquals(readme, Row(readmePath)) && !readme.IsExpanded,
                "adding a nested diff only adds its flat native accordion without remounting or reopening README");
            Require(panel.GetVisualDescendants().OfType<StackPanel>()
                .Any(control => control.DataContext == Row(nestedPath) && control.Name == "DiffChangeFileRow"),
                "the structured snapshot feeds the actual native Diff inspector");

            var nested = Row(nestedPath);
            nested.IsExpanded = true;
            changes.Clear();
            Publish(File(nestedPath, "new nested file"), File(readmePath, "edited version"), File(otherPath, "other file"));
            Require(workspace.InspectorDiffFiles.Select(row => row.RelativePath).SequenceEqual([nestedPath, readmePath, otherPath]) &&
                ReferenceEquals(nested, Row(nestedPath)) && nested.IsExpanded && !Row(readmePath).IsExpanded &&
                Row(readmePath).Lines.Single().Source == "edited version" && !changes.Contains(NotifyCollectionChangedAction.Reset),
                "updates keep order and expansion while exposing a changed row's new content");

            workspace.ActiveThread = second;
            Publish(File(nestedPath, "new nested file"));
            Require(!ReferenceEquals(nested, Row(nestedPath)) && Row(nestedPath).IsExpanded,
                "the same path in a different conversation starts a separate accordion");
        }
        finally { window.Close(); }

        DiffFileGroupViewModel Row(string path) => workspace.InspectorDiffFiles.Single(row => row.RelativePath == path);
        void Publish(params GitFileDiffEntry[] entries)
        {
            apply.Invoke(workspace, ["fixture-checkout", "HEAD", entries, null, null]);
            Pump(100);
        }
        static GitFileDiffEntry File(string path, string content) => new("A", path, 1, 0, [new("1", "+", content)]);
    }
}
