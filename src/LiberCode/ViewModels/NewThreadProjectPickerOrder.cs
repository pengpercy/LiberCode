using System.Collections.ObjectModel;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<ProjectOption> NewThreadProjectOptions { get; } = [];

    private void InitializeNewThreadProjectPickerOrder()
    {
        Projects.CollectionChanged += (_, _) => RefreshNewThreadProjectOptions();
        Settings.ProjectPickerOrderChanged += RefreshNewThreadProjectOptions;
        RefreshNewThreadProjectOptions();
    }

    private void RefreshNewThreadProjectOptions()
    {
        // Only this selector sees the manual order. Default project resolution
        // and all other AvailableProjects consumers retain their original order.
        var available = AvailableProjects;
        var rank = ProjectPickerOrder.Complete(Settings.SavedProjectPickerOrder, available.Select(project => project.Id))
            .Select((id, index) => (id, index)).ToDictionary(row => row.id, row => row.index, StringComparer.Ordinal);
        var desired = available.OrderByDescending(project => project.Configuration.Pinned)
            .ThenBy(project => rank[project.Id]).ToArray();

        var selected = NewThreadProject;
        for (var index = NewThreadProjectOptions.Count - 1; index >= 0; index--)
            if (!desired.Contains(NewThreadProjectOptions[index]))
                NewThreadProjectOptions.RemoveAt(index);
        for (var index = 0; index < desired.Length;)
        {
            var target = desired[index];
            var existing = NewThreadProjectOptions.IndexOf(target);
            if (existing < 0)
                NewThreadProjectOptions.Insert(index, target);
            else if (existing != index)
            {
                // Avalonia may treat moving the selected item as removing it.
                // Move neighboring rows around it instead so open draft text stays mounted.
                if (target == selected)
                {
                    NewThreadProjectOptions.Move(index, existing);
                    continue;
                }
                NewThreadProjectOptions.Move(existing, index);
            }
            index++;
        }
        if (selected is not null && desired.Contains(selected) && NewThreadProject != selected)
            NewThreadProject = selected;
    }
}
