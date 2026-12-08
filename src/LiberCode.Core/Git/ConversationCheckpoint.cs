using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Git;

public sealed record ConversationCheckpointPreview(GitRollbackPreflightStatus Status, string? Tip = null,
    string? Checkpoint = null, string? Branch = null);

/// <summary>
/// Binds a clean, committed single checkout to an observed local Codex turn.
/// Does not write a Git snapshot, change refs, or rewind a provider.
/// </summary>
public sealed class ConversationCheckpoint
{
    private readonly GitRollbackPreflight _git = new();

    public async Task<string?> BindCheckoutAsync(string directory, CancellationToken ct = default) =>
        GitRollbackPreflight.Fingerprint(await _git.CaptureCurrentAsync(directory, ct));

    public async Task<GitTurnCheckpoint?> CaptureAsync(string directory, string checkoutBinding, string threadId,
        string applicationRunId, string nativeTurnId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(threadId) || !Guid.TryParseExact(applicationRunId, "N", out _) ||
            !ProviderSessionCheckpoint.IsNativeSessionId(nativeTurnId))
            return null;
        var current = await _git.CaptureCurrentAsync(directory, ct);
        if (current is null || GitRollbackPreflight.Fingerprint(current) != checkoutBinding ||
            await _git.InspectAsync(directory, current, ct) != GitRollbackPreflightStatus.AlreadyAtCheckpoint)
            return null;

        return new(threadId, applicationRunId, checkoutBinding, current.Tip, nativeTurnId);
    }

    public async Task<ConversationCheckpointPreview> PreviewAsync(ThreadRecord thread, string turnId, string directory,
        string activeProviderScope, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var target = thread.Turns.SingleOrDefault(turn => turn.TurnId == turnId);
        if (thread.Status is ThreadStatus.Preparing or ThreadStatus.Queued or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting ||
            target?.Execution is not { Started: true, Status: ThreadStatus.Completed, NativeSessionConfirmed: true,
                ProviderCompletedAt: not null, GitCheckpoint: { } evidence } execution ||
            execution.Selection.Driver != ProviderDriverKind.Codex ||
            string.IsNullOrWhiteSpace(activeProviderScope) || execution.SessionScope != activeProviderScope ||
            evidence.ThreadId != thread.ThreadId || evidence.ApplicationRunId != execution.ApplicationRunId ||
            !Guid.TryParseExact(evidence.ApplicationRunId, "N", out _) ||
            !ProviderSessionCheckpoint.IsNativeSessionId(execution.SessionId) ||
            !ProviderSessionCheckpoint.IsNativeSessionId(evidence.NativeTurnId))
            return new(GitRollbackPreflightStatus.InvalidExpectation);

        var latest = thread.Turns.LastOrDefault(turn => turn.Execution is { Started: true })?.Execution;
        if (latest is not { Status: ThreadStatus.Completed, NativeSessionConfirmed: true, ProviderCompletedAt: not null } ||
            latest.Selection.Driver != ProviderDriverKind.Codex || latest.SessionScope != activeProviderScope ||
            latest.SessionId != execution.SessionId)
            return new(GitRollbackPreflightStatus.InvalidExpectation);

        var current = await _git.CaptureExpectationAsync(directory, evidence.Commit, ct);
        if (current is null || GitRollbackPreflight.Fingerprint(current) != evidence.CheckoutFingerprint)
            return new(GitRollbackPreflightStatus.CheckoutChanged);
        var status = await _git.InspectAsync(directory, current, ct);
        return status is GitRollbackPreflightStatus.Ready or GitRollbackPreflightStatus.AlreadyAtCheckpoint
            ? new(status, current.Tip, current.Checkpoint, current.BranchReference)
            : new(status);
    }
}
