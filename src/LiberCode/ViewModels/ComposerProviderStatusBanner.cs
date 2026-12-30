using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record ComposerProviderStatusNotice(string Message, string InstanceId, bool Authenticated,
    string ProjectId, string ThreadId, long Visit, bool IsSide,
    string? CompatibilityModelId = null, string? InstalledVersion = null, string? RequiredVersion = null,
    long CompatibilityObservation = 0, ProviderDriverKind? CompatibilityDriver = null)
{
    internal SettingsProvider? SetupTarget { get; init; }
    public bool HasSetupAction => SetupTarget is not null;
    public string LocalizedMessage => InstalledVersion is not null && RequiredVersion is not null
        ? string.Format(UiText.T(Message), InstalledVersion, RequiredVersion) : UiText.T(Message);
}

public sealed partial class MainWindowViewModel
{
    private const int RememberedProviderDismissals = 32;
    private sealed record ProviderStatusDismissal(string Instance, bool Authenticated, string PublicMessage,
        string? ModelId, string? Installed, string? Required, ProviderDriverKind? Driver);
    private readonly LinkedList<ProviderStatusDismissal> _providerBannerDismissals = new();
    private long _providerCompatibilityObservation;

    private static ProviderStatusDismissal DismissalFor(ComposerProviderStatusNotice notice) =>
        new(notice.InstanceId, notice.Authenticated, notice.Message, notice.CompatibilityModelId,
            notice.InstalledVersion, notice.RequiredVersion, notice.CompatibilityDriver);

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
        ComposerProviderStatusNotice notice;
        if (selection.Driver == ProviderDriverKind.Claude &&
            Settings.GetLocalClaudePublicDiagnostic(selection.InstanceId) is { } status)
            notice = new(status.Detail, selection.InstanceId, status.Authenticated, project.Id, thread.ThreadId, ComposerDraftVisit, side);
        else if (!side && selection.Driver == ProviderDriverKind.Claude &&
            Settings.FindLocalClaudeSetupTarget(selection.InstanceId) is { } setup &&
            Providers.Where(provider => provider.InstanceId == selection.InstanceId).Take(2).ToArray()
                is [var registered] && ReferenceEquals(registered, setup.Instance) &&
            CanShowModelCompatibilityInProject(project.Id, selection.InstanceId))
            notice = new(setup.Health == ProviderHealth.Missing ? "未检测到 Claude CLI，请检查提供方设置。"
                : "Claude CLI 尚未登录，请检查提供方设置。", selection.InstanceId, false,
                project.Id, thread.ThreadId, ComposerDraftVisit, false,
                CompatibilityObservation: _providerCompatibilityObservation) { SetupTarget = setup };
        else if (Settings.GetLocalModelCompatibility(selection.InstanceId, selection.Driver, selection.ModelId) is { } compatibility &&
            CanShowModelCompatibilityInProject(project.Id, selection.InstanceId))
            notice = new(selection.Driver == ProviderDriverKind.Codex
                ? "当前模型需要新版 Codex CLI（已安装 v{0}，最低 v{1}）。"
                : "当前模型需要新版 Claude CLI（已安装 v{0}，最低 v{1}）。", selection.InstanceId, true,
                project.Id, thread.ThreadId, ComposerDraftVisit, side, selection.ModelId, compatibility.Installed,
                compatibility.Required, _providerCompatibilityObservation, selection.Driver);
        else return null;
        return _providerBannerDismissals.Contains(DismissalFor(notice)) ? null : notice;
    }

    private bool CanShowModelCompatibilityInProject(string projectId, string instanceId)
    {
        try { return !IsProjectProviderDisabled(projectId, instanceId); }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return false; }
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
        // A delayed command belongs to the observed compatibility receipt;
        // it cannot dismiss a renewed warning after policy was removed.
        _providerCompatibilityObservation++;
        for (var node = _providerBannerDismissals.First; node is not null;)
        {
            var next = node.Next;
            var current = updated.FirstOrDefault(provider => provider.InstanceId == node.Value.Instance);
            var previous = Providers.FirstOrDefault(provider => provider.InstanceId == node.Value.Instance);
            if (current is null || !string.IsNullOrEmpty(current.Configuration?.RemoteHost) ||
                previous is null || previous.Driver != current.Driver || previous.Configuration != current.Configuration ||
                (node.Value.ModelId is { } model
                    ? node.Value.Driver != current.Driver ||
                      Settings.GetLocalModelCompatibility(node.Value.Instance, current.Driver, model) is not { } compatibility ||
                      compatibility.Installed != node.Value.Installed || compatibility.Required != node.Value.Required
                    : current.Driver != ProviderDriverKind.Claude))
                _providerBannerDismissals.Remove(node);
            node = next;
        }
    }

    [RelayCommand]
    private void DismissComposerProviderStatus(ComposerProviderStatusNotice? notice)
    {
        if (notice is null || CurrentProviderStatusNotice(notice.IsSide) != notice) return;
        if (_providerBannerDismissals.Count == RememberedProviderDismissals) _providerBannerDismissals.RemoveFirst();
        _providerBannerDismissals.AddLast(DismissalFor(notice));
        RefreshComposerProviderStatus();
    }
}
