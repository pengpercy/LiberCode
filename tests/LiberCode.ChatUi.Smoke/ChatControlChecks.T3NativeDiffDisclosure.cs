using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeDiffDisclosure()
    {
        var engine = new InMemoryOrchestrationEngine();
        var a = engine.CreateThread("diff-disclosure-fixture", "Fixture", "A", Selection);
        var b = engine.CreateThread(a.ProjectId, "Fixture", "B", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = a };
        workspace.SelectInspectorTabCommand.Execute("Diff");
        var publish = typeof(MainWindowViewModel).GetMethod("ApplyInspectorDiffRows", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Structured diff publication method not found.");

        var early = Entry("early/one.ts", "Fixture early content");
        var late = Entry("late/a.ts", "Fixture late content");
        var lateSibling = Entry("late/b.ts", "Fixture second late content");
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 720, Height = 520, Content = panel };
        window.Show();
        try
        {
            Apply("HEAD", late, early, lateSibling);
            Require(ContentVisible(late), "a first native file starts expanded");
            ClickFile(late);
            ClickFile(lateSibling);
            Require(!ContentVisible(late) && ContentVisible(lateSibling),
                "native file controls record a specific collapsed file and a separate expanded sibling");

            workspace.ActiveThread = b;
            Apply("HEAD", late);
            Require(ContentVisible(late), "another conversation does not inherit the first one's collapse");
            workspace.ActiveThread = a;
            Apply("other-ref", late);
            Require(ContentVisible(late), "another comparison does not inherit the collapse");
            Apply("HEAD", late, early, lateSibling);
            Require(!ContentVisible(late) && ContentVisible(lateSibling),
                "the original comparison restores the collapsed file on scope round trip");

            Apply("HEAD", early);
            panel = new RightPanelTabs { DataContext = workspace };
            window.Content = panel;
            Pump(100);
            Apply("HEAD", early, late, lateSibling);
            Require(!ContentVisible(late) && ContentVisible(lateSibling),
                "reopening with only early rows does not discard later path choices");

            Apply("HEAD");
            Apply("HEAD", late, early, lateSibling);
            Require(!ContentVisible(late) && ContentVisible(lateSibling),
                "an explicitly collapsed file stays closed even when it returns first");
        }
        finally { window.Close(); }

        bool ContentVisible(GitFileDiffEntry entry) => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Any(control => control.IsEffectivelyVisible && control.Text == entry.Lines.Single().Content);

        void ClickFile(GitFileDiffEntry entry)
        {
            var row = panel.GetVisualDescendants().OfType<StackPanel>().Single(control =>
                control.Name == "DiffChangeFileRow" && control.DataContext is DiffFileGroupViewModel current &&
                current.RelativePath == entry.RelativePath);
            var button = row.GetVisualDescendants().OfType<Button>().Single(control =>
                control.Content is TextBlock label && label.Text == entry.RelativePath);
            var pointer = Center(button, window);
            window.MouseMove(pointer);
            window.MouseDown(pointer, MouseButton.Left);
            window.MouseUp(pointer, MouseButton.Left);
            Pump(120);
        }

        void Apply(string reference, params GitFileDiffEntry[] entries)
        {
            publish.Invoke(workspace, ["fixture-checkout", reference, entries, null]);
            Pump(120);
        }

        static GitFileDiffEntry Entry(string path, string text) => new("A", path, 1, 0, [new("1", "+", text)]);
    }
}
