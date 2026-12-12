using Avalonia.Automation;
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

            var pending = new GitFileDiffEntry("M", "pending/first.txt", 1, 1, []);
            var ready = pending with { Lines = [new("1", "+", "Late fixture content")] };
            Apply("pending-ref", early, pending);
            var pendingRow = Row(pending);
            var toggle = pendingRow.GetVisualDescendants().OfType<Button>().Single(control =>
                control.Command == workspace.ToggleDiffFileExpandedCommand);
            Require(AutomationProperties.GetName(toggle) is "展开 pending/first.txt" or "Expand pending/first.txt",
                "Collapsed pending diff has its own Expand action for assistive tools.");
            Require(!PendingVisible(), "the collapsed diff does not show an empty loading body");
            Click(window, toggle);
            Require(AutomationProperties.GetName(toggle) is "收起 pending/first.txt" or "Collapse pending/first.txt",
                "one click changes the accessible action to Collapse");
            Require(PendingVisible(), "one click exposes a waiting indicator while text is unavailable");
            Apply("pending-ref", early, ready);
            Require(!PendingVisible() && ContentVisible(ready), "late text replaces waiting without another click");
            var loadedToggle = Row(ready).GetVisualDescendants().OfType<Button>().Single(control =>
                control.Command == workspace.ToggleDiffFileExpandedCommand);
            Require(AutomationProperties.GetName(loadedToggle) is "收起 pending/first.txt" or "Collapse pending/first.txt",
                "the updated row preserves the user's expanded state");
            Click(window, loadedToggle);
            Require(!ContentVisible(ready), "the same toggle can collapse the loaded text");
        }
        finally { window.Close(); }

        bool ContentVisible(GitFileDiffEntry entry) => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Any(control => control.IsEffectivelyVisible && control.Text == entry.Lines.Single().Content);

        bool PendingVisible() => panel.GetVisualDescendants().OfType<TextBlock>()
            .Any(control => control.Name == "DiffPendingLineText" && control.IsEffectivelyVisible);

        StackPanel Row(GitFileDiffEntry entry) => panel.GetVisualDescendants().OfType<StackPanel>().Single(control =>
            control.Name == "DiffChangeFileRow" && control.DataContext is DiffFileGroupViewModel current &&
            current.RelativePath == entry.RelativePath);

        void ClickFile(GitFileDiffEntry entry)
        {
            var row = Row(entry);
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
            publish.Invoke(workspace, ["fixture-checkout", reference, entries, null, null]);
            Pump(120);
        }

        static GitFileDiffEntry Entry(string path, string text) => new("A", path, 1, 0, [new("1", "+", text)]);
    }
}
