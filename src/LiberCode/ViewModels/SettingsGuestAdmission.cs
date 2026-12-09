using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;
using LiberCode.Core.Sync;
using Microsoft.Data.Sqlite;

namespace LiberCode.ViewModels;

public sealed partial class DevicePairingSettings
{
    private Func<GuestThreadScope, LocalGuestProjectAccess?>? _readProjectAccess;
    private Func<GuestThreadScope, LocalGuestProjectAccess, bool, LocalGuestProjectAccess?>? _writeProjectAccess;
    private GuestThreadScope? _displayedPolicyScope;
    private LocalGuestProjectAccess? _displayedPolicy;
    private bool _guestPolicyPanelOpen;

    [ObservableProperty] private bool _hasGuestProjectTarget;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanStartGuestShare))] private bool _guestProjectEnabled;

    public bool CanStartGuestShare => GuestProjectEnabled && Approved;
    [ObservableProperty] private string _guestProjectLabel = "";
    [ObservableProperty] private string _guestProjectFeedback = "";

    internal void EnterGuestPolicy()
    {
        _guestPolicyPanelOpen = true;
        ResetGuestProjectPresentation();
    }

    private void LeaveGuestPolicy()
    {
        _guestPolicyPanelOpen = false;
        _displayedPolicyScope = null;
        _displayedPolicy = null;
        HasGuestProjectTarget = GuestProjectEnabled = false;
        GuestProjectLabel = GuestProjectFeedback = "";
    }

    internal void RefreshGuestProjectAccess()
    {
        var selection = _current?.Invoke();
        var scope = selection?.Scope;
        _displayedPolicyScope = scope;
        _displayedPolicy = scope is null ? null : ReadProjectAccess(scope);
        HasGuestProjectTarget = _displayedPolicy is not null;
        GuestProjectLabel = HasGuestProjectTarget ? selection?.Project ?? "" : "";
        GuestProjectEnabled = _displayedPolicy is { Enabled: true, Revision: not null };
    }

    [RelayCommand]
    private Task EnableGuestProjectAsync() => SetGuestProjectAsync(true);

    [RelayCommand]
    private Task DisableGuestProjectAsync() => SetGuestProjectAsync(false);

    private async Task SetGuestProjectAsync(bool enabled)
    {
        var scope = _displayedPolicyScope;
        var expected = _displayedPolicy;
        if (_lifetime.IsCancellationRequested || _current?.Invoke()?.Scope != scope ||
            scope is null || expected is null || _writeProjectAccess is null)
            return;

        LocalGuestProjectAccess? written;
        try { written = _writeProjectAccess(scope, expected, enabled); }
        catch (SqliteException) { written = null; }
        ClearReview();
        RefreshGuestProjectAccess();
        GuestProjectFeedback = UiText.T(written is null
            ? "项目权限已变化，未修改。"
            : enabled ? "该项目已允许创建单会话只读邀请。" : "该项目已关闭访客共享。");

        if (written is { Enabled: false } && _hosted is { } active && active.Scope.ProjectId == scope.ProjectId)
            await StopSharingAsync("项目权限已关闭，共享已撤销。");
    }

    private LocalGuestProjectAccess? ReadProjectAccess(GuestThreadScope scope)
    {
        try { return _readProjectAccess?.Invoke(scope); }
        catch (SqliteException) { return null; }
    }

    private void ResetGuestProjectPresentation()
    {
        GuestProjectFeedback = "";
        if (_guestPolicyPanelOpen) RefreshGuestProjectAccess();
    }
}
