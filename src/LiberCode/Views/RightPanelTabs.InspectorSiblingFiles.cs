using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void WireInspectorSiblingFiles()
    {
        if (InspectorFileTitle.ContextMenu is not { } menu) return;
        var entry = new MenuItem { Name = "BrowseInspectorSiblingFiles", IsVisible = false };
        menu.Items.Add(entry);
        MainWindowViewModel? subscribed = null;
        long generation = 0;
        void Unsubscribe()
        {
            if (subscribed is not null) subscribed.PropertyChanged -= OwnerChanged;
            subscribed = null;
        }
        MainWindowViewModel.InspectorSiblingFiles? offer = null;
        void OwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!menu.IsOpen || offer is null || subscribed?.OwnsInspectorSiblingFiles(offer) == true) return;
            ++generation;
            offer = null;
            menu.Close();
        }
        void Retire()
        {
            ++generation;
            offer = null;
            Unsubscribe();
            if (menu.IsOpen) menu.Close();
        }
        DataContextChanged += (_, _) => Retire();
        DetachedFromVisualTree += (_, _) => Retire();
        menu.Closed += (_, _) => Unsubscribe();
        menu.Opening += (_, _) =>
        {
            ++generation;
            Unsubscribe();
            entry.Items.Clear();
            entry.Header = UiText.T("浏览同目录");
            offer = InspectorFileTitle.IsEffectivelyVisible ? _workspace?.CaptureInspectorSiblingFiles() : null;
            entry.IsVisible = offer is not null;
            if (offer is not { } current || _workspace is not { } workspace || TopLevel.GetTopLevel(this) is not { } host)
                return;
            var visit = generation;
            bool ViewOwns() => visit == generation && ReferenceEquals(_workspace, workspace) &&
                ReferenceEquals(DataContext, workspace) && ReferenceEquals(TopLevel.GetTopLevel(this), host) &&
                InspectorFileTitle.IsEffectivelyVisible;
            foreach (var row in current.Rows)
            {
                var item = Row(row);
                entry.Items.Add(item);
                if (!row.IsDirectory)
                {
                    item.Click += async (_, _) =>
                    {
                        if (ViewOwns()) await workspace.OpenInspectorSiblingFileAsync(current, row, null, ViewOwns);
                    };
                    continue;
                }
                foreach (var child in workspace.InspectorSiblingSubfolder(current, row))
                {
                    var nested = Row(child);
                    nested.IsEnabled = !child.IsDirectory;
                    if (!child.IsDirectory)
                        nested.Click += async (_, _) =>
                        {
                            if (ViewOwns()) await workspace.OpenInspectorSiblingFileAsync(current, child, row, ViewOwns);
                        };
                    item.Items.Add(nested);
                }
                item.IsEnabled = item.Items.Count > 0;
            }
            subscribed = workspace;
            workspace.PropertyChanged += OwnerChanged;
        };
        static MenuItem Row(FileTreeNode node) => new() { Header = node.Name, Tag = node };
    }
}
