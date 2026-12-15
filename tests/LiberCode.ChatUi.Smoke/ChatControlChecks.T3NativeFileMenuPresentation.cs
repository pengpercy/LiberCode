using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeFileMenuPresentation()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        workspace.SelectInspectorTabCommand.Execute("Files");
        workspace.VisibleFileTreeNodes.Clear();
        var fixture = new FileTreeNode("index.ts", "/fixture-only/project/src/index.ts", "src/index.ts",
            isDirectory: false, depth: 0, isDimmed: false);
        workspace.VisibleFileTreeNodes.Add(fixture);
        const string originalDraft = "Unsent inert draft";
        workspace.ComposerText = originalDraft;
        var originalEditor = workspace.DetailsEditor;
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 670, Height = 410, Content = panel };
        window.Show();
        try
        {
            Pump(140);
            var row = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                ReferenceEquals(button.DataContext, fixture));
            var menu = row.ContextMenu ?? throw new InvalidOperationException("Missing native file menu.");
            menu.Open(row);
            Pump(155);
            var items = menu.Items.OfType<MenuItem>().ToArray();
            Require(menu.IsOpen && items.Length >= 4, "the file row opens its actual context menu");
            var open = items.Single(item => Label(item, "打开", "Open"));
            var preview = items.Single(item => item.Name == "OpenInspectorFileAsPreview" &&
                Label(item, "作为临时预览打开", "Open as temporary preview"));
            var reveal = items.Single(item => Label(item, "在 Finder 中显示", "Reveal in Finder"));
            var openWith = items.Single(item => Label(item, "打开方式", "Open With"));
            Require(new[] { open, preview, reveal, openWith }.All(item => item.IsEffectivelyVisible && item.IsEffectivelyEnabled) &&
                Array.IndexOf(items, open) < Array.IndexOf(items, preview) &&
                Array.IndexOf(items, preview) < Array.IndexOf(items, reveal) &&
                Array.IndexOf(items, reveal) < Array.IndexOf(items, openWith),
                "existing local actions stay visible, enabled and in order around the new temporary preview");
            Require(ReferenceEquals(open.Tag, fixture) && ReferenceEquals(preview.Tag, fixture) && ReferenceEquals(reveal.Tag, fixture),
                "action metadata retains the exact inert local file row");
            Require(openWith.Items.OfType<MenuItem>().Select(item => item.Header as string).SequenceEqual(["VS Code", "Rider", "Finder"]),
                "Open With lists the existing native choices without activating a command");

            menu.Close();
            Pump(105);
            Require(!menu.IsOpen && workspace.ActiveInspectorFile is null && !fixture.IsSelected &&
                workspace.ComposerText == originalDraft && workspace.DetailsEditor == originalEditor,
                "viewing and closing file actions never opens bytes, edits the draft or changes the chosen editor");
        }
        finally { window.Close(); }

        static bool Label(MenuItem item, string chinese, string english) =>
            item.Header is string header && (header == chinese || header == english);
    }
}
