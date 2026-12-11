using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

/// <summary>An informational offer attached to one visit of one proven native context.</summary>
public sealed record ClaudeResumeContextOffer(string ThreadId, string ProviderInstanceId, string Scope,
    ClaudeContextSnapshot Snapshot, long Visit);

public sealed partial class MainWindowViewModel
{
    private ClaudeResumeContextOffer? _claudeResumeContext;
    private ClaudeResumeContextOffer? _pendingClaudeCompaction;
    public ClaudeResumeContextOffer? PendingClaudeCompaction => _pendingClaudeCompaction;
    public bool HasPendingClaudeCompaction => _pendingClaudeCompaction is not null;
    public bool CanReviewClaudeCompaction => _claudeResumeContext is not null && !HasPendingClaudeCompaction;
    private readonly Dictionary<string, (string Provider, string Scope, string Session)> _keptClaudeHistory =
        new(StringComparer.Ordinal);

    public ClaudeResumeContextOffer? ClaudeResumeCompaction => _claudeResumeContext;
    public bool HasClaudeResumeCompactionOffer => _claudeResumeContext is not null;

    private void ObserveClaudeResumeContext()
    {
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ActiveThread) or nameof(SelectedProvider) or nameof(SelectedModel) or
                nameof(Providers) or nameof(SessionProviders) or nameof(PendingHandoff) or nameof(HasFreshComposerContext) or
                nameof(IsActiveThreadRunning) or nameof(IsActiveThreadStopping) or nameof(IsActiveThreadSettling) or
                nameof(HasProviderQuestion) or nameof(HasPendingPreviewAction) or nameof(IsEditingQueuedPrompt) or
                nameof(HasQueuedPrompts) or nameof(IsMultiModel) or nameof(ComposerText) or nameof(IsOverlayOpen))
                RefreshClaudeResumeContext();
        };
        RefreshClaudeResumeContext();
    }

    private void RefreshClaudeResumeContext()
    {
        var current = ReadClaudeResumeContext();
        if (_claudeResumeContext == current) return;
        _claudeResumeContext = current;
        if (_pendingClaudeCompaction is not null && _pendingClaudeCompaction != current)
            SetPendingClaudeCompaction(null);
        OnPropertyChanged(nameof(ClaudeResumeCompaction));
        OnPropertyChanged(nameof(HasClaudeResumeCompactionOffer));
        OnPropertyChanged(nameof(CanReviewClaudeCompaction));
    }

    private void SetPendingClaudeCompaction(ClaudeResumeContextOffer? offer)
    {
        _pendingClaudeCompaction = offer;
        OnPropertyChanged(nameof(PendingClaudeCompaction));
        OnPropertyChanged(nameof(HasPendingClaudeCompaction));
        OnPropertyChanged(nameof(CanReviewClaudeCompaction));
    }

    [RelayCommand]
    private void ReviewCompactClaudeHistory(ClaudeResumeContextOffer? offer)
    {
        if (offer is not null && offer == _claudeResumeContext && offer == ReadClaudeResumeContext())
            SetPendingClaudeCompaction(offer);
    }

    [RelayCommand]
    private void CancelCompactClaudeHistory() => SetPendingClaudeCompaction(null);

    [RelayCommand]
    private async Task ConfirmCompactClaudeHistoryAsync(ClaudeResumeContextOffer? offer)
    {
        if (offer is null || offer != _pendingClaudeCompaction || offer != ReadClaudeResumeContext() ||
            ActiveThread is not { } thread || CurrentSelection() is not { Driver: ProviderDriverKind.Claude } selection ||
            !OwnsClaudeCompactionIntent(offer, selection))
            return;
        SetPendingClaudeCompaction(null);
        AttachmentFeedback = "";
        var submission = new ComposerSubmission("/compact", [], selection.InstanceId, [])
        {
            ExplicitClaudeCompactionOffer = offer,
            SuppressAutomaticContinuation = true,
            SuppressAutomaticWorkspaceRestore = true
        };
        var status = await RunProviderTurnsAsync(thread, submission, [selection]);
        if (ActiveThread?.ThreadId == offer.ThreadId && _composerDraftVisit == offer.Visit)
            AttachmentFeedback = UiText.T(status == ThreadStatus.Completed
                ? "Claude 已确认压缩上下文。草稿尚未发送。"
                : "未确认 Claude 已完成压缩。草稿尚未发送。");
    }

    private bool OwnsClaudeCompactionIntent(ClaudeResumeContextOffer offer, ModelSelection selection)
    {
        if (IsOrchestrationClosing || ActiveThread is not { } active || active.ThreadId != offer.ThreadId ||
            _composerDraftVisit != offer.Visit || CurrentSelection() != selection ||
            selection.Driver != ProviderDriverKind.Claude || selection.InstanceId != offer.ProviderInstanceId)
            return false;
        try
        {
            var latest = _engine.GetThread(offer.ThreadId)?.Turns.LastOrDefault(turn => turn.Execution is { Started: true })?.Execution;
            return latest is { Status: ThreadStatus.Completed, NativeSessionConfirmed: true } &&
                latest.SessionScope == offer.Scope && latest.SessionId == offer.Snapshot.NativeSessionId &&
                latest.Selection.Driver == selection.Driver && latest.Selection.InstanceId == selection.InstanceId &&
                latest.ClaudeContext == offer.Snapshot && IsCurrentClaudeResumeScope(active, selection, offer.Scope);
        }
        catch (System.Data.Common.DbException)
        {
            return false;
        }
    }

    [RelayCommand]
    private void KeepFullClaudeHistory(ClaudeResumeContextOffer? offer)
    {
        // A button from a prior visit cannot refuse a newer visit's offer, even after A→B→A.
        if (offer is null || offer != _claudeResumeContext || offer != ReadClaudeResumeContext()) return;
        SetPendingClaudeCompaction(null);
        _keptClaudeHistory[offer.ThreadId] = (offer.ProviderInstanceId, offer.Scope, offer.Snapshot.NativeSessionId);
        RefreshClaudeResumeContext();
    }

    private ClaudeResumeContextOffer? ReadClaudeResumeContext()
    {
        if (IsStaticPreview || IsImportedPreview || IsScheduledWorker || IsOrchestrationClosing || IsOverlayOpen ||
            ActiveThread is not { ImportedConversation: null } thread || IsRunning(thread) ||
            IsActiveThreadStopping || IsActiveThreadSettling || _liveRuns.ContainsKey(thread.ThreadId) ||
            _archivedThreads.Contains(thread.ThreadId) || _delegations.FindByChild(thread.ThreadId) is not null ||
            HasPendingPreviewAction || HasProviderQuestion || IsEditingQueuedPrompt || HasQueuedPrompts ||
            IsMultiModel || PendingHandoff is not null || HasFreshComposerContext ||
            CurrentSelection() is not { Driver: ProviderDriverKind.Claude } selection)
            return null;

        var text = ComposerText.AsSpan().TrimStart();
        const string compact = "/compact";
        if (text.StartsWith(compact, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == compact.Length || char.IsWhiteSpace(text[compact.Length]))) return null;

        // Only the newest started work can describe the current native history. Never walk
        // backwards past newer started work, a changed session, or an unmeasured compaction.
        var latest = thread.Turns.LastOrDefault(turn => turn.Execution is { Started: true })?.Execution;
        if (latest is not { Status: ThreadStatus.Completed, NativeSessionConfirmed: true,
            SessionScope: { Length: > 0 } scope, ClaudeContext: { } snapshot } ||
            latest.Selection.InstanceId != selection.InstanceId || latest.Selection.Driver != selection.Driver ||
            latest.SessionId != snapshot.NativeSessionId || !ProviderSessionCheckpoint.IsNativeSessionId(latest.SessionId) ||
            snapshot.UsedTokens < 200_000 || snapshot.PromptCacheTtl is { } invalidTtl && invalidTtl <= TimeSpan.Zero ||
            DateTimeOffset.UtcNow - snapshot.ObservedAt < (snapshot.PromptCacheTtl ?? TimeSpan.FromMinutes(70)))
            return null;

        var owner = (selection.InstanceId, scope, snapshot.NativeSessionId);
        if (_keptClaudeHistory.TryGetValue(thread.ThreadId, out var refused) && refused == owner)
            return null;
        if (!IsCurrentClaudeResumeScope(thread, selection, scope)) return null;
        return new(thread.ThreadId, selection.InstanceId, scope, snapshot, _composerDraftVisit);
    }

    private bool IsCurrentClaudeResumeScope(ThreadRecord thread, ModelSelection selection, string scope)
    {
        try
        {
            var target = CaptureThreadWorkspaceTarget(thread);
            if (target.Host is not null || target.Path is not { } directory ||
                IsProjectProviderDisabled(thread.ProjectId, selection.InstanceId)) return false;
            var route = RequireExecutionRoute(thread, selection);
            var provider = ProjectProvider(route.Provider, route.Project, directory);
            if (!provider.IsAvailable || !provider.IsAuthenticated) return false;
            var secret = _providerSecrets.Read(provider.InstanceId);
            return _providerSetup.CreateLaunch(provider, secret) is { Remote: null } launch &&
                ProviderSessionScope(provider, launch, directory, secret) == scope;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
            ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }
}
