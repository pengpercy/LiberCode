using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool OwnsComposerProviderSetup(ComposerProviderStatusNotice notice) =>
        IsConversationWindowForeground && !IsSettingsOpen && !IsOverlayOpen && !IsModelPickerOpen &&
        !IsComposerMenuOpen && !IsCitationCommentOpen && !HasPendingPreviewAction && !HasProviderQuestion &&
        !IsActiveThreadRunning && !IsActiveThreadSettling && !IsThreadFindOpen && !IsEditingQueuedPrompt &&
        !IsBrowsingComposerHistory && !IsSavingCurrentComposerQueue && !IsAttachmentImporting && !IsComposerMediaActive &&
        OwnsComposerProviderSetupSource(notice);

    // Opening Settings legitimately loses foreground. The one-shot list
    // focus still belongs to the exact unchanged source conversation/status.
    private bool OwnsComposerProviderSetupSource(ComposerProviderStatusNotice notice) =>
        !notice.IsSide && notice.SetupTarget is { } target && !IsStaticPreview && !IsImportedPreview && !IsScheduledWorker &&
        !IsOrchestrationClosing && !IsViewingNativeAgent &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && ActiveThread is { } thread &&
        project.Id == notice.ProjectId && thread.ThreadId == notice.ThreadId &&
        ComposerDraftVisit == notice.Visit && ComposerContextId == notice.ThreadId &&
        CurrentProviderStatusNotice(side: false) is { } current && current == notice &&
        ReferenceEquals(current.SetupTarget, target);

    internal bool OpenOwnedComposerProviderSetup(ComposerProviderStatusNotice notice, Func<bool> ownsVisual)
    {
        bool Owns() => ownsVisual() && OwnsComposerProviderSetup(notice);
        if (notice.SetupTarget is not { } target || !Owns()) return false;
        if (!Settings.PrepareLocalProviderSetupList(target, Owns, () => OwnsComposerProviderSetupSource(notice)) || !Owns())
        {
            Settings.CancelLocalProviderSetupList();
            return false;
        }
        IsSettingsOpen = true;
        return true;
    }
}

public sealed partial class SettingsViewModel
{
    // List-only presentation. Opening the provider form implicitly reads
    // credentials and probes the executable, so this route never opens it.
    internal sealed record LocalProviderSetupListTarget(SettingsProvider Row, long Page, long List, Func<bool> OwnsSource);
    private LocalProviderSetupListTarget? _localProviderSetupList;

    internal SettingsProvider? FindLocalClaudeSetupTarget(string instanceId)
    {
        var exact = _allProviders.Where(row => row.Instance.InstanceId == instanceId).Take(2).ToArray();
        if (exact is not [var target] || target.Instance.Driver != ProviderDriverKind.Claude ||
            !string.IsNullOrEmpty(target.Instance.Configuration?.RemoteHost) || target.Instance.IsAuthenticated ||
            target.Health is not (ProviderHealth.Missing or ProviderHealth.SignedOut) ||
            target.Instance.IsAvailable != (target.Health == ProviderHealth.SignedOut)) return null;
        return target;
    }

    private bool ProviderSetupListEditorOpen => IsProviderInstanceOpen || IsAddProviderOpen || IsAddEnvironmentOpen || IsResetConfirmOpen;

    internal bool PrepareLocalProviderSetupList(SettingsProvider target, Func<bool> ownsSource, Func<bool> ownsAfterOpen)
    {
        CancelLocalProviderSetupList();
        if (!ownsSource() || ProviderSetupListEditorOpen || !VisibleProviderListIsCurrent ||
            !ReferenceEquals(FindLocalClaudeSetupTarget(target.Instance.InstanceId), target) ||
            ProviderDevices.Where(device => device.Host.Length == 0).Take(2).ToArray() is not [var local]) return false;
        var priorFilter = ProviderDeviceFilter;
        var listRevision = _visibleProviderListRevision;
        var pageRevision = _providerPageRevision + (SelectedPage?.IsProviderSection == true ? 0 : 1);
        OpenPage("Providers");
        if (!OwnsPage() || !ReferenceEquals(priorFilter, ProviderDeviceFilter) || _visibleProviderListRevision != listRevision)
            return false;
        var changedFilter = !Equals(local, ProviderDeviceFilter);
        ProviderDeviceFilter = local;
        if (!OwnsPage() || !Equals(ProviderDeviceFilter, local) ||
            _visibleProviderListRevision != listRevision + (changedFilter ? 1 : 0) ||
            VisibleProviders.Count(row => ReferenceEquals(row, target)) != 1) return false;
        _localProviderSetupList = new(target, _providerPageRevision, _visibleProviderListRevision, ownsAfterOpen);
        return true;

        bool OwnsPage() => ownsSource() && !ProviderSetupListEditorOpen && SelectedPage?.IsProviderSection == true &&
            _providerPageRevision == pageRevision && VisibleProviderListIsCurrent &&
            ReferenceEquals(FindLocalClaudeSetupTarget(target.Instance.InstanceId), target) &&
            ProviderDevices.Count(device => device.Host.Length == 0) == 1 &&
            ProviderDevices.Any(device => ReferenceEquals(device, local));
    }

    internal bool OwnsLocalProviderSetupList(LocalProviderSetupListTarget target) =>
        target.OwnsSource() && !ProviderSetupListEditorOpen && SelectedPage?.IsProviderSection == true &&
        _providerPageRevision == target.Page && _visibleProviderListRevision == target.List && VisibleProviderListIsCurrent &&
        ProviderDeviceFilter?.Host == "" && ReferenceEquals(FindLocalClaudeSetupTarget(target.Row.Instance.InstanceId), target.Row) &&
        VisibleProviders.Count(row => ReferenceEquals(row, target.Row)) == 1;

    internal LocalProviderSetupListTarget? TakeLocalProviderSetupList()
    {
        var target = _localProviderSetupList;
        _localProviderSetupList = null;
        // Keep an invalid requested receipt distinct from ordinary settings
        // opening: the view must not steal a newer page's focus.
        return target;
    }

    internal void CancelLocalProviderSetupList() => _localProviderSetupList = null;
}
