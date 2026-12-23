using System.Buffers;
using System.Globalization;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public enum DetailsBranchOccupancy { Local, ThisCheckout, OtherCheckout }

internal sealed class BranchOccupancySnapshot : Dictionary<string, DetailsBranchOccupancy>
{
    public GitWorktreeEntry? Source { get; set; }
    public Dictionary<string, (GitWorktreeEntry Checkout, string ThreadId, bool MainCheckout)> Targets { get; } = new(StringComparer.Ordinal);
    // Display-only evidence. This map is deliberately never an action target.
    public Dictionary<string, string> WorktreePaths { get; } = new(StringComparer.Ordinal);
}

public sealed partial class MainWindowViewModel
{
    private static readonly IReadOnlyDictionary<string, DetailsBranchOccupancy> EmptyBranchOccupancy =
        new Dictionary<string, DetailsBranchOccupancy>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, DetailsBranchOccupancy> _detailsLocalBranchOccupancy = EmptyBranchOccupancy;
    private string? _detailsOccupancyDirectory;
    internal Action? MainCheckoutNavigationProbeCompletedForFixture { get; set; }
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
        // Publish only an unambiguous, ordinary path from the existing verified
        // registration list. Occupancy and thread-route authority are unchanged.
        foreach (var group in listed.Where(item => item.Branch is not null).GroupBy(item => item.Branch!))
        {
            if (result.GetValueOrDefault(group.Key) != DetailsBranchOccupancy.OtherCheckout ||
                group.Take(2).ToArray() is not [var entry] ||
                !IsLiteralWorktreeDisplayPath(entry.Path))
                continue;
            result.WorktreePaths.Add(group.Key, entry.Path);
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
            result.Targets.Add(group.Key, (other, owner.ThreadId, false));
        }
        // A primary checkout normally has no stored WorktreePath. Its
        // explicit existing dialogue is a distinct route, not a Git switch.
        if (CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == active.ProjectId &&
            _threadUiStates.GetValueOrDefault(active.ThreadId)?.WorktreePath is { Length: > 0 } sourcePath &&
            ProjectMachine.Local.SamePath(sourcePath, checkout) &&
            listed.FirstOrDefault() is { Branch: { Length: > 0 } defaultBranch } main &&
            result.GetValueOrDefault(defaultBranch) == DetailsBranchOccupancy.OtherCheckout &&
            !result.Targets.ContainsKey(defaultBranch) && UniqueMainCheckoutThread(project.Id, defaultBranch) is { } mainOwner &&
            await _gitWorkspace.IsDefaultMainWorktreeAsync(project.Location, main, token))
            result.Targets.Add(defaultBranch, (main, mainOwner.ThreadId, true));
        return result;
    }

    private static bool IsLiteralWorktreeDisplayPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        var remaining = path.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                rune.Value == 0xfffd ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
            remaining = remaining[consumed..];
        }
        return true;
    }

    private ThreadRecord? UniqueMainCheckoutThread(string project, string branch)
    {
        var candidates = Threads.Where(thread => thread.ProjectId == project && _delegations.FindByChild(thread.ThreadId) is null &&
            _threadUiStates.GetValueOrDefault(thread.ThreadId) is not { IsArchived: true } and not { WorktreePath.Length: > 0 })
            .Take(2).ToArray();
        return candidates is [var only] && IsBranchThread(only) && !only.IsBorrowedWorktree &&
            _threadUiStates.GetValueOrDefault(only.ThreadId) is { WorktreePath: null, Branch: { } recorded } && recorded == branch
            ? only : null;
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
            async Task<bool> VerifyCheckout(CancellationToken token)
            {
                if (offer.MainCheckout &&
                    (BranchCheckoutReturn.Resolve(project.Location, directory, path, isDefault: true, branchWorktreePath: path) is not
                        { ReuseExistingWorktree: true, NextWorktreePath: null, StaysInActiveCheckout: false } ||
                     !await _gitWorkspace.IsDefaultMainWorktreeAsync(project.Location, offer.Checkout, token))) return false;
                return await _gitWorkspace.ConfirmWorktreeNavigationAsync(project.Location, directory, source, offer.Checkout, token);
            }
            if (!await GitDetailsReadLane.Picker.RunAsync(VerifyCheckout, timeout.Token) ||
                !Owns() || selection != _threadSelectionRequest) return Refuse();
            using var mainEpoch = offer.MainCheckout ? await Task.Run(() => store.ObserveMainWorktreeThreadRoute(project.Id,
                project.Location, active.ThreadId, directory, source.Branch, offer.ThreadId, path, branch), timeout.Token) : null;
            if (offer.MainCheckout
                ? mainEpoch is null
                : !await Task.Run(() => store.ConfirmsWorktreeThreadRoute(project.Id, project.Location,
                    active.ThreadId, directory, source.Branch, offer.ThreadId, path, branch), timeout.Token))
                return Refuse();
            if (offer.MainCheckout) MainCheckoutNavigationProbeCompletedForFixture?.Invoke();
            if (timeout.IsCancellationRequested || !Owns() || selection != _threadSelectionRequest || HasEditor()) return Refuse();
            var target = offer.MainCheckout ? UniqueMainCheckoutThread(project.Id, branch) :
                BranchThreadOwners(project.Id).GetValueOrDefault(path);
            if (target is null || target.ThreadId != offer.ThreadId || !IsBranchThread(target) ||
                _threadUiStates[target.ThreadId].Branch != branch ||
                !ProjectMachine.Local.SamePath(ComposerDirectory(target), offer.MainCheckout ? project.Location : path))
                return Refuse();

            return await SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == offer.ThreadId, () =>
            {
                if (!Owns() || HasEditor() || timeout.IsCancellationRequested) return false;
                // The source has no active editor (so the navigation helper has
                // not awaited a write). Check the exact proof connection for
                // any peer commit since its off-thread read, then select inline.
                // A subsequent cross-process commit is not serialized with UI selection.
                if (mainEpoch is not null && !mainEpoch.StillCurrent())
                {
                    DetailsGitFeedback = UiText.T("无法确认现有工作树的会话归属。未变更文件。");
                    return false;
                }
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
