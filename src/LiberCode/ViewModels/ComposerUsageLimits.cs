using LiberCode.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _composerUsageRead;
    [ObservableProperty] private bool _showComposerUsage;
    [ObservableProperty] private string _composerUsageSummary = "";
    [ObservableProperty] private IReadOnlyList<AccountUsageWindowRow> _composerUsageRows = [];

    private bool CanReadComposerUsage => !IsStaticPreview && !IsScheduledWorker && !IsImportedPreview &&
        CurrentProject?.IsRemote != true && SelectedProvider is { } provider && ProviderSetup.SupportsAccountUsage(provider) &&
        (CurrentProject is not { } project || !IsProjectProviderDisabled(project.Id, provider.InstanceId)) &&
        Attachments.Count == 0 && ReplyDraft is null && !HasProviderQuestion && !IsEditingQueuedPrompt;

    private bool TryHandleUsageLimitsCommand(string prompt)
    {
        if (!prompt.Trim().Equals("/usage-limits", StringComparison.OrdinalIgnoreCase)) return false;
        if (CanReadComposerUsage) OpenComposerUsage("");
        else AttachmentFeedback = UiText.T("当前无法读取用量限制，草稿已保留。");
        return true;
    }

    private void OpenComposerUsage(string remainingDraft)
    {
        if (SelectedProvider is not { } provider || !CanReadComposerUsage) return;
        DismissComposerSuggestions();
        DismissComposerUsage();
        ComposerText = remainingDraft;
        AttachmentFeedback = "";
        ShowComposerUsage = true;
        ComposerUsageSummary = UiText.T("正在读取所选账户的用量窗口…");
        _ = ReadComposerUsageAsync(provider);
    }

    [RelayCommand]
    private void DismissComposerUsage()
    {
        _composerUsageRead?.Cancel();
        _composerUsageRead = null;
        ShowComposerUsage = false;
        ComposerUsageRows = [];
        ComposerUsageSummary = "";
    }

    private async Task ReadComposerUsageAsync(ProviderInstanceInfo provider)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _composerUsageRead = request;
        var token = request.Token;
        try
        {
            var result = await Task.Run(() => _providerSetup.ReadAccountUsageAsync(provider, token), token);
            if (token.IsCancellationRequested || SelectedProvider != provider) return;
            if (result is { Status: AccountUsageReadStatus.Ready, ObservedAt: { } at, Windows: { } windows })
            {
                ComposerUsageSummary = TimelineWorkText.Format("账户 {0} · 读取于 {1:g}。不是实时余额。",
                    result.AccountLabel ?? UiText.T("未提供"), at.ToLocalTime());
                ComposerUsageRows = windows.Select(window => SettingsViewModel.FormatAccountWindow(window, at)).ToArray();
            }
            else ComposerUsageSummary = SettingsViewModel.AccountUsageError(result.Status);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) ComposerUsageSummary = UiText.T("无法读取所选账户的用量。请重试。");
        }
        finally
        {
            if (ReferenceEquals(_composerUsageRead, request)) _composerUsageRead = null;
        }
    }
}
