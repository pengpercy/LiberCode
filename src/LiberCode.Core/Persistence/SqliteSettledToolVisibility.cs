using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public const string HideAllSettledToolsSettingKey = "client.composer.hideAllSettledTools";

    // Missing is the valid default OFF. Corrupt, unavailable or oversized
    // settings are not a default and never authorize a visibility change.
    public bool TryReadHideAllSettledTools(out string? raw)
    {
        raw = null;
        try
        {
            lock (_sync)
            {
                using var connection = OpenConnection();
                connection.DefaultTimeout = 1;
                using var tx = connection.BeginTransaction(deferred: true);
                if (!TryReadAutoSettleSetting(connection, tx, HideAllSettledToolsSettingKey, 5, out var stored) ||
                    !ValidSettledToolVisibilitySetting(stored)) return false;
                raw = stored;
                return true;
            }
        }
        catch (SqliteException) { return false; }
    }

    // One exact key is changed only by explicit desired-state request. A
    // current desired-state match is a valid no-op (even on a stale basis).
    // A rejected request cannot replace an unrelated settings bundle or
    // infer permission to apply a different currently stored bit.
    public bool TryWriteHideAllSettledTools(string? expectedRaw, bool desired, out string? observedRaw)
    {
        observedRaw = null;
        if (!ValidSettledToolVisibilitySetting(expectedRaw)) return false;
        try
        {
            lock (_sync)
            {
                using var connection = OpenConnection();
                connection.DefaultTimeout = 1;
                using var tx = connection.BeginTransaction(deferred: false);
                if (!TryReadAutoSettleSetting(connection, tx, HideAllSettledToolsSettingKey, 5, out var stored) ||
                    !ValidSettledToolVisibilitySetting(stored)) return false;
                if ((stored == "true") == desired)
                {
                    observedRaw = stored;
                    return true;
                }
                if (stored != expectedRaw)
                {
                    observedRaw = stored;
                    return false;
                }
                var next = desired ? "true" : "false";
                using var command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = """
                    INSERT INTO app_settings(key,value) VALUES($key,$value)
                    ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                    """;
                command.Parameters.AddWithValue("$key", HideAllSettledToolsSettingKey);
                command.Parameters.AddWithValue("$value", next);
                if (command.ExecuteNonQuery() != 1) return false;
                tx.Commit();
                observedRaw = next;
                return true;
            }
        }
        catch (SqliteException) { return false; }
    }

    private static bool ValidSettledToolVisibilitySetting(string? raw) => raw is null or "true" or "false";

    // Older recorded work kept final-only assistant text. Current native
    // settlement stores the exact one-progress + two LF + final sequence.
    // Both are coherent; no normalization or reconstruction is performed.
    private static bool HasExactSettledToolAnswer(string assistant, string progress, string final) =>
        string.Equals(assistant, final, StringComparison.Ordinal) ||
        assistant.Length == progress.Length + 2 + final.Length &&
        assistant.AsSpan(0, progress.Length).SequenceEqual(progress.AsSpan()) &&
        assistant.AsSpan(progress.Length, 2).SequenceEqual("\n\n".AsSpan()) &&
        assistant.AsSpan(progress.Length + 2).SequenceEqual(final.AsSpan());

    // Only already-recorded ordinary local completed command work is
    // considered, with one progress note retaining the work disclosure.
    // No task, provider, path or activity is created, read from the
    // filesystem, recovered or executed by this observation.
    public bool IsOwnedLocalSettledToolVisibility(ThreadRecord owner, ChatTurnRecord record)
    {
        if (!OrdinaryLocalHistoricalFoldThread(owner) || !Guid.TryParseExact(owner.ProjectId, "N", out _) ||
            record.IsInherited || !HistoricalFoldIdentity(record.TurnId) ||
            record.Execution is not { Started: true, Status: ThreadStatus.Completed, ApplicationRunId: { } run,
                IsAgentWake: false, DeliveryRunId: null, SenderThreadId: null, SenderTitle: null,
                ComposerQueueId: null, ScheduledPrompt: null, DeliveredTaskIds: null or { Count: 0 },
                ContinuationScope: null, SharedContinuation: false, ContextTransferAttached: false,
                FreshContext: false, Handoff: null, NativeFollowUps: null or { Count: 0 },
                NativeSteerMessages: null or { Count: 0 }, CodexAsyncQuestions: null or { Count: 0 },
                UsageLimit: null, UsageLimitAnchor: null, UsageLimitRecoveryOf: null, ProviderRetry: null,
                ResumeRefusal: null, ProviderRequestTooLarge: false, ProviderStreamEndedEarly: false,
                CodexUserStoppedNativeTurnId: null, ClaudeContextCompaction: null, ClaudeChecklistReplaces: null,
                ClaudeChecklistDetached: false, ClaudeUnreadGuideAtStop: null, GitCheckpoint: null,
                MuseCredentialProof: null } ||
            !HistoricalFoldIdentity(run) || owner.Turns is not { Count: > 0 and <= 2048 } ||
            owner.Turns.Count(turn => turn.TurnId == record.TurnId || turn.Execution?.ApplicationRunId == run) != 1 ||
            string.IsNullOrWhiteSpace(record.UserMessage) || string.IsNullOrWhiteSpace(record.AssistantMarkdown) ||
            record.ReplyTo is not null || record.ReferencedFiles.Count != 0 ||
            record.Attachments is { Count: > 0 } || record.Notices is { Count: > 0 } ||
            record.WorkLog is not { IsContinuation: false, ProgressMessages: [{ AfterActivityCount: 0 } progress] } work ||
            string.IsNullOrWhiteSpace(progress.Markdown) || progress.Markdown.Length > 2000 ||
            string.IsNullOrWhiteSpace(work.FinalMarkdown) || work.FinalMarkdown.Length > 260 ||
            !HasExactSettledToolAnswer(record.AssistantMarkdown, progress.Markdown, work.FinalMarkdown) ||
            record.Activities is not { Count: > 0 and <= 16 }) return false;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in record.Activities)
            if (!HistoricalFoldIdentity(item.Id) || !ids.Add(item.Id) ||
                item is not { Kind: ActivityKind.Command, GeneratedImage: null, GeneratedImageSourceKey: null,
                    Plan: null, SearchDisplay: null, ChangedFiles: null or { Count: 0 }, AddedLines: null, RemovedLines: null } ||
                item is not ({ Lifecycle: TurnActivityLifecycle.Completed, CommandExitCode: 0 } or
                    { Lifecycle: TurnActivityLifecycle.Failed, CommandExitCode: not null and not 0 })) return false;

        try
        {
            lock (_sync)
            {
                using var connection = OpenConnection();
                connection.DefaultTimeout = 1;
                using var tx = connection.BeginTransaction(deferred: true);
                // An already admitted local display is not a durable owner
                // for a later visit: fresh observations also need current ON.
                if (!TryReadAutoSettleSetting(connection, tx, HideAllSettledToolsSettingKey, 5, out var visibility) ||
                    visibility != "true" ||
                    !TryReadAutoSettleSetting(connection, tx, "project.location:" + owner.ProjectId, 8192, out var location) ||
                    string.IsNullOrWhiteSpace(location) || location.Any(char.IsControl) ||
                    !Path.IsPathFullyQualified(location) || WorkspaceFolderPaste.IsNetwork(location) ||
                    location.Contains("://", StringComparison.Ordinal) ||
                    !TryReadAutoSettleSetting(connection, tx, "guest.local-project:" + owner.ProjectId, 8192, out var guest) || guest is not null ||
                    !TryReadAutoSettleSetting(connection, tx, "project.promoted-from:" + owner.ProjectId, 8192, out var promoted) || promoted is not null ||
                    !IsExplicitLocalHistoricalFoldProject(connection, tx, owner.ProjectId) ||
                    !HasExactLocalHistoricalFoldThread(connection, tx, owner.ThreadId, owner.ProjectId) ||
                    !HasExactHistoricalFoldTurn(connection, tx, owner.ThreadId, owner.ProjectId, record, run))
                    return false;

                // Exact indexed owner checks only; no unrelated task payload,
                // provider receipt fields, queue body or transcript are read.
                using var command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = """
                    SELECT 1
                    WHERE NOT EXISTS (SELECT 1 FROM delegated_tasks WHERE parent_id=$id)
                      AND NOT EXISTS (SELECT 1 FROM delegated_tasks WHERE child_id=$id)
                      AND NOT EXISTS (SELECT 1 FROM composer_queue WHERE thread_id=$id)
                      AND NOT EXISTS (SELECT 1 FROM provider_start_receipts WHERE thread_id=$id);
                    """;
                command.Parameters.AddWithValue("$id", owner.ThreadId);
                return command.ExecuteScalar() is long result && result == 1;
            }
        }
        catch (SqliteException) { return false; }
        catch (JsonException) { return false; }
    }
}
