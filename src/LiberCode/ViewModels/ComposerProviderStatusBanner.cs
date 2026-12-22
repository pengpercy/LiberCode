using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed record ComposerProviderStatusNotice(string Message, string InstanceId, bool Authenticated,
    string ProjectId, string ThreadId, long Visit, bool IsSide)
{
    public string LocalizedMessage => UiText.T(Message);
}

public sealed partial class MainWindowViewModel
{
    private const int RememberedProviderDismissals = 32;
    private readonly LinkedList<(string Instance, bool Authenticated, string PublicMessage)> _providerBannerDismissals = new();

    public ComposerProviderStatusNotice? MainProviderStatusNotice => CurrentProviderStatusNotice(side: false);
    public ComposerProviderStatusNotice? SideProviderStatusNotice => CurrentProviderStatusNotice(side: true);

    private ComposerProviderStatusNotice? CurrentProviderStatusNotice(bool side)
    {
        if (IsStaticPreview || IsImportedPreview || IsOrchestrationClosing ||
            !CanWriteMainConversation || CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ActiveThread is not { LocalSideChatParentId: null } parent || parent.ProjectId != project.Id ||
            _archivedThreads.Contains(parent.ThreadId))
            return null;

        var thread = parent;
        if (side)
        {
            if (IsViewingNativeAgent || !IsRightPanelOpen || !IsSideThreadTab ||
                CurrentSideThread is not { } child || child.LocalSideChatParentId != parent.ThreadId ||
                child.ProjectId != project.Id || _archivedThreads.Contains(child.ThreadId))
                return null;
            thread = child;
        }

        // Use the conversation selection, not a transiently opened picker or
        // a default provider available after this backend reports failure.
        var selection = side ? thread.Selection : ComposerProviderStatusSelection(parent);
        if (selection.Driver != ProviderDriverKind.Claude ||
            Settings.GetLocalClaudePublicDiagnostic(selection.InstanceId) is not { } status ||
            _providerBannerDismissals.Contains((selection.InstanceId, status.Authenticated, status.Detail)))
            return null;
        return new(status.Detail, selection.InstanceId, status.Authenticated, project.Id, thread.ThreadId, ComposerDraftVisit, side);
    }

    private ModelSelection ComposerProviderStatusSelection(ThreadRecord thread)
    {
        var proposed = _deferredPickerSelections.TryGetValue(thread.ThreadId, out var deferred) &&
                deferred.Thread.Selection == thread.Selection ? deferred.Selection :
            _pendingPickerSelections.TryGetValue(thread.ThreadId, out var pending) && pending.Base == thread.Selection
                ? pending.Pick : thread.Selection;
        if (IsPickerProviderAllowed(thread.ThreadId, proposed.InstanceId, proposed.Driver)) return proposed;
        return _activeProviderExecutions.GetValueOrDefault(thread.ThreadId)?.Selection ??
            _preparingProviderExecutions.GetValueOrDefault(thread.ThreadId) ?? thread.Selection;
    }

    private void RefreshComposerProviderStatus()
    {
        OnPropertyChanged(nameof(MainProviderStatusNotice));
        OnPropertyChanged(nameof(SideProviderStatusNotice));
    }

    private void RetireChangedProviderStatusDismissals(IReadOnlyList<ProviderInstanceInfo> updated)
    {
        for (var node = _providerBannerDismissals.First; node is not null;)
        {
            var next = node.Next;
            var current = updated.FirstOrDefault(provider => provider.InstanceId == node.Value.Instance);
            var previous = Providers.FirstOrDefault(provider => provider.InstanceId == node.Value.Instance);
            if (current is not { Driver: ProviderDriverKind.Claude } ||
                !string.IsNullOrEmpty(current.Configuration?.RemoteHost) ||
                previous?.Configuration != current.Configuration)
                _providerBannerDismissals.Remove(node);
            node = next;
        }
    }

    [RelayCommand]
    private void DismissComposerProviderStatus(ComposerProviderStatusNotice? notice)
    {
        if (notice is null || CurrentProviderStatusNotice(notice.IsSide) != notice) return;
        if (_providerBannerDismissals.Count == RememberedProviderDismissals) _providerBannerDismissals.RemoveFirst();
        _providerBannerDismissals.AddLast((notice.InstanceId, notice.Authenticated, notice.Message));
        RefreshComposerProviderStatus();
    }
}
