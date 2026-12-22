using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void WireInspectorHostFileLocation()
    {
        if (InspectorFileTitle.ContextMenu is not { } menu) return;
        var location = new MenuItem { Name = "InspectorHostFileLocation", IsVisible = false };
        menu.Items.Add(location);
        MainWindowViewModel? owner = null;
        Func<bool>? current = null;
        void Clear()
        {
            if (owner is not null) owner.PropertyChanged -= Changed;
            owner = null;
            current = null;
            location.Items.Clear();
            location.IsVisible = false;
        }
        void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (current?.Invoke() == true) return;
            if (menu.IsOpen) menu.Close();
            else Clear();
        }
        DataContextChanged += (_, _) => Changed(null, new(null));
        DetachedFromVisualTree += (_, _) =>
        {
            Clear();
            if (menu.IsOpen) menu.Close();
        };
        menu.Closed += (_, _) => Clear();
        menu.Opening += (_, _) =>
        {
            Clear();
            if (!InspectorFileTitle.IsEffectivelyVisible || _workspace is not { } workspace ||
                workspace.CaptureInspectorHostFileLocation() is not { } offer ||
                TopLevel.GetTopLevel(this) is not { } host) return;
            owner = workspace;
            current = () => ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
                ReferenceEquals(TopLevel.GetTopLevel(this), host) && InspectorFileTitle.IsEffectivelyVisible && offer.Current();
            location.Header = UiText.T("文件位置");
            foreach (var part in offer.Parts)
                location.Items.Add(new MenuItem { Header = part.Label, IsEnabled = false, Tag = part });
            location.IsVisible = true;
            workspace.PropertyChanged += Changed;
        };
    }
}
