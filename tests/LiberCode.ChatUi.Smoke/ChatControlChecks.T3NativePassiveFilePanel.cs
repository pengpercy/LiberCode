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
        var title = inspector.FindControl<TextBlock>("InspectorFileTitle")!;
        var tabStrip = inspector.FindControl<ItemsControl>("InspectorOpenFileTabs")!;
        var viewport = inspector.FindControl<ScrollViewer>("InspectorFileViewport")!;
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
                ActiveTitle(empty) && PathShown(empty) && !SizeShown(canned.FileSizeLabel),
                "an empty native viewer keeps its file identity but fabricates neither size nor text");

            workspace.OpenFileInRightPanelCommand.Execute(canned);
            Pump(120);
            var rows = lines.Items.Cast<InspectorFileLine>().ToArray();
            Require(rows.Select(row => row.Number).SequenceEqual([7, 8, 9, 10]) &&
                rows.Single(row => row.IsTarget).Number == 9 &&
                inspector.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
                    Shown(text) && text.Text?.Contains("Name=\"MessageInput\"", StringComparison.Ordinal) == true) &&
                ActiveTitle(canned) && PathShown(canned) && !PathShown(empty) && SizeShown(canned.FileSizeLabel),
                "changing the in-memory file renders its own numbered literal XAML preview and metadata");
            Require(TabSelected(canned) == true && TabSelected(empty) == false,
                "the active source selects its own real tab while the previous file remains visible as an inactive tab");

            var back = VisibleButtons().Single(button => ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
            Click(window, back);
            Require(workspace.IsFileTreeVisible && !workspace.IsFileViewerVisible &&
                VisibleButtons().Any(button => ReferenceEquals(button.Command, workspace.RefreshFileTreeCommand)) &&
                workspace.OpenFiles.Count == 2, "the genuine back button restores the tree without closing either file entry");

            workspace.OpenFileInRightPanelCommand.Execute(empty);
            Pump(100);
            Require(workspace.OpenFiles.Count == 2 && lines.ItemCount == 0 &&
                ActiveTitle(empty) && PathShown(empty) && !PathShown(canned) && !SizeShown(canned.FileSizeLabel) &&
                TabSelected(empty) == true && TabSelected(canned) == false,
                "reselection restores the same empty file without duplicate entries or stale preview contents");
        }
        finally { window.Close(); }

        bool Shown(Visual item) => item.IsVisible && item.GetVisualAncestors().Contains(window) &&
            item.GetVisualAncestors().All(ancestor => ancestor.IsVisible);
        IEnumerable<Button> VisibleButtons() => inspector.GetVisualDescendants().OfType<Button>().Where(Shown);

        bool ActiveTitle(InlineFileReference file) => Shown(title) && title.Text == file.FileName;

        bool PathShown(InlineFileReference file) => viewport.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => Shown(text) && text.Text == file.FullPath);

        bool SizeShown(string size) => title.GetVisualParent() is StackPanel header &&
            header.Children.OfType<TextBlock>().Any(text => text != title && Shown(text) && text.Text == size);

        bool? TabSelected(InlineFileReference file) => tabStrip.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => Shown(button) && button.Classes.Contains("inspector-file-tab") &&
                button.Tag is InlineFileReference tabFile && tabFile.FullPath == file.FullPath &&
                button.Content is TextBlock caption && caption.Text == file.FileName)
            ?.Classes.Contains("selected");
    }
}
