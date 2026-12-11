using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

/// <summary>An explicit local continuation of a confirmed provider run; never a normal message.</summary>
public sealed record CodexManualResumeAnchor(string ConversationOwnerId, string SessionId, string SessionScope,
    string ConfirmedRunId, ModelSelection Selection, RuntimeMode RuntimeMode, InteractionMode InteractionMode)
{
    internal bool Matches(ProviderTurnRequest request) =>
        !string.IsNullOrWhiteSpace(ConversationOwnerId) && !string.IsNullOrWhiteSpace(SessionScope) &&
        ProviderSessionCheckpoint.IsNativeSessionId(ConfirmedRunId) &&
        ProviderSessionCheckpoint.IsNativeSessionId(SessionId) &&
        request.Selection == Selection && Selection.Driver == ProviderDriverKind.Codex &&
        request.RuntimeMode == RuntimeMode && request.InteractionMode == InteractionMode &&
        request.Launch is { Remote: null } && string.IsNullOrEmpty(request.Configuration?.RemoteHost) &&
        request.ConversationOwnerId == ConversationOwnerId && request.CodexThreadReuseScope == SessionScope &&
        request.RequireExactResume && request.ResumeSessionId == SessionId && !request.IsDelegated &&
        request.Prompt.Length == 0 && request.Attachments is not { Count: > 0 } &&
        request.AdditionalWorkingDirectories is not { Count: > 0 } &&
        request.Command is null && request.CommandArguments is null && request.TrailingCommandText is null &&
        request.Orchestrator is null && request.CodexOrchestrator is null;
}
