using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

/// <summary>Interprets established, adapter-scoped receipts, never general session or textual evidence.</summary>
public static class ProviderPromptDelivery
{
    public static bool IsConfirmed(ProviderDriverKind driver, string expectedSessionId, ProviderStreamEvent frame) =>
        ProviderSessionCheckpoint.IsNativeSessionId(expectedSessionId) && frame.Text == expectedSessionId &&
        driver switch
        {
            // The Codex adapter only publishes this after the correlated turn/start response.
            ProviderDriverKind.Codex => frame.Kind == ProviderStreamEventKind.SessionIdentity &&
                ProviderSessionCheckpoint.IsNativeSessionId(frame.NativeTurnId),
            // The authenticated worker adapter emits this after matching the current request ID
            // and receiving the wrapper's post-send acknowledgement.
            ProviderDriverKind.Cursor => frame.Kind == ProviderStreamEventKind.PromptAccepted &&
                Guid.TryParseExact(frame.PromptReceiptId, "N", out var receipt) && receipt != Guid.Empty,
            _ => false
        };
}
