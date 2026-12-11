using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativePassiveFilePanel()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        workspace.OpenFiles.Clear();
        workspace.ShowFileTreeCommand.Execute(null);
        workspace.SelectInspectorTabCommand.Execute("Files");
        var inspector = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 560, Height = 620, Content = inspector };
        window.Show();
        try
        {
            Pump(120);
            var lines = inspector.FindControl<ItemsControl>("FileLines")!;
            Require(workspace.IsFilesTab && workspace.IsFileTreeVisible && !workspace.IsFileViewerVisible &&
                VisibleButtons().Any(button => ReferenceEquals(button.Command, workspace.RefreshFileTreeCommand)) &&
                !VisibleButtons().Any(button => ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand)),
                "the seeded Files tab shows explorer tools but no viewer navigation");

            // Static preview deliberately supplies canned in-memory text only;
            // these relative display identities are not resolved or opened.
            var empty = new InlineFileReference("empty-fixture.txt", "fixture/empty-fixture.txt", null, "", "TXT");
            var canned = new InlineFileReference("Composer.axaml", "fixture/Composer.axaml", "L9", "64 B", "AXAML");
            workspace.OpenFileInRightPanelCommand.Execute(empty);
            Pump(100);
            Require(workspace.IsFileViewerVisible && !workspace.IsFileTreeVisible &&
                lines.ItemCount == 0 &&
                Label(empty.FileName) && Label(empty.FullPath) &&
                !inspector.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    Shown(text) && text.Text == canned.FileSizeLabel),
                "an empty native viewer keeps its file identity but fabricates neither size nor text");

            workspace.OpenFileInRightPanelCommand.Execute(canned);
            Pump(120);
            var rows = lines.Items.Cast<InspectorFileLine>().ToArray();
            Require(rows.Select(row => row.Number).SequenceEqual([7, 8, 9, 10]) &&
                rows.Single(row => row.IsTarget).Number == 9 &&
                inspector.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
                    Shown(text) && text.Text?.Contains("Name=\"MessageInput\"", StringComparison.Ordinal) == true) &&
                Label(canned.FileName) && Label(canned.FileSizeLabel) && !Label(empty.FileName),
                "changing the in-memory file renders its own numbered literal XAML preview and metadata");

            var back = VisibleButtons().Single(button => ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
            Click(window, back);
            Require(workspace.IsFileTreeVisible && !workspace.IsFileViewerVisible &&
                VisibleButtons().Any(button => ReferenceEquals(button.Command, workspace.RefreshFileTreeCommand)) &&
                workspace.OpenFiles.Count == 2, "the genuine back button restores the tree without closing either file entry");

            workspace.OpenFileInRightPanelCommand.Execute(empty);
            Pump(100);
            Require(workspace.OpenFiles.Count == 2 && lines.ItemCount == 0 &&
                Label(empty.FileName) && !Label(canned.FileSizeLabel),
                "reselection restores the same empty file without duplicate entries or stale preview contents");
        }
        finally { window.Close(); }

        bool Shown(Visual item) => item.IsVisible && item.GetVisualAncestors().Contains(window) &&
            item.GetVisualAncestors().All(ancestor => ancestor.IsVisible);
        IEnumerable<Button> VisibleButtons() => inspector.GetVisualDescendants().OfType<Button>().Where(Shown);

        bool Label(string label) => inspector.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => Shown(text) && text.Text == label);
    }
}
