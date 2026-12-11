using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public enum NativeSteerOutcome
{
    Unavailable,
    CancelledBeforeDispatch,
    Rejected,
    OutcomeUnknown,
    Acknowledged,
    AcceptedInSession
}

/// <summary>A receipt for a single correlated native request, not a new turn or local commit.</summary>
public sealed record NativeSteerReceipt(string? AcknowledgedTurnId, bool Rejected = false, string? AcceptedSessionId = null);

public sealed record NativeSteerRequest(string ThreadId, string ExpectedTurnId, string Text)
{
    public string? ServiceTier { get; init; }
    public ModelSelection? RequestedClaudeSelection { get; init; }
    public string? ClientUserMessageId { get; init; }
    public Func<bool>? HasLiveLease { get; init; }
}

public sealed record NativeSteerTurnIdentity(Guid RunId, string ThreadId, string NativeTurnId);

public sealed record NativeSteerAdmission(
    NativeSteerTurnIdentity Turn,
    ComposerRunningTurn RunningTurn,
    bool IsLocal,
    bool HasPendingApproval,
    bool IsMultiModel,
    bool HasActiveChildren)
{
    public string? ClientUserMessageId { get; init; }
}

/// <summary>
/// A single-use-at-a-time seam for an explicitly capable local transport. The owner must retire
/// this lease when the active turn changes and serialize admission with its own routing state.
/// It never stops a provider, retries a send, enqueues a fallback or edits the composer.
/// </summary>
public sealed class NativeSteerLease(
    NativeSteerTurnIdentity turn,
    ComposerRunningTurn expected,
    bool advertised,
    Func<NativeSteerRequest, CancellationToken, ValueTask<NativeSteerReceipt>> send,
    bool retainCorrelatedReceiptOnTerminal = false,
    bool allowsCodexFastSteer = false,
    bool allowsClaudeModelSteer = false)
{
    private const int Ready = 0, Sending = 1, Retired = 2;
    private int _state;

    public bool IsAvailable => advertised && Volatile.Read(ref _state) == Ready &&
        turn.RunId != Guid.Empty && !string.IsNullOrWhiteSpace(turn.ThreadId) && !string.IsNullOrWhiteSpace(turn.NativeTurnId);

    public bool AcceptsRunningSelection(ComposerRunningTurn proposed) =>
        proposed == expected || AllowsClaudeSelectionChange(proposed) ||
        allowsCodexFastSteer && expected.Selection.Driver == ProviderDriverKind.Codex &&
        proposed.Selection.ServiceTier == "fast" &&
        (proposed with { Selection = proposed.Selection with { ServiceTier = expected.Selection.ServiceTier } }) == expected;

    private bool AllowsClaudeSelectionChange(ComposerRunningTurn proposed)
    {
        var selection = proposed.Selection;
        var running = expected.Selection;
        if (!allowsClaudeModelSteer || running.Driver != ProviderDriverKind.Claude ||
            selection.ModelId.Length is < 1 or > 160 || selection.ModelId.Any(char.IsControl) ||
            selection.ModelId == running.ModelId)
            return false;
        return (proposed with { Selection = selection with
        {
            ModelId = running.ModelId, Effort = running.Effort, ServiceTier = running.ServiceTier,
            Ultracode = running.Ultracode
        } }) == expected;
    }

    /// <summary>Revoke admission when the owning application run ends or changes.</summary>
    public void Retire() => Interlocked.Exchange(ref _state, Retired);

    /// <summary>Keep the draft on every outcome except a matching acknowledged receipt.</summary>
    public async ValueTask<NativeSteerOutcome> TrySendAsync(
        string text,
        bool plainText,
        Func<NativeSteerAdmission?> current,
        CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return NativeSteerOutcome.CancelledBeforeDispatch;
        if (!IsAvailable || !plainText || string.IsNullOrWhiteSpace(text) ||
            Interlocked.CompareExchange(ref _state, Sending, Ready) != Ready)
            return NativeSteerOutcome.Unavailable;

        try
        {
            var admission = current();
            if (admission is null || admission.Turn != turn || !admission.IsLocal ||
                !AcceptsRunningSelection(admission.RunningTurn) || admission.HasPendingApproval ||
                admission.IsMultiModel || admission.HasActiveChildren)
                return NativeSteerOutcome.Unavailable;
            if (ct.IsCancellationRequested) return NativeSteerOutcome.CancelledBeforeDispatch;

            NativeSteerReceipt receipt;
            var switchesClaudeModel = AllowsClaudeSelectionChange(admission.RunningTurn);
            try
            {
                var request = new NativeSteerRequest(turn.ThreadId, turn.NativeTurnId, text);
                if (switchesClaudeModel)
                {
                    request = request with
                    {
                        RequestedClaudeSelection = admission.RunningTurn.Selection,
                        HasLiveLease = () => Volatile.Read(ref _state) == Sending && current() == admission
                    };
                }
                else if (admission.RunningTurn != expected)
                {
                    if (!ProviderSessionCheckpoint.IsNativeSessionId(admission.ClientUserMessageId))
                        return NativeSteerOutcome.Unavailable;
                    request = request with
                    {
                        ServiceTier = "fast",
                        ClientUserMessageId = admission.ClientUserMessageId,
                        HasLiveLease = () => Volatile.Read(ref _state) == Sending
                    };
                }
                receipt = await send(request, ct);
            }
            catch (OperationCanceledException) { return RetireUncertain(); }
            catch (TimeoutException) { return RetireUncertain(); }
            catch (IOException) { return RetireUncertain(); }

            // A changed route, cancellation, stale/malformed result, or uncertain transport must
            // not be converted into a second send. The caller still owns the original draft.
            // An exact receipt still belongs to its original run if the wire
            // retired after acknowledging it. It never authorizes a repeat send.
            var outcome = receipt switch
            {
                { Rejected: true, AcknowledgedTurnId: null, AcceptedSessionId: null } => NativeSteerOutcome.Rejected,
                { Rejected: false, AcceptedSessionId: null } when
                    string.Equals(receipt.AcknowledgedTurnId, turn.NativeTurnId, StringComparison.Ordinal) => NativeSteerOutcome.Acknowledged,
                { Rejected: false, AcknowledgedTurnId: null } when
                    string.Equals(receipt.AcceptedSessionId, turn.ThreadId, StringComparison.Ordinal) => NativeSteerOutcome.AcceptedInSession,
                _ => NativeSteerOutcome.OutcomeUnknown
            };
            if (!ct.IsCancellationRequested && retainCorrelatedReceiptOnTerminal && Volatile.Read(ref _state) == Retired &&
                outcome is NativeSteerOutcome.Acknowledged or NativeSteerOutcome.AcceptedInSession)
                return outcome;
            if (ct.IsCancellationRequested || current() != admission || outcome == NativeSteerOutcome.OutcomeUnknown)
                return RetireUncertain();
            // A successfully changed Claude query cannot accept more guides under
            // the old lease's selection. Keep its original run alive instead.
            if (switchesClaudeModel && outcome is NativeSteerOutcome.AcceptedInSession or NativeSteerOutcome.Acknowledged)
                Retire();
            return outcome;
        }
        finally { Interlocked.CompareExchange(ref _state, Ready, Sending); }
    }

    private NativeSteerOutcome RetireUncertain()
    {
        // Rebinding after an ambiguous write needs a fresh, provider-confirmed route.
        Interlocked.Exchange(ref _state, Retired);
        return NativeSteerOutcome.OutcomeUnknown;
    }
}
