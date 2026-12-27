using System.Reflection;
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
    internal static void NativeDiffFrozenPureInsertion()
    {
        // The exact one-hunk frozen declaration is supplied directly to the
        // actual production multi-file parser. No Git heuristic may reposition
        // the insertion, and no filesystem or remote source is needed.
        const string patch = "diff --git a/example.ts b/example.ts\n" +
            "--- a/example.ts\n+++ b/example.ts\n@@ -1,5 +1,8 @@\n" +
            " function f() {\n   if (a) {\n     b();\n+    if (c) {\n+      d();\n+    }\n   }\n }";
        string[] exact = [" function f() {", "   if (a) {", "     b();", "+    if (c) {",
            "+      d();", "+    }", "   }", " }"];
        var entries = new List<GitFileDiffEntry>();
        var parser = typeof(GitWorkspaceService).GetMethod("ParseMultiFileUnifiedDiff", BindingFlags.Static | BindingFlags.NonPublic)!;
        parser.Invoke(null, [patch, entries]);
        Require(entries is [{ RelativePath: "example.ts", Status: "M", AddedLines: 3, RemovedLines: 0,
            IsBinary: false, OmitsDisplayedLines: false, ReviewHunks: [{ FirstRow: 0, RowCount: 8 }] }] &&
            entries[0].Lines.Select(line => line.Marker + line.Content).SequenceEqual(exact) &&
            entries[0].Lines.Select(line => line.LineNumber).SequenceEqual(["1", "2", "3", "4", "5", "6", "7", "8"]),
            "actual production parser retains exact frozen complete hunk text and positions");
        var entry = entries[0];
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("pure-insertion-fixture", "Fixture", "Exact frozen insertion", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        workspace.SelectInspectorTabCommand.Execute("Diff");
        workspace.IgnoreDiffWhitespace = false;
        var apply = typeof(MainWindowViewModel).GetMethod("ApplyInspectorDiffRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 780, Height = 760, Content = panel };
        window.Show(); window.Activate();
        try
        {
            apply.Invoke(workspace, ["fixture-checkout", "HEAD", entries.ToArray(), null, null]);
            Pump(100);
            var row = workspace.InspectorDiffFiles.Single();
            if (!row.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(row);
            var option = panel.GetVisualDescendants().OfType<ToggleButton>()
                .Single(button => button.Name == "IgnoreDiffWhitespaceToggle" && button.IsEffectivelyVisible);
            WaitFor(() => Mounted().Select(line => line.Marker + line.Source).SequenceEqual(exact),
                "actual mounted native Changes source initially matches frozen hunk");
            var before = Mounted();
            Require(Exact(before) && row.AddedLabel == "+3" && row.RemovedLabel == "-0" &&
                workspace.DiffTotalAddedLabel == "+3" && workspace.DiffTotalRemovedLabel == "-0" && !workspace.IgnoreDiffWhitespace,
                "ordinary visible raw rows and exact displayed totals before toggle");
            Click(window, option);
            WaitFor(() => workspace.IgnoreDiffWhitespace && Exact(Mounted()),
                "physical Ignore whitespace keeps exact frozen hunk content and placement");
            Require(Mounted().SequenceEqual(before, ReferenceEqualityComparer.Instance) &&
                row.DisplayLines.SequenceEqual(before, ReferenceEqualityComparer.Instance) &&
                row.AddedLabel == "+3" && row.RemovedLabel == "-0" &&
                workspace.DiffTotalAddedLabel == "+3" && workspace.DiffTotalRemovedLabel == "-0" &&
                entry.Lines.Select(line => line.Marker + line.Content).SequenceEqual(exact),
                "pure insertion unchanged at displayed original lines, reference identities, totals and raw patch");
            Click(window, option);
            WaitFor(() => !workspace.IgnoreDiffWhitespace && Exact(Mounted()),
                "physical toggle back leaves identical content");
            Require(Mounted().SequenceEqual(before, ReferenceEqualityComparer.Instance) &&
                ReferenceEquals(workspace.InspectorDiffFiles.Single(), row) &&
                workspace.ActiveThread?.ThreadId == thread.ThreadId &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "original parsed and mounted receipt remains exact without any send or external activation");
            Console.WriteLine("Native diff frozen pure insertion accepted: exact eight hunk rows and positions before, during and after physical whitespace toggle.");

            bool Exact(DiffLine[] lines) => lines.Select(line => line.Marker + line.Source).SequenceEqual(exact) &&
                lines.Select(line => line.Number).SequenceEqual(["1", "2", "3", "4", "5", "6", "7", "8"]) &&
                lines.Where(line => line.IsAddition).Select(line => line.Number).SequenceEqual(["4", "5", "6"]) &&
                lines.All(line => !line.IsRemoval);
            DiffLine[] Mounted() => panel.GetVisualDescendants().OfType<StackPanel>()
                .Single(control => control.Name == "DiffChangeFileRow" && ReferenceEquals(control.DataContext, row))
                .GetVisualDescendants().OfType<Grid>().Where(control => control.Name == "DiffChangeLineRow" && control.IsEffectivelyVisible)
                .Select(control => (DiffLine)control.DataContext!).ToArray();
        }
        finally { window.Close(); }
    }
}
