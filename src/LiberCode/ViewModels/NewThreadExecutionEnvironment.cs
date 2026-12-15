using CommunityToolkit.Mvvm.Input;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record NewThreadExecutionEnvironmentChoice(ProjectOption Project, string Host, string Location, string Label);

public sealed partial class MainWindowViewModel
{
    private NewThreadExecutionEnvironmentChoice? _newThreadExecutionRoute;

    public bool CanChooseNewThreadExecutionEnvironment => !_creatingThread;

    public IReadOnlyList<NewThreadExecutionEnvironmentChoice> NewThreadExecutionEnvironments =>
        NewThreadProjectOptions.Select(project =>
        {
            var host = project.Configuration.RemoteHost ?? "";
            var device = Settings.ProviderDevices.FirstOrDefault(item => item.Host == host);
            var label = device?.Label ?? (host.Length == 0 ? UiText.T("此设备") : host);
            return new NewThreadExecutionEnvironmentChoice(project, host, project.Location, $"{project.Name} · {label}");
        }).Where(ExecutionRouteIsAvailable).ToArray();

    private bool ExecutionRouteIsAvailable(NewThreadExecutionEnvironmentChoice route) =>
        Projects.Contains(route.Project) && !route.Project.IsArchived &&
        string.Equals(route.Project.Configuration.RemoteHost ?? "", route.Host, StringComparison.Ordinal) &&
        string.Equals(route.Project.Location, route.Location, StringComparison.Ordinal) &&
        (route.Host.Length == 0 || Settings.HasRegisteredSshHost(route.Host)) &&
        ProviderSetup.ProjectMachineFor(route.Host).IsAbsolute(route.Location) &&
        ProvidersForProject(route.Project).Any(provider => ProviderMatchesExecutionRoute(provider, route) && HasUsablePickerModels(provider));

    private static bool ProviderMatchesExecutionRoute(LiberCode.Contracts.ProviderInstanceInfo provider,
        NewThreadExecutionEnvironmentChoice route) =>
        string.Equals(provider.Configuration?.RemoteHost ?? "", route.Host, StringComparison.Ordinal);

    [RelayCommand]
    private void SelectNewThreadExecutionEnvironment(NewThreadExecutionEnvironmentChoice? route)
    {
        if (!IsNewThreadOpen || _creatingThread || route is null || !ExecutionRouteIsAvailable(route)) return;
        if (ReferenceEquals(NewThreadProject, route.Project)) return;
        // The existing project change restores only this destination's own
        // durable draft and options. Never move the source prompt or overrides.
        _newThreadExecutionRoute = route;
        NewThreadProject = route.Project;
    }
}
