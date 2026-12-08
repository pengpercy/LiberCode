using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ConversationCheckpoint _conversationCheckpoints = new();
    private bool _previewingGitCheckpoint;

    private async Task<string?> BindCheckpointCheckoutAsync(string directory, CancellationToken token)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(2));
        try { return await _conversationCheckpoints.BindCheckoutAsync(directory, time.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    private async Task<GitTurnCheckpoint?> CaptureSettledCheckpointAsync(
        (string Directory, string Binding) target, string threadId, string runId, string turnId)
    {
        // Capture is optional and bounded; it cannot hold the confirmed reply
        // indefinitely or turn a successful native response into a failure.
        using var time = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        time.CancelAfter(TimeSpan.FromSeconds(3));
        try { return await _conversationCheckpoints.CaptureAsync(target.Directory, target.Binding, threadId, runId, turnId, time.Token); }
        catch (OperationCanceledException) when (time.IsCancellationRequested) { return null; }
    }

    internal async Task PreviewGitCheckpointAsync(ChatTurnViewModel item)
    {
        if (_previewingGitCheckpoint || IsStaticPreview || IsOrchestrationClosing ||
            !item.HasGitCheckpoint || !ActiveTurns.Contains(item) || ActiveThread is not { } active ||
            _liveRuns.ContainsKey(active.ThreadId) || _engine.GetThread(active.ThreadId) is not { } thread ||
            item.Record.Execution is not { } execution)
            return;

        var workspace = CaptureThreadWorkspaceTarget(thread);
        if (workspace.Host is not null || workspace.Path is not { } directory) return;
        _previewingGitCheckpoint = true;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        time.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var admission = RequireExecutionRoute(thread, execution.Selection);
            var provider = ProjectProvider(admission.Provider, admission.Project, directory);
            if (provider.Driver != ProviderDriverKind.Codex || provider.Configuration is { RemoteHost.Length: > 0 }) return;
            var secret = _providerSecrets.Read(provider.InstanceId);
            if (provider.Configuration is { } config && ProviderSetup.Validate(provider.Driver, config, secret) is not null) return;
            // Resolve local launch metadata solely to identify the current
            // scope. Do not start or contact the provider from the preview.
            var launch = _providerSetup.CreateLaunch(provider, secret);
            if (launch is null || launch.Remote is not null || !IsStillCurrent()) return;
            RequireExecutionRoute(thread, execution.Selection, admission.Route);
            var preview = await _conversationCheckpoints.PreviewAsync(thread, item.Record.TurnId, directory,
                ProviderSessionScope(provider, launch, directory, secret), time.Token);
            if (!IsStillCurrent() || secret != _providerSecrets.Read(provider.InstanceId)) return;
            RequireExecutionRoute(thread, execution.Selection, admission.Route);
            AttachmentFeedback = preview.Status switch
            {
                GitRollbackPreflightStatus.Ready or GitRollbackPreflightStatus.AlreadyAtCheckpoint
                    => TimelineWorkText.Format("Git 检查点（只读）：{0}，当前 {1}，检查点 {2}。未更改文件、分支或会话。",
                        preview.Branch!, preview.Tip![..12], preview.Checkpoint![..12]),
                GitRollbackPreflightStatus.DirtyCheckout
                    => UiText.T("工作区存在未提交的更改，未预览 Git 检查点。"),
                _ => UiText.T("无法核验此 Git 检查点，未更改工作区或会话。")
            };
        }
        catch (OperationCanceledException) when (time.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (IsStillCurrent()) AttachmentFeedback = UiText.T("无法核验此 Git 检查点，未更改工作区或会话。");
        }
        finally { _previewingGitCheckpoint = false; }

        bool IsStillCurrent() => ActiveThread?.ThreadId == thread.ThreadId &&
            ActiveTurns.Contains(item) && !_liveRuns.ContainsKey(thread.ThreadId) &&
            CaptureThreadWorkspaceTarget(thread) == workspace;
    }
}
