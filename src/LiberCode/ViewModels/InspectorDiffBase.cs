using LiberCode.Core.Git;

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

    internal IReadOnlyList<GitDiffBaseReference> DiffBaseReferences => _diffBaseReferences;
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
            _diffBaseReferences = [new(null, "HEAD"), .. choices];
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
        _diffBaseReferences = [];
    }

    internal bool SelectDiffBase(GitDiffBaseReference choice)
    {
        if (_diffPickerOwner is not { } owner || !OwnsDiffBasePicker(owner) || !_diffBaseReferences.Contains(choice))
            return false;
        if (choice.FullName is null) _diffBases.Remove(owner);
        else
        {
            if (_diffBases.Count >= 128 && !_diffBases.ContainsKey(owner)) _diffBases.Remove(_diffBases.Keys.First());
            _diffBases[owner] = choice;
        }
        RefreshDiffFiles();
        return true;
    }

    private bool OwnsDiffBasePicker(DiffBaseOwner owner) => IsRightPanelOpen && IsDiffTab &&
        CurrentProject is { IsRemote: false } && owner == new DiffBaseOwner(ComposerContextId, InspectorWorkingDirectory);

    private void QueueStructuredDiff(string directory, int request)
    {
        StopStructuredDiff();
        var basis = _diffBases.GetValueOrDefault(new(ComposerContextId, directory));
        var load = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _structuredDiffLoad = load;
        _ = CollectAsync();
        async Task CollectAsync()
        {
            try { await Task.Run(() => LoadStructuredDiffAsync(directory, request, basis, load.Token)); }
            finally
            {
                if (ReferenceEquals(_structuredDiffLoad, load)) _structuredDiffLoad = null;
                load.Dispose();
            }
        }
    }

    private void StopStructuredDiff()
    {
        var old = _structuredDiffLoad;
        _structuredDiffLoad = null;
        old?.Cancel();
    }
}
