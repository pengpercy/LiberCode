using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    public bool IsManagedCodex => !IsRemoteProvider && Driver == ProviderDriverKind.Codex && ProviderLoginOption?.Id == "managed";
    public bool CanDisconnectProviderAccount => _draftDetection?.Health == ProviderHealth.Ready
        && (IsManagedCodex || IsCursorSdk && ProviderSecret.Length == 0);

    private async Task SignInManagedCodexAsync(ProviderInstanceInfo instance, CancellationToken ct)
    {
        ProviderAuthorizationUrl = null;
        ProviderFeedback = UiText.T("正在获取 ChatGPT 登录链接…");
        try
        {
            var signedIn = await _providerSetup.LoginCodexAccountAsync(instance, url =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (ct.IsCancellationRequested || !IsProviderInstanceOpen || !IsManagedCodex) return;
                    ProviderAuthorizationUrl = url;
                    ProviderFeedback = UiText.T("在浏览器完成 ChatGPT 登录，状态将自动更新。");
                }), ct);
            if (!ct.IsCancellationRequested && IsProviderInstanceOpen && IsManagedCodex)
            {
                if (signedIn) await DetectProviderAsync();
                else ProviderFeedback = UiText.T("ChatGPT 登录未完成，请重试。");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (IsProviderInstanceOpen) ProviderFeedback = UiText.T("ChatGPT 登录未完成，请重试。");
        }
        finally { ProviderAuthorizationUrl = null; }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task DisconnectProviderAccountAsync(CancellationToken ct)
    {
        if (!CanDisconnectProviderAccount || SelectedProvider is not { } selected) return;
        try
        {
            var instance = ReadProviderDraft(selected.Instance);
            if (IsCursorSdk) _providerSetup.LogoutCursorSdk(ProviderSetup.OwnedCredentialId(instance));
            else if (!await _providerSetup.LogoutCodexAccountAsync(instance, ct))
            {
                ProviderFeedback = UiText.T("无法退出此提供方账号。");
                return;
            }
            if (IsProviderInstanceOpen) await DetectProviderAsync();
            if (!IsNewProvider) _ = RefreshProviderStatusesAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (IsProviderInstanceOpen) ProviderFeedback = UiText.T("无法退出此提供方账号。");
        }
    }
}
