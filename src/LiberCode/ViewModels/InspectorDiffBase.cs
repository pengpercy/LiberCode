using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly record struct DiffBaseOwner(string? Conversation, string Directory);
    private readonly Dictionary<DiffBaseOwner, GitDiffBaseReference> _diffBases = new();
    private DiffBaseOwner? _diffPickerOwner;
    private int _diffPickerRequest;
    private CancellationTokenSource? _structuredDiffLoad;
    private CancellationTokenSource? _diffPickerLoad;
    private IReadOnlyList<GitDiffBaseReference> _diffBaseReferences = [];
    private GitDiffBaseReference? _automaticDiffBaseChoice;

    internal IReadOnlyList<GitDiffBaseReference> DiffBaseReferences => _diffBaseReferences;
    internal bool IsAutomaticDiffBaseChoice(GitDiffBaseReference choice) => ReferenceEquals(_automaticDiffBaseChoice, choice);
    internal bool IsDiffBasePickerScopeCurrent => _diffPickerOwner is { } owner && OwnsDiffBasePicker(owner);

    internal async Task<bool> OpenDiffBasePickerAsync()
    {
        InvalidateDiffBasePicker();
        if (IsStaticPreview || CurrentProject is not { IsRemote: false } || !IsDiffTab ||
            !Directory.Exists(InspectorWorkingDirectory)) return false;
        var owner = new DiffBaseOwner(ComposerContextId, InspectorWorkingDirectory);
        _diffPickerOwner = owner;
        var request = _diffPickerRequest;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        _diffPickerLoad = timeout;
        try
        {
            var choices = await _gitWorkspace.ListDiffBaseReferencesAsync(owner.Directory, timeout.Token);
            if (request != _diffPickerRequest || !OwnsDiffBasePicker(owner)) return false;
            var automatic = new GitDiffBaseReference(null, UiText.T("自动（仓库默认）"));
            _automaticDiffBaseChoice = automatic;
            _diffBaseReferences = [new(null, "HEAD"), automatic, .. choices];
            return true;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            if (_diffPickerLoad == timeout) _diffPickerLoad = null;
        }
    }

    internal void InvalidateDiffBasePicker()
    {
        _diffPickerRequest++;
        var load = _diffPickerLoad;
        _diffPickerLoad = null;
        load?.Cancel();
        _diffPickerOwner = null;
        _automaticDiffBaseChoice = null;
        _diffBaseReferences = [];
    }

    internal bool SelectDiffBase(GitDiffBaseReference choice)
    {
        if (_diffPickerOwner is not { } owner || !OwnsDiffBasePicker(owner) ||
            !_diffBaseReferences.Any(item => ReferenceEquals(item, choice)))
            return false;
        // Automatic is a UI receipt, never a Git revision. Removing the
        // exact owner override restores the managed/repository fallback.
        if (ReferenceEquals(_automaticDiffBaseChoice, choice))
        {
            if (_diffBases.Remove(owner)) RefreshDiffFiles();
            return true;
        }
        // A choice of HEAD is explicit even when the workspace has a
        // different default comparison base.
        if (_diffBases.Count >= 128 && !_diffBases.ContainsKey(owner)) _diffBases.Remove(_diffBases.Keys.First());
        _diffBases[owner] = choice;
        RefreshDiffFiles();
        return true;
    }

    private bool OwnsDiffBasePicker(DiffBaseOwner owner) => IsRightPanelOpen && IsDiffTab &&
        CurrentProject is { IsRemote: false } && owner == new DiffBaseOwner(ComposerContextId, InspectorWorkingDirectory);

    private void QueueStructuredDiff(string directory, int request)
    {
        if (request != _workspaceRequest || !IsRightPanelOpen || !IsDiffTab) return;
        StopStructuredDiff();
        if (request != _workspaceRequest || !IsRightPanelOpen || !IsDiffTab) return;
        var selected = _diffBases.GetValueOrDefault(new(ComposerContextId, directory));
        var registeredPath = ActiveThread is { } thread
            ? _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath : null;
        var load = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _structuredDiffLoad = load;
        _ = CollectAsync();
        async Task CollectAsync()
        {
            try
            {
                await Task.Run(() => LoadStructuredDiffAsync(directory, request, async token =>
                    selected ?? await ReadManagedDiffBaseAsync(directory, registeredPath, token) ??
                    await _gitWorkspace.GetAutomaticChangesBaseAsync(directory, token), load.Token));
            }
            catch (OperationCanceledException) when (load.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_structuredDiffLoad, load)) _structuredDiffLoad = null;
                load.Dispose();
            }
        }
    }

    private async Task<GitDiffBaseReference?> ReadManagedDiffBaseAsync(
        string directory, string? registeredPath, CancellationToken token)
    {
        if (registeredPath is not { Length: > 0 } || PersistentEngine is not { } sqlite ||
            !ProjectMachine.Local.SamePath(registeredPath, directory)) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            if (sqlite.ReadManagedWorktree(registeredPath) is not { Host: null or "", BaseRef: { Length: > 0 } recorded } worktree ||
                recorded == "HEAD" ||
                await _gitWorkspace.GetRepositoryRootAsync(directory, timeout.Token) is not { } root ||
                !worktree.Checkouts.Any(checkout => ProjectMachine.Local.SamePath(checkout.Path, root)))
                return null;

            var choices = await _gitWorkspace.ListDiffBaseReferencesAsync(directory, timeout.Token);
            // Do not refresh, create or guess a remote ref. A short name is
            // useful only when exactly one local ref can represent the choice.
            var exact = choices.FirstOrDefault(choice => choice.FullName == recorded);
            if (exact is not null) return exact;
            var matches = choices.Where(choice => choice.Label == recorded).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is IOException or System.ComponentModel.Win32Exception or System.Data.Common.DbException or OperationCanceledException)
        {
            return null;
        }
    }

    private void StopStructuredDiff()
    {
        ResetBranchHistory();
        ResetCommitReview();
        ResetCommittedBranchChanges();
        var old = _structuredDiffLoad;
        _structuredDiffLoad = null;
        old?.Cancel();
        RetireCapturedPatchCounts();
    }
}
