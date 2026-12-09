using System.Globalization;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Sync;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    public DevicePairingSettings DevicePairing { get; } = new();
}

public sealed partial class DevicePairingSettings : ViewModelBase
{
    private sealed record Target(GuestThreadScope Scope, string Title, string Project, string Registration);
    private sealed class Hosted(ReadOnlyDevicePairing pairing, LoopbackReadOnlySyncServer server,
        GuestThreadScope scope, string guest)
    {
        public ReadOnlyDevicePairing Pairing { get; } = pairing;
        public LoopbackReadOnlySyncServer Server { get; } = server;
        public GuestThreadScope Scope { get; } = scope;
        public string Guest { get; } = guest;
    }

    private const string InviteVersion = "lc-local-1";
    public const int ExcerptLimit = 8_000;
    private Func<(GuestThreadScope Scope, string Title, string Project)?>? _current;
    private Func<GuestThreadScope, string?>? _registration;
    private CancellationToken _lifetime;
    private Target? _review;
    private Hosted? _hosted;
    private LoopbackReadOnlySyncClient? _guest;
    private DispatcherTimer? _timer;
    private long _visit;

    [ObservableProperty] private string _device = "";
    [ObservableProperty] private string _excerpt = "";
    [ObservableProperty] private string _reviewLabel = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanStartGuestShare))] private bool _approved;
    [ObservableProperty] private bool _reviewing;
    [ObservableProperty] private bool _sharing;
    [ObservableProperty] private string _invitation = "";
    [ObservableProperty] private bool _invitationVisible;
    [ObservableProperty] private string _shareStatus = "";
    [ObservableProperty] private string _guestInviteInput = "";
    [ObservableProperty] private string _guestStatus = "";
    [ObservableProperty] private string _receivedExcerpt = "";
    [ObservableProperty] private bool _guestBusy;
    [ObservableProperty] private bool _canReconnect;

    internal void Initialize(Func<(GuestThreadScope, string, string)?> current,
        Func<GuestThreadScope, string?> registration,
        Func<GuestThreadScope, LocalGuestProjectAccess?> readProjectAccess,
        Func<GuestThreadScope, LocalGuestProjectAccess, bool, LocalGuestProjectAccess?> writeProjectAccess,
        CancellationToken lifetime)
    {
        _current = current;
        _registration = registration;
        _readProjectAccess = readProjectAccess;
        _writeProjectAccess = writeProjectAccess;
        _lifetime = lifetime;
        lifetime.Register(() => Dispatcher.UIThread.Post(StopForShutdown));
    }

    [RelayCommand]
    private void Review()
    {
        ClearReview();
        RefreshGuestProjectAccess();
        var selected = _current?.Invoke();
        if (_lifetime.IsCancellationRequested || _hosted is not null || selected is not { } selection ||
            ReadRegistration(selection.Scope) is not { } path)
        {
            ShareStatus = UiText.T("请先打开一个已保存的本机会话。");
            return;
        }

        _review = new(selection.Scope, selection.Title, selection.Project, path);
        ReviewLabel = selection.Project + " · " + selection.Title;
        Reviewing = true;
        ShareStatus = "";
    }

    partial void OnDeviceChanged(string value) => Approved = false;
    partial void OnExcerptChanged(string value)
    {
        Approved = false;
        ResetOfflineExport();
    }

    [RelayCommand]
    private void CancelReview()
    {
        ClearReview();
        ShareStatus = "";
    }

    [RelayCommand]
    private async Task StartSharingAsync()
    {
        var target = _review;
        var registered = _current?.Invoke();
        if (!Approved || _lifetime.IsCancellationRequested || _hosted is not null ||
            target is null || registered?.Scope != target.Scope ||
            ReadRegistration(target.Scope) != target.Registration)
        {
            ClearReview();
            ShareStatus = UiText.T("未共享：会话或批准状态已变化。");
            return;
        }

        var access = ReadProjectAccess(target.Scope);
        if (!GuestProjectEnabled || access is not { Enabled: true, Revision: not null } ||
            access.RegisteredLocation != target.Registration || access != _displayedPolicy)
        {
            ClearReview();
            RefreshGuestProjectAccess();
            ShareStatus = UiText.T("未共享：当前项目未允许访客或权限已变化。");
            return;
        }

        var excerpt = Excerpt;
        var guest = Device;
        if (string.IsNullOrWhiteSpace(excerpt) || excerpt.Length > ExcerptLimit || !ValidId(guest))
        {
            ShareStatus = UiText.T("请输入有效的设备标识和要共享的正文。");
            return;
        }

        var pairing = new ReadOnlyDevicePairing(scope => scope == target.Scope &&
            !_lifetime.IsCancellationRequested && ReadProjectAccess(scope) == access);
        var challenge = pairing.Begin(guest, target.Scope);
        if (challenge is null)
        {
            ShareStatus = UiText.T("无法生成配对邀请。");
            return;
        }

        LoopbackReadOnlySyncServer? server = null;
        try
        {
            server = LoopbackReadOnlySyncServer.Start(new(target.Scope, [new("excerpt", excerpt)]),
                pairing.Authorize, enabled: true, redeem: (id, scope, proof) => pairing.Redeem(id, scope, proof)?.Secret);
            if (server is null || _lifetime.IsCancellationRequested)
            {
                pairing.Revoke(guest, target.Scope);
                ShareStatus = UiText.T("无法启动本机共享。");
                if (server is not null) await server.DisposeAsync();
                return;
            }

            _hosted = new(pairing, server, target.Scope, guest);
            Sharing = true;
            Invitation = string.Join('|', InviteVersion, server.Endpoint.Port.ToString(CultureInfo.InvariantCulture),
                server.Endpoint.CertificateSha256, guest, target.Scope.EnvironmentId,
                target.Scope.ProjectId, target.Scope.ThreadId, challenge.Secret);
            InvitationVisible = true;
            ClearReview();
            RefreshHostedState();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += OnTimer;
            _timer.Start();
        }
        catch (Exception ex) when (ex is SocketException or IOException or CryptographicException or InvalidOperationException)
        {
            pairing.Revoke(guest, target.Scope);
            _hosted = null;
            Sharing = false;
            ClearInvitation();
            ShareStatus = UiText.T("无法启动本机共享。");
            if (server is not null) await server.DisposeAsync();
        }
    }

    [RelayCommand]
    private Task RevokeSharingAsync() => StopSharingAsync("共享已撤销。");

    private async Task StopSharingAsync(string message)
    {
        if (_hosted is not { } hosted) return;
        // Revoke first, even if teardown of an already established connection takes time.
        hosted.Pairing.Revoke(hosted.Guest, hosted.Scope);
        _hosted = null;
        if (_timer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnTimer;
            _timer = null;
        }
        ClearInvitation();
        Sharing = false;
        ShareStatus = UiText.T(message);
        await hosted.Server.DisposeAsync();
    }

    private async void StopForShutdown()
    {
        Leave();
        await StopSharingAsync("共享已撤销。");
    }

    private void OnTimer(object? sender, EventArgs args) => RefreshHostedState();

    private void RefreshHostedState()
    {
        if (_hosted is not { } hosted) return;
        var state = hosted.Pairing.List().SingleOrDefault();
        if (state is null)
        {
            _ = StopSharingAsync("共享已到期或会话不再可用。");
            return;
        }

        if (!state.IsPending) ClearInvitation();
        ShareStatus = hosted.Guest + " · " +
            UiText.T(state.IsPending ? "等待本机配对，截止时间" : "只读授权截止时间") + " " +
            state.ExpiresAt.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
    }

    [RelayCommand]
    private async Task AcceptInviteAsync()
    {
        if (GuestBusy || _lifetime.IsCancellationRequested) return;
        ForgetGuest();
        var raw = GuestInviteInput;
        GuestInviteInput = "";
        if (!TryReadInvite(raw, out var endpoint, out var id, out var scope, out var proof))
        {
            GuestStatus = UiText.T("本机配对邀请无效。");
            return;
        }

        var visit = _visit;
        GuestBusy = true;
        try
        {
            var credential = await LoopbackReadOnlySyncClient.RedeemAsync(endpoint, id, scope, proof, _lifetime);
            if (visit != _visit || _lifetime.IsCancellationRequested) return;
            if (credential is null)
            {
                GuestStatus = UiText.T("配对邀请无效、已使用或已过期。");
                return;
            }
            _guest = new(endpoint, id, scope, credential);
            CanReconnect = true;
            await ReadGuestAsync(visit);
        }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            if (visit == _visit) GuestStatus = UiText.T("无法验证本机共享连接。");
        }
        finally { if (visit == _visit) GuestBusy = false; }
    }

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        if (GuestBusy || _guest is null || _lifetime.IsCancellationRequested) return;
        var visit = _visit;
        GuestBusy = true;
        ReceivedExcerpt = "";
        try { await ReadGuestAsync(visit); }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            // Do not display a stale snapshot after disconnect. An explicit retry must authenticate again.
            if (visit == _visit) GuestStatus = UiText.T("无法验证本机共享连接。");
        }
        finally { if (visit == _visit) GuestBusy = false; }
    }

    private async Task ReadGuestAsync(long visit)
    {
        if (_guest is not { } guest) return;
        var result = await guest.PullAsync(_lifetime);
        if (visit != _visit || _lifetime.IsCancellationRequested) return;
        if (result is not (LoopbackSyncStatus.Snapshot or LoopbackSyncStatus.Replay) ||
            guest.Projection?.Rows.GetValueOrDefault("excerpt") is not { } excerpt || excerpt.Length > ExcerptLimit)
        {
            ForgetGuest();
            GuestStatus = UiText.T("只读授权已失效。");
            return;
        }

        ReceivedExcerpt = excerpt;
        GuestStatus = UiText.T("已连接，只读。");
    }

    [RelayCommand]
    private void ForgetGuest()
    {
        ++_visit;
        _guest = null;
        CanReconnect = false;
        GuestBusy = false;
        ReceivedExcerpt = "";
        GuestStatus = "";
    }

    internal void Leave()
    {
        LeaveGuestPolicy();
        ClearReview();
        ClearInvitation();
        GuestInviteInput = "";
        ForgetGuest();
    }

    internal void ScopeChanged()
    {
        ClearReview();
        ResetGuestProjectPresentation();
    }

    private string? ReadRegistration(GuestThreadScope scope)
    {
        try { return _registration?.Invoke(scope); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    private void ClearInvitation() { InvitationVisible = false; Invitation = ""; }
    private void ClearReview() { ResetOfflineExport(); _review = null; Reviewing = false; ReviewLabel = ""; Approved = false; Device = ""; Excerpt = ""; }
    private static bool IsConnectionFailure(Exception ex) =>
        ex is SocketException or IOException or AuthenticationException or ArgumentException or OperationCanceledException;
    private static bool ValidId(string id) => id.Length is > 0 and <= 160 && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':');
    private static bool Hex64(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    private static bool TryReadInvite(string input, out LoopbackSyncEndpoint endpoint, out string id,
        out GuestThreadScope scope, out string proof)
    {
        endpoint = null!;
        id = proof = "";
        scope = null!;
        if (input.Length is < 1 or > 900) return false;
        var data = input.Split('|', 9);
        if (data is not [InviteVersion, var port, var pin, var guest, ReadOnlyDevicePairing.LocalEnvironmentId,
                var project, var thread, var challenge] ||
            !int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number is < 1 or > 65535 || !Hex64(pin) || !Hex64(challenge) ||
            !ValidId(guest) || !ValidId(project) || !ValidId(thread)) return false;
        endpoint = new(number, pin);
        id = guest;
        scope = new(ReadOnlyDevicePairing.LocalEnvironmentId, project, thread);
        proof = challenge;
        return true;
    }
}
