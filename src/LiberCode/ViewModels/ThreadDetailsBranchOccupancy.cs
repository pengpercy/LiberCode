using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public enum DetailsBranchOccupancy { Local, ThisCheckout, OtherCheckout }

internal sealed class BranchOccupancySnapshot : Dictionary<string, DetailsBranchOccupancy>
{
    public GitWorktreeEntry? Source { get; set; }
    public Dictionary<string, (GitWorktreeEntry Checkout, string ThreadId)> Targets { get; } = new(StringComparer.Ordinal);
}

public sealed partial class MainWindowViewModel
{
    private static readonly IReadOnlyDictionary<string, DetailsBranchOccupancy> EmptyBranchOccupancy =
        new Dictionary<string, DetailsBranchOccupancy>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, DetailsBranchOccupancy> _detailsLocalBranchOccupancy = EmptyBranchOccupancy;
    private string? _detailsOccupancyDirectory;
    public IReadOnlyDictionary<string, DetailsBranchOccupancy> DetailsLocalBranchOccupancy => _detailsLocalBranchOccupancy;

    private void ShowDetailsLocalBranchOccupancy(string? directory = null,
        IReadOnlyDictionary<string, DetailsBranchOccupancy>? snapshot = null)
    {
        _detailsOccupancyDirectory = directory;
        _detailsLocalBranchOccupancy = snapshot ?? EmptyBranchOccupancy;
        OnPropertyChanged(nameof(DetailsLocalBranchOccupancy));
    }

    private void ClearDetailsOccupancyOnCheckoutChange()
    {
        if (_detailsOccupancyDirectory is not null &&
            !ProjectMachine.Local.SamePath(_detailsOccupancyDirectory, InspectorWorkingDirectory))
            ShowDetailsLocalBranchOccupancy();
    }

    internal bool DetailsLocalBranchCanSwitch(string branch) =>
        _detailsLocalBranchOccupancy.GetValueOrDefault(branch) != DetailsBranchOccupancy.OtherCheckout;

    private async Task<IReadOnlyDictionary<string, DetailsBranchOccupancy>> ReadDetailsLocalBranchOccupancyAsync(
        string directory, string currentBranch, CancellationToken token)
    {
        var checkout = await _gitWorkspace.GetRepositoryRootAsync(directory, token);
        if (checkout is null) return EmptyBranchOccupancy;
        var result = new BranchOccupancySnapshot();
        if (currentBranch != "HEAD") result[currentBranch] = DetailsBranchOccupancy.ThisCheckout;
        var listed = await new WorktreeManager().ListAsync(checkout, token);
        foreach (var worktree in listed)
        {
            if (worktree.Branch is not { Length: > 0 } branch ||
                ProjectMachine.Local.SamePath(checkout, worktree.Path) || branch == currentBranch) continue;
            result[branch] = DetailsBranchOccupancy.OtherCheckout;
        }
        if (PersistentEngine is null || ActiveThread is not { } active || !IsBranchThread(active) ||
            listed.Where(item => item.Branch == currentBranch && ProjectMachine.Local.SamePath(item.Path, checkout))
                .Take(2).ToArray() is not [var source]) return result;
        result.Source = source;
        var targets = BranchThreadOwners(active.ProjectId);
        foreach (var group in listed.Where(item => item.Branch is not null).GroupBy(item => item.Branch!))
        {
            if (group.Take(2).ToArray() is not [var other] || result.GetValueOrDefault(group.Key) != DetailsBranchOccupancy.OtherCheckout ||
                !targets.TryGetValue(other.Path, out var owner) || owner is null || owner.ThreadId == active.ThreadId || !IsBranchThread(owner) ||
                _threadUiStates[owner.ThreadId].Branch != group.Key) continue;
            result.Targets.Add(group.Key, (other, owner.ThreadId));
        }
        return result;
    }

