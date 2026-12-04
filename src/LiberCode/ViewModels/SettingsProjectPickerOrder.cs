using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private string[] _savedProjectPickerOrder = [];
    private Action<string>? _writeProjectPickerOrder;
    public ObservableCollection<ProjectOption> OrderedProjectOptions { get; } = [];
    internal IReadOnlyList<string> SavedProjectPickerOrder => _savedProjectPickerOrder;
    internal event Action? ProjectPickerOrderChanged;

    internal void InitializeProjectPickerOrder(string? saved, Action<string>? write)
    {
        _savedProjectPickerOrder = ProjectPickerOrder.Read(saved);
        _writeProjectPickerOrder = write;
        if (ProjectOptions is INotifyCollectionChanged changes)
            changes.CollectionChanged += (_, _) => RefreshOrderedProjectOptions();
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SelectedProject))
                RefreshProjectOrderCommands();
        };
        RefreshOrderedProjectOptions();
    }

    private string[] CompleteProjectPickerOrder() =>
        ProjectPickerOrder.Complete(_savedProjectPickerOrder, ProjectOptions
            .OrderBy(project => project.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(project => project.Id, StringComparer.Ordinal).Select(project => project.Id));

    internal void RefreshOrderedProjectOptions()
    {
        var selected = SelectedProject;
        var rank = CompleteProjectPickerOrder().Select((id, index) => (id, index))
            .ToDictionary(item => item.id, item => item.index, StringComparer.Ordinal);
        var ordered = ProjectOptions.OrderByDescending(project => project.Configuration.Pinned)
            .ThenBy(project => rank[project.Id]).ToArray();

        // Move existing items instead of rebinding the ComboBox so the active
        // settings selection and its unsaved UI state stay mounted.
        for (var index = OrderedProjectOptions.Count - 1; index >= 0; index--)
            if (!ordered.Contains(OrderedProjectOptions[index]))
                OrderedProjectOptions.RemoveAt(index);
        for (var index = 0; index < ordered.Length;)
        {
            var target = ordered[index];
            var current = OrderedProjectOptions.IndexOf(target);
            if (current < 0) OrderedProjectOptions.Insert(index, target);
            else if (current != index)
            {
                if (target == selected)
                {
                    // Move the surrounding rows instead. Moving the selected
                    // object itself can close the settings editor in Avalonia.
                    OrderedProjectOptions.Move(index, current);
                    continue;
                }
                OrderedProjectOptions.Move(current, index);
            }
            index++;
        }
        RestoreProjectPickerSelection(selected);
        RefreshProjectOrderCommands();
    }

    private void RestoreProjectPickerSelection(ProjectOption? selected)
    {
        if (selected is not null && SelectedProject != selected && OrderedProjectOptions.Contains(selected))
            SelectedProject = selected;
    }

    private ProjectOption? ProjectOrderNeighbor(int direction)
    {
        if (SelectedProject is not { } selected) return null;
        var index = OrderedProjectOptions.IndexOf(selected);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= OrderedProjectOptions.Count) return null;
        var neighbor = OrderedProjectOptions[target];
        return neighbor.Configuration.Pinned == selected.Configuration.Pinned ? neighbor : null;
    }

    private bool CanMoveProjectEarlier() => ProjectOrderNeighbor(-1) is not null;
    private bool CanMoveProjectLater() => ProjectOrderNeighbor(1) is not null;

    [RelayCommand(CanExecute = nameof(CanMoveProjectEarlier))]
    private void MoveProjectEarlier() => MoveProjectInSettings(-1);

    [RelayCommand(CanExecute = nameof(CanMoveProjectLater))]
    private void MoveProjectLater() => MoveProjectInSettings(1);

    private bool CanResetProjectPickerOrder() => _savedProjectPickerOrder.Length > 0;

    [RelayCommand(CanExecute = nameof(CanResetProjectPickerOrder))]
    private void ResetProjectPickerOrder()
    {
        if (!CanResetProjectPickerOrder() || !TrySaveProjectPickerOrder([])) return;
        RefreshOrderedProjectOptions();
        ProjectPickerOrderChanged?.Invoke();
    }

    private void MoveProjectInSettings(int direction)
    {
        if (SelectedProject is not { } selected || ProjectOrderNeighbor(direction) is not { } neighbor) return;
        var reordered = ProjectPickerOrder.Swap(CompleteProjectPickerOrder(), selected.Id, neighbor.Id);
        if (!TrySaveProjectPickerOrder(reordered)) return;
        // Avalonia can clear the selection when its selected object moves.
        // Swap by moving the other item, leaving the selected object mounted.
        OrderedProjectOptions.Move(OrderedProjectOptions.IndexOf(neighbor), OrderedProjectOptions.IndexOf(selected));
        RestoreProjectPickerSelection(selected);
        RefreshProjectOrderCommands();
        ProjectPickerOrderChanged?.Invoke();
    }

    private bool TrySaveProjectPickerOrder(string[] order)
    {
        ProjectSettingsFeedback = "";
        try { _writeProjectPickerOrder?.Invoke(ProjectPickerOrder.Write(order)); }
        catch (DbException)
        {
            ProjectSettingsFeedback = UiText.T("无法保存项目顺序。");
            return false;
        }
        _savedProjectPickerOrder = order;
        return true;
    }

    private void RefreshProjectOrderCommands()
    {
        MoveProjectEarlierCommand.NotifyCanExecuteChanged();
        MoveProjectLaterCommand.NotifyCanExecuteChanged();
        ResetProjectPickerOrderCommand.NotifyCanExecuteChanged();
    }
}
