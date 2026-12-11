namespace LiberCode.Contracts;

/// <summary>Provider preflight refusals that guarantee no message was submitted.</summary>
public enum ProviderResumeRefusal
{
    EmptyClaudeTranscript,
    MissingImportedClaudeTranscript,
    CodexManualAuthorizationChanged,
    CodexManualNativeIdentityChanged,
    CodexManualNativeThreadInUse,
    AcpCompactUnsupported
}
