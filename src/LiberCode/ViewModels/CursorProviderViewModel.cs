using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    [ObservableProperty] private Uri? _providerAuthorizationUrl;

    public bool IsCursorSdk => !IsRemoteProvider && Driver == ProviderDriverKind.Cursor && ProviderLoginOption?.Id == "sdk";
    public bool ShowCursorSdkInstall => IsCursorSdk && !_providerSetup.HasCursorSdk;
    public bool ShowProviderBrowserLogin => ProviderAuthorizationUrl is not null;

    partial void OnProviderAuthorizationUrlChanged(Uri? value) => OnPropertyChanged(nameof(ShowProviderBrowserLogin));

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task InstallCursorSdkAsync(CancellationToken ct)
    {
        ProviderFeedback = UiText.T("正在安装 Cursor SDK…");
        try
        {
            await _providerSetup.InstallCursorSdkAsync(ct);
            OnPropertyChanged(nameof(ShowCursorSdkInstall));
            if (!ct.IsCancellationRequested && IsProviderInstanceOpen && IsCursorSdk)
                await DetectProviderAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (CursorSdkRuntimeException error)
        {
            ProviderFeedback = CursorSdkRuntimeFeedback(error);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or Win32Exception
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            ProviderFeedback = UiText.T("无法安装 Cursor SDK。请检查 Node.js、npm 和网络。") + " " + ex.Message;
        }
    }

    private async Task SignInCursorSdkAsync(ProviderInstanceInfo instance, CancellationToken ct)
    {
        ProviderAuthorizationUrl = null;
        ProviderFeedback = UiText.T("正在获取 Cursor 登录链接…");
        try
        {
            var signedIn = await _providerSetup.LoginCursorSdkAsync(LiberCode.Providers.ProviderSetup.OwnedCredentialId(instance), instance.DisplayName, url =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (ct.IsCancellationRequested || !IsProviderInstanceOpen || !IsCursorSdk) return;
                    ProviderAuthorizationUrl = url;
                    ProviderFeedback = UiText.T("在浏览器完成 Cursor 登录，状态将自动更新。");
                }), ct, instance.Configuration);
            if (!ct.IsCancellationRequested && IsProviderInstanceOpen && IsCursorSdk)
            {
                if (signedIn) await DetectProviderAsync();
                else ProviderFeedback = UiText.T("Cursor 登录未完成，请重试。");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (CursorSdkRuntimeException error)
        {
            if (IsProviderInstanceOpen) ProviderFeedback = CursorSdkRuntimeFeedback(error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException
            or HttpRequestException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (IsProviderInstanceOpen) ProviderFeedback = UiText.T("Cursor 登录未完成，请重试。");
        }
        finally { ProviderAuthorizationUrl = null; }
    }

    private static string CursorSdkRuntimeFeedback(CursorSdkRuntimeException error) => UiText.T(error.Problem switch
    {
        CursorSdkRuntimeProblem.Missing => "未找到 Node.js。Cursor SDK 需要 Node.js 22.13 或更高版本。",
        CursorSdkRuntimeProblem.BelowMinimum => "当前 Node.js 版本过低。请升级到 22.13 或更高版本后再试。",
        _ => "无法确认 Node.js 版本。请检查 Node.js 安装后重试。"
    });

    [RelayCommand]
    private void OpenProviderSignInPage()
    {
        if (ProviderAuthorizationUrl is { } link)
            TryOpenProviderAction(() => Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true }));
    }
}