    private bool IsBranchThread(ThreadRecord thread) => thread is { LocalSideChatParentId: null, ImportedConversation: null, ForkedFrom: null } &&
        IsAvailableLocalThread(thread) && _threadUiStates.GetValueOrDefault(thread.ThreadId)?.IsArchived != true;

    private Dictionary<string, ThreadRecord?> BranchThreadOwners(string project)
    {
        var owners = new Dictionary<string, ThreadRecord?>(ProjectWorkspace.PathComparer);
        foreach (var thread in Threads)
        {
            if (thread.ProjectId != project ||
                _threadUiStates.GetValueOrDefault(thread.ThreadId) is not { IsArchived: false, WorktreePath: { Length: > 0 } path })
                continue;
            if (!owners.TryAdd(path, thread)) owners[path] = null;
        }
        return owners;
    }

    internal async Task<bool> OpenDetailsWorktreeThreadAsync(string branch, Func<bool> stillOpen)
    {
        if (PersistentEngine is not { } store || CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ActiveThread is not { } active || active.ProjectId != project.Id ||
            _detailsLocalBranchOccupancy is not BranchOccupancySnapshot { Source: { } source } snapshot ||
            !snapshot.Targets.TryGetValue(branch, out var offer) || _detailsOccupancyDirectory is not { } directory)
            return false;
        var visit = _composerDraftVisit;
        var picker = _detailsBranchPickerVersion;
        bool Owns() => !IsOrchestrationClosing && stillOpen() && visit == _composerDraftVisit &&
            picker == _detailsBranchPickerVersion && ReferenceEquals(snapshot, _detailsLocalBranchOccupancy) &&
            ReferenceEquals(CurrentProject, project) && !project.IsRemote && !project.IsArchived &&
            ActiveThread?.ThreadId == active.ThreadId && IsBranchThread(active) &&
            InspectorWorkingDirectory == directory && DetailsBranchName == source.Branch;
        bool HasEditor() => IsInspectorTextEditing && ActiveInspectorFile is not null;
        if (!Owns()) return false;
        // This is navigation only. Do not implicitly save a file in the source checkout.
        if (HasEditor())
        {
            DetailsGitFeedback = UiText.T("请先保存或关闭当前文件编辑。工作树未修改。");
            return false;
        }

        // Only a live, mounted action may supersede an earlier navigation.
        var selection = ++_threadSelectionRequest;
        bool Refuse()
        {
            if (Owns() && selection == _threadSelectionRequest)
                DetailsGitFeedback = UiText.T("无法确认现有工作树的会话归属。未变更文件。");
            return false;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var path = offer.Checkout.Path;
            if (!await GitDetailsReadLane.Picker.RunAsync(ct =>
                    _gitWorkspace.ConfirmWorktreeNavigationAsync(project.Location, directory, source, offer.Checkout, ct), timeout.Token) ||
                !Owns() || selection != _threadSelectionRequest) return Refuse();
            if (!await Task.Run(() => store.ConfirmsWorktreeThreadRoute(project.Id, project.Location,
                    active.ThreadId, directory, source.Branch, offer.ThreadId, path, branch), timeout.Token) ||
                timeout.IsCancellationRequested || !Owns() || selection != _threadSelectionRequest || HasEditor() ||
                BranchThreadOwners(project.Id).GetValueOrDefault(path) is not { } target || target.ThreadId != offer.ThreadId ||
                !IsBranchThread(target) ||
                _threadUiStates[target.ThreadId].Branch != branch || ComposerDirectory(target) != path) return Refuse();

            return await SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == offer.ThreadId, () =>
            {
                if (!Owns() || HasEditor()) return false;
                SelectThread(target, fromSidebar: false, explicitEntry: true);
                return ActiveThread?.ThreadId == offer.ThreadId;
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or
            System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or
            System.Data.Common.DbException or System.Text.Json.JsonException)
        {
            return Refuse();
        }
    }
}
