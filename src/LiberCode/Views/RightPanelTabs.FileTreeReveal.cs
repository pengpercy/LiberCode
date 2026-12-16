using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void WireRevealActiveFileInTree()
    {
        if (InspectorFileTitle.ContextMenu is not { } menu) return;
        var item = new MenuItem { Name = "RevealActiveInspectorFileInTree" };
        menu.Items.Add(item);
        MainWindowViewModel.InspectorFileReveal? offered = null;
        long generation = 0;
        DataContextChanged += (_, _) => { ++generation; offered = null; };
        DetachedFromVisualTree += (_, _) => { ++generation; offered = null; };
        menu.Opening += (_, _) =>
        {
            ++generation;
            item.Header = UiText.T("在文件树中定位");
            offered = InspectorFileTitle.IsEffectivelyVisible ? _workspace?.CaptureInspectorFileReveal() : null;
            item.IsVisible = offered is not null;
            item.IsEnabled = offered is not null;
        };
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!menu.IsOpen) offered = null;
        });
        item.Click += async (_, _) =>
        {
            if (offered is not { } owner || _workspace is not { } workspace ||
                TopLevel.GetTopLevel(this) is not { } host) return;
            offered = null;
            var visit = generation;
            bool OwnsView() => visit == generation && ReferenceEquals(_workspace, workspace) &&
                ReferenceEquals(DataContext, workspace) && ReferenceEquals(TopLevel.GetTopLevel(this), host);
            var selected = await workspace.RevealInspectorFileInTreeAsync(owner, () => OwnsView() &&
                InspectorFileTitle.IsEffectivelyVisible);
            if (selected is null) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (OwnsView() && InspectorFileTreeRows.IsEffectivelyVisible &&
                    workspace.OwnsInspectorFileRevealResult(selected))
                    InspectorFileTreeRows.ScrollIntoView(selected.Row);
            }, DispatcherPriority.Loaded);
        };
    }
}
