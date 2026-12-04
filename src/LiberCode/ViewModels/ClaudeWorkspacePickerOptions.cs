using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ClaudeEffortScope(string Context, string ProjectDirectory, string WorkingDirectory,
        string? Host, ProviderInstanceInfo Provider, ModelDescriptor Baseline);

    private ClaudeEffortScope? _claudeEffortScope;
    private CancellationTokenSource? _claudeEffortRequest;
    private ModelDescriptor? _claudeScopedModel;

    internal Func<ProviderInstanceInfo, ModelDescriptor, ProjectMachine, string, string, CancellationToken, Task<ModelDescriptor>>
        ClaudeWorkspaceEffortReader { get; set; } = ProviderSetup.ReadClaudeWorkspaceEffortAsync;

    private ClaudeEffortScope? CurrentClaudeEffortScope()
    {
        if (!IsModelPickerOpen || IsStaticPreview || ComposerContextId is not { } context ||
            CurrentProject is not { IsArchived: false } project || SelectedProvider is not { Driver: ProviderDriverKind.Claude } provider ||
            SelectedModel is not { } model || !HasUsablePickerModels(provider) || !IsPickerProviderAllowed(provider) ||
            FindPickerModel(provider, model.Id) is not { ClaudeMachineEffortCap: not null } baseline)
            return null;
        var directory = ComposerDirectory(ActiveThread);
        var host = project.Configuration.RemoteHost;
        var machine = ProviderSetup.ProjectMachineFor(host);
        if (!machine.IsAbsolute(project.Location) || !machine.IsAbsolute(directory)) return null;
        var projectPath = machine.Resolve(project.Location, project.Location);
        var working = machine.Resolve(directory, directory);
        // Only look in a registered project or its recorded worktree, not an
        // unrelated delegated path or an arbitrary configured provider directory.
        if (!machine.Contains(projectPath, working) &&
            (ActiveThread is not { } thread ||
             _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is not { } recorded ||
             !machine.IsAbsolute(recorded) || !machine.PathComparer.Equals(machine.Resolve(recorded, recorded), working)))
            return null;
        return new(context, projectPath, working, host, provider, baseline);
    }

    private void RefreshClaudeWorkspaceEffortScope()
    {
        var next = CurrentClaudeEffortScope();
        if (next == _claudeEffortScope)
        {
            if (_claudeScopedModel is { } ready && SelectedModel?.Id == ready.Id) SelectedModel = ready;
            return;
        }
        ClearClaudeWorkspaceEffortScope();
        if (next is null) return;
        _claudeEffortScope = next;
        _ = LoadClaudeWorkspaceEffortAsync(next);
    }

    private void ClearClaudeWorkspaceEffortScope()
    {
        _claudeEffortRequest?.Cancel();
        _claudeEffortRequest = null;
        if (_claudeScopedModel is { } scoped && ReferenceEquals(SelectedModel, scoped) &&
            _claudeEffortScope is { } prior && prior.Provider == SelectedProvider)
            SelectedModel = prior.Baseline;
        _claudeScopedModel = null;
        _claudeEffortScope = null;
    }

    private async Task LoadClaudeWorkspaceEffortAsync(ClaudeEffortScope scope)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _claudeEffortRequest = request;
        try
        {
            var machine = ProviderSetup.ProjectMachineFor(scope.Host);
            var read = ClaudeWorkspaceEffortReader;
            var decorated = await Task.Run(() => read(scope.Provider,
                scope.Baseline, machine, scope.ProjectDirectory, scope.WorkingDirectory, request.Token), request.Token);
            if (request.IsCancellationRequested || request != _claudeEffortRequest ||
                _claudeEffortScope != scope || CurrentClaudeEffortScope() != scope) return;
            _claudeScopedModel = decorated;
            RefreshPicker();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (_claudeEffortRequest == request) _claudeEffortRequest = null;
        }
    }
}
