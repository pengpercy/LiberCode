using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record StoredComposerPrompt(Guid Id, string ThreadId, string Text, ModelSelection Selection,
    RuntimeMode? RuntimeCeiling, InteractionMode? InteractionCeiling, long QueueOrder, bool Claimed = false,
    string? ReplyTurnId = null, ComposerQueueAttachment[]? Attachments = null, bool ReviewCommandOnRestart = false,
    bool SuppressStagedComposerModel = false, bool FreshContext = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequiredLocalCheckout { get; init; }

    public static bool RequiresCommandReview(string text) => text.StartsWith('/') ||
        text.Any(character => char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.CurrencySymbol);
}

public enum ComposerQueueClaim { Unavailable, StartedElsewhere, BlockedByPriorClaim, Claimed, BlockedByPriorPrompt, ChangedSinceSnapshot, OwnerArchived }

public sealed record ComposerQueuePosition(Guid? ComposerId, string? DeliveryId);

[JsonSerializable(typeof(StoredComposerPrompt))]
[JsonSerializable(typeof(ComposerQueueAttachment[]))]
internal partial class ComposerQueueJson : JsonSerializerContext;

public sealed partial class SqliteOrchestrationEngine
{
    private sealed record ComposerQueueReceipt(string? ThreadId, string? TurnId);

    private static void InitializeComposerQueueReceipts(SqliteCommand cmd)
    {
        // Receipts contain no prompt, provider input, or attachments. Queue deletes
        // (cancel, move to draft, project/owner removal) retire their IDs atomically.
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS composer_queue_receipts (
                prompt_id TEXT PRIMARY KEY,
                thread_id TEXT,
                turn_id TEXT
            );
            CREATE TRIGGER IF NOT EXISTS retire_composer_queue_prompt AFTER DELETE ON composer_queue
            BEGIN
                INSERT OR IGNORE INTO composer_queue_receipts(prompt_id, thread_id, turn_id)
                VALUES (OLD.prompt_id, OLD.thread_id, NULL);
            END;
            CREATE TRIGGER IF NOT EXISTS reject_retired_composer_queue_prompt BEFORE INSERT ON composer_queue
            WHEN EXISTS (SELECT 1 FROM composer_queue_receipts WHERE prompt_id = NEW.prompt_id)
            BEGIN
                SELECT RAISE(IGNORE);
            END;
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT 1 FROM app_settings WHERE key = 'migration:composer-queue-receipts-v1';";
        if (cmd.ExecuteScalar() is not null) return;

        // Older databases have their completed queue IDs only on transcript
        // turns. Forks can copy those turns, so do not infer original ownership
        // from the historical seed. Never rewrite an older queue snapshot.
        cmd.CommandText = """
            WITH historical(prompt_id, status) AS (
                SELECT lower(replace(json_extract(CASE WHEN turn.type = 'object' THEN turn.value ELSE '{}' END,
                        '$.execution.composerQueueId'), '-', '')),
                    json_extract(CASE WHEN turn.type = 'object' THEN turn.value ELSE '{}' END, '$.execution.status')
                FROM threads AS t,
                    json_each(CASE WHEN json_valid(t.payload_json) THEN t.payload_json ELSE '{}' END, '$.turns') AS turn
            )
            INSERT OR IGNORE INTO composer_queue_receipts(prompt_id)
            SELECT prompt_id FROM historical
            WHERE length(prompt_id) = 32 AND prompt_id NOT GLOB '*[^0-9a-f]*'
                AND status IN ($completed, $interrupted, $failed, $cancelled);
            INSERT INTO app_settings(key, value) VALUES ('migration:composer-queue-receipts-v1', '1');
            """;
        cmd.Parameters.AddWithValue("$completed", (int)ThreadStatus.Completed);
        cmd.Parameters.AddWithValue("$interrupted", (int)ThreadStatus.Interrupted);
        cmd.Parameters.AddWithValue("$failed", (int)ThreadStatus.Failed);
        cmd.Parameters.AddWithValue("$cancelled", (int)ThreadStatus.Cancelled);
        cmd.ExecuteNonQuery();
        cmd.Parameters.Clear();
    }

    public IReadOnlyList<StoredComposerPrompt> ReadComposerQueue()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT q.payload_json, q.queue_order, q.claimed, q.thread_id, q.prompt_id
            FROM composer_queue q INNER JOIN threads t ON t.thread_id = q.thread_id
            WHERE NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id)
            ORDER BY q.queue_order, q.prompt_id;
            """;
        using var reader = cmd.ExecuteReader();
        var queue = new List<StoredComposerPrompt>();
        var unreadable = 0;
        while (reader.Read())
        {
            if (Guid.TryParseExact(reader.GetString(4), "N", out var id) &&
                DecodeComposerPrompt(reader.GetString(0), reader.GetString(3), id) is { } row)
                queue.Add(row with { QueueOrder = reader.GetInt64(1), Claimed = reader.GetBoolean(2) });
            else unreadable++;
        }
        if (unreadable > 0)
            Trace.TraceWarning("Skipped {0} unreadable composer queue records; stored data was not modified.", unreadable);
        return queue;
    }

    private static StoredComposerPrompt? DecodeComposerPrompt(string payload, string threadId, Guid promptId)
    {
        try
        {
            var row = JsonSerializer.Deserialize(payload, ComposerQueueJson.Default.StoredComposerPrompt);
            // Use the relational owner/identity as authority. A broken payload
            // must never appear in, or be claimed from, a different conversation.
            if (row is null || row.Id != promptId || row.ThreadId != threadId || row.Text is null ||
                row.Selection is not { InstanceId.Length: > 0, ModelId.Length: > 0, Effort: not null } selection ||
                !Enum.IsDefined(selection.Driver) ||
                (row.RuntimeCeiling is { } runtime && !Enum.IsDefined(runtime)) ||
                (row.InteractionCeiling is { } interaction && !Enum.IsDefined(interaction)) ||
                (row.Attachments?.Any(item => item is null || item.Hash is null || item.Name is null || item.MimeType is null) ?? false))
                return null;
            return row;
        }
        catch (JsonException) { return null; }
    }

    public IReadOnlySet<string> ReadReferencedComposerFiles()
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        // One SQLite snapshot covers every durable owner, including a concurrent queue/draft swap.
        cmd.CommandText = """
            SELECT payload_json, thread_id, prompt_id, 1 FROM composer_queue
            UNION ALL
            SELECT attachments_json, NULL, NULL, 0 FROM composer_drafts WHERE attachments_json IS NOT NULL
            UNION ALL
            SELECT attachments_json, NULL, NULL, 0 FROM project_composer_drafts WHERE attachments_json IS NOT NULL
            UNION ALL
            SELECT attachments_json, NULL, NULL, 0 FROM composer_stash WHERE attachments_json IS NOT NULL;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ComposerQueueAttachment[]? descriptors;
            if (reader.GetBoolean(3))
            {
                if (!Guid.TryParseExact(reader.GetString(2), "N", out var id) ||
                    DecodeComposerPrompt(reader.GetString(0), reader.GetString(1), id) is not { } row)
                    throw new JsonException("Cannot safely enumerate every queued attachment owner.");
                descriptors = row.Attachments;
            }
            else descriptors = JsonSerializer.Deserialize(reader.GetString(0), ComposerQueueJson.Default.ComposerQueueAttachmentArray);
            foreach (var item in descriptors ?? [])
            {
                if (item?.Hash is null)
                    throw new JsonException("Cannot safely enumerate every draft attachment owner.");
                referenced.Add(item.Hash);
            }
        }
        return referenced;
    }

    public bool TryQueueComposerPrompt(StoredComposerPrompt prompt, bool promote)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        if (!InsertComposerPrompt(conn, tx, prompt, promote))
            return false;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", prompt.ThreadId);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    public ThreadRecord? TryCreateThreadAndQueuePlainProjectDraft(StoredComposerPrompt prompt,
        string projectId, string projectName, string title, string body, string revision,
        RuntimeMode runtimeMode, InteractionMode interactionMode)
    {
        if (string.IsNullOrEmpty(revision) || prompt.Attachments is { Length: > 0 } || prompt.ReplyTurnId is not null)
            return null;
        var record = NewThreadRecord(projectId, projectName, title, prompt.Selection, runtimeMode, interactionMode);
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction(deferred: false);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandTimeout = 1;
            cmd.CommandText = """
                DELETE FROM project_composer_drafts
                WHERE project_id = $project AND body = $body AND revision = $revision
                  AND COALESCE(json_array_length(attachments_json), 0) = 0;
                """;
            cmd.Parameters.AddWithValue("$project", projectId);
            cmd.Parameters.AddWithValue("$body", body);
            cmd.Parameters.AddWithValue("$revision", revision);
            if (cmd.ExecuteNonQuery() != 1) return null;
            var json = JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, record, json);
            AppendEventInternal(conn, tx, record.ThreadId, "thread.created", json);
            RebuildFtsInternal(conn, tx, record);
            if (!InsertComposerPrompt(conn, tx, prompt with { ThreadId = record.ThreadId }, promote: false))
                return null;
            tx.Commit();
        }
        return record;
    }

    public bool TryClaimComposerPrompt(string threadId, Guid id) =>
        TryClaimComposerPromptCore(threadId, id, applyStagedModel: false, out _) == ComposerQueueClaim.Claimed;

    public bool TryClaimComposerPromptAndApplyStagedModel(string threadId, Guid id, out ThreadRecord? modelChanged) =>
        ClaimComposerPromptAndApplyStagedModel(threadId, id, out modelChanged) == ComposerQueueClaim.Claimed;

    public ComposerQueueClaim ClaimComposerPromptAndApplyStagedModel(string threadId, Guid id, out ThreadRecord? modelChanged) =>
        TryClaimComposerPromptCore(threadId, id, applyStagedModel: true, out modelChanged);

    public ComposerQueueClaim ClaimComposerPromptAndApplyStagedModel(StoredComposerPrompt expected, out ThreadRecord? modelChanged) =>
        TryClaimComposerPromptCore(expected.ThreadId, expected.Id, applyStagedModel: true, out modelChanged, expected);

    private ComposerQueueClaim TryClaimComposerPromptCore(string threadId, Guid id, bool applyStagedModel,
        out ThreadRecord? modelChanged, StoredComposerPrompt? expected = null, bool requireGuideHead = false,
        IReadOnlyList<Guid>? previousPromptIds = null, ProviderStartupReceipt? acceptedStartup = null)
    {
        modelChanged = null;
        lock (_sync)
        {
            using var conn = OpenConnection();
            conn.DefaultTimeout = 1;
            using var tx = conn.BeginTransaction(deferred: false);
            if (LoadThreadInternal(conn, tx, threadId) is not { } thread) return ComposerQueueClaim.Unavailable;
            if (acceptedStartup is null)
            {
                if (HasProviderStartupFence(conn, tx, threadId)) return ComposerQueueClaim.BlockedByPriorClaim;
            }
            else
            {
                // A guide continues the exact already-accepted Codex turn. It
                // never starts another turn or retires the startup fence.
                if (applyStagedModel || previousPromptIds is null || expected?.Selection.Driver != ProviderDriverKind.Codex ||
                    acceptedStartup.Phase != ProviderStartupPhase.Accepted || acceptedStartup.ThreadId != threadId ||
                    acceptedStartup.ProcessId != Environment.ProcessId ||
                    ReadProviderStartup(conn, tx, threadId) != acceptedStartup)
                    return ComposerQueueClaim.BlockedByPriorClaim;
            }
            using var read = conn.CreateCommand();
            read.Transaction = tx;
            read.CommandText = """
                SELECT q.payload_json, d.base_json, d.pick_json, q.claimed,
                    EXISTS (SELECT 1 FROM composer_queue active
                            WHERE active.thread_id = q.thread_id AND active.claimed = 1
                              AND active.prompt_id <> q.prompt_id), q.queue_order,
                    EXISTS (SELECT 1 FROM thread_ui_state u WHERE u.thread_id = q.thread_id AND u.is_archived = 1)
                FROM composer_queue q LEFT JOIN composer_model_drafts d ON d.thread_id = q.thread_id
                WHERE q.thread_id = $thread AND q.prompt_id = $id
                    AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id);
                """;
            read.Parameters.AddWithValue("$thread", threadId);
            read.Parameters.AddWithValue("$id", id.ToString("N"));
            ModelSelection? staged = null;
            long queueOrder;
            bool ownerArchived;
            using (var rows = read.ExecuteReader())
            {
                if (!rows.Read() || DecodeComposerPrompt(rows.GetString(0), threadId, id) is not { } prompt) return ComposerQueueClaim.Unavailable;
                if (rows.GetBoolean(3)) return ComposerQueueClaim.StartedElsewhere;
                if (expected is not null && !SameComposerPromptContent(prompt, expected))
                    return ComposerQueueClaim.ChangedSinceSnapshot;
                if (rows.GetBoolean(4)) return ComposerQueueClaim.BlockedByPriorClaim;
                ownerArchived = rows.GetBoolean(6);
                if (previousPromptIds is not null &&
                    (prompt.RequiredLocalCheckout is not null || prompt.FreshContext || prompt.ReplyTurnId is not null ||
                     prompt.Attachments is { Length: > 0 } ||
                     prompt.ReviewCommandOnRestart || prompt.Text.Length > 32_000 || string.IsNullOrWhiteSpace(prompt.Text) ||
                     StoredComposerPrompt.RequiresCommandReview(prompt.Text.TrimStart())))
                    return ComposerQueueClaim.Unavailable;
                queueOrder = rows.GetInt64(5);
                // Claiming an older queue entry must not overwrite a newer interactive pick.
                if (applyStagedModel && !prompt.SuppressStagedComposerModel && !rows.IsDBNull(1) &&
                    ParseModelSelection(rows.GetString(1)) == thread.Selection &&
                    !rows.IsDBNull(2) && ParseModelSelection(rows.GetString(2)) is { } pick && prompt.Selection == pick)
                    staged = pick;
            }
            // The automatic launch path may be holding an old in-memory head.
            // Recheck the durable composer order under the same write reservation
            // as the claim, without letting unreadable data hide readable prompts.
            if (applyStagedModel || requireGuideHead || previousPromptIds is not null)
            {
                read.CommandText = """
                    SELECT q.prompt_id, q.payload_json FROM composer_queue q
                    WHERE q.thread_id = $thread AND q.claimed = 0
                      AND (q.queue_order < $order OR (q.queue_order = $order AND q.prompt_id < $id))
                      AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id)
                    ORDER BY q.queue_order, q.prompt_id;
                    """;
                read.Parameters.AddWithValue("$order", queueOrder);
                using var earlier = read.ExecuteReader();
                var position = 0;
                while (earlier.Read())
                {
                    var prior = Guid.TryParseExact(earlier.GetString(0), "N", out var priorId)
                        ? DecodeComposerPrompt(earlier.GetString(1), threadId, priorId) : null;
                    if (previousPromptIds is null)
                    {
                        if (prior is not null) return ComposerQueueClaim.BlockedByPriorPrompt;
                        continue;
                    }
                    // Only an explicit row click may pass the exact visible prefix.
                    // Never step over an unreadable, replaced or unreviewed row.
                    if (prior is null || prior.ReviewCommandOnRestart || position >= previousPromptIds.Count ||
                        previousPromptIds[position++] != priorId)
                        return ComposerQueueClaim.BlockedByPriorPrompt;
                }
                if (previousPromptIds is not null && position != previousPromptIds.Count)
                    return ComposerQueueClaim.BlockedByPriorPrompt;
            }
            if (requireGuideHead || previousPromptIds is not null)
            {
                read.CommandText = """
                    SELECT 1 FROM thread_deliveries
                    WHERE json_extract(payload_json, '$.threadId') = $thread
                      AND json_extract(payload_json, '$.status') = $queued
                      AND COALESCE(json_extract(payload_json, '$.queueOrder'), -1) <= $order LIMIT 1;
                    """;
                read.Parameters.AddWithValue("$queued", (int)ThreadStatus.Queued);
                if (read.ExecuteScalar() is not null) return ComposerQueueClaim.BlockedByPriorPrompt;
            }
            // Another window may have archived this durable owner after the
            // local queue snapshot. Preserve existing shape and FIFO/delivery
            // arbitration, then defer the exact otherwise-admissible row
            // before claiming or applying its staged model under this same
            // write reservation.
            if (ownerArchived) return ComposerQueueClaim.OwnerArchived;
            read.CommandText = "UPDATE composer_queue SET claimed = 1 WHERE thread_id = $thread AND prompt_id = $id AND claimed = 0;";
            if (read.ExecuteNonQuery() != 1) return ComposerQueueClaim.Unavailable;
            var updated = staged is null ? null : SetComposerModelInTransaction(conn, tx, thread, staged);
            tx.Commit();
            modelChanged = updated;
            return ComposerQueueClaim.Claimed;
        }
    }

    /// <summary>Claims the exact durable head for a correlated guide without changing the staged picker model.</summary>
    public ComposerQueueClaim ClaimComposerPromptForGuide(StoredComposerPrompt expected) =>
        TryClaimComposerPromptCore(expected.ThreadId, expected.Id, applyStagedModel: false, out _, expected, requireGuideHead: true);

    /// <summary>Reserve just the selected user message. Do not reorder, consume earlier rows or apply the staged model.</summary>
    public ComposerQueueClaim ClaimSelectedComposerPromptForGuide(StoredComposerPrompt expected,
        IReadOnlyList<Guid> previousPromptIds, ProviderStartupReceipt? acceptedStartup = null)
    {
        ArgumentNullException.ThrowIfNull(previousPromptIds);
        if (expected.Claimed || expected.Id == Guid.Empty) return ComposerQueueClaim.Unavailable;
        return TryClaimComposerPromptCore(expected.ThreadId, expected.Id, applyStagedModel: false, out _, expected,
            previousPromptIds: previousPromptIds, acceptedStartup: acceptedStartup);
    }

    /// <summary>Settles an acknowledged guide, or releases a known-unsent claim; unknown receipts remain held.</summary>
    public bool FinishComposerPromptGuide(StoredComposerPrompt expected, string? acceptedTurn)
    {
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT payload_json FROM composer_queue
            WHERE thread_id = $thread AND prompt_id = $id AND claimed = 1
              AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = $id);
            """;
        cmd.Parameters.AddWithValue("$thread", expected.ThreadId);
        cmd.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        if (cmd.ExecuteScalar() is not string payload ||
            DecodeComposerPrompt(payload, expected.ThreadId, expected.Id) is not { } stored ||
            !SameComposerPromptContent(stored, expected)) return false;

        if (acceptedTurn is not null) SettleComposerQueueWithTurn(conn, tx, expected.ThreadId, expected.Id, acceptedTurn);
        else
        {
            cmd.CommandText = "UPDATE composer_queue SET claimed = 0 WHERE thread_id = $thread AND prompt_id = $id AND claimed = 1;";
            if (cmd.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit();
        return true;
    }

    /// <summary>Edits the expected live queue entry without moving it or mutating submission metadata.</summary>
    public bool TryEditComposerPromptText(StoredComposerPrompt expected, string text) =>
        TryEditComposerPrompt(expected, text, null);

    public bool TryEditComposerPrompt(StoredComposerPrompt expected, string text, ModelSelection? selection) =>
        TryEditComposerPrompt(expected, text, selection, null);

    /// <summary>Remove only explicit slots from the exact unclaimed attachment snapshot, preserving order.</summary>
    public bool TryEditComposerPrompt(StoredComposerPrompt expected, string text, ModelSelection? selection,
        IReadOnlyList<int>? removedAttachmentIndices)
    {
        if (expected.Claimed || expected.Id == Guid.Empty) return false;
        var attachments = expected.Attachments ?? [];
        var removed = removedAttachmentIndices?.ToArray() ?? [];
        for (var i = 0; i < removed.Length; i++)
            if ((uint)removed[i] >= (uint)attachments.Length || i > 0 && removed[i] <= removed[i - 1]) return false;
        if (string.IsNullOrWhiteSpace(text) && expected.ReplyTurnId is null && removed.Length == attachments.Length)
            return false;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT q.payload_json
            FROM composer_queue q JOIN threads t ON t.thread_id = q.thread_id
            WHERE q.thread_id = $thread AND q.prompt_id = $id AND q.claimed = 0
                AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id);
            """;
        cmd.Parameters.AddWithValue("$thread", expected.ThreadId);
        cmd.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        if (cmd.ExecuteScalar() is not string payload ||
            DecodeComposerPrompt(payload, expected.ThreadId, expected.Id) is not { } stored ||
            !SameComposerPromptContent(stored, expected))
            return false;

        if (stored.RequiredLocalCheckout is not null &&
            (StoredComposerPrompt.RequiresCommandReview(text.TrimStart()) || selection is not null && selection != stored.Selection))
            return false;
        if (removed.Length == 0 && stored.Text == text && (selection is null || stored.Selection == selection)) return true;
        var updated = stored with
        {
            Text = text,
            // Copy only surviving descriptors from the exact row just re-read;
            // the editor cannot attach a new path or substitute new metadata.
            Attachments = removed.Length == 0 ? stored.Attachments :
                stored.Attachments!.Where((_, index) => Array.BinarySearch(removed, index) < 0).ToArray(),
            Selection = selection ?? stored.Selection,
            SuppressStagedComposerModel = stored.SuppressStagedComposerModel ||
                selection is not null && selection != stored.Selection,
            ReviewCommandOnRestart = stored.ReviewCommandOnRestart || StoredComposerPrompt.RequiresCommandReview(text)
        };
        cmd.CommandText = """
            UPDATE composer_queue SET payload_json = $payload
            WHERE thread_id = $thread AND prompt_id = $id AND claimed = 0;
            """;
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(updated, ComposerQueueJson.Default.StoredComposerPrompt));
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public bool RemoveComposerPrompt(string threadId, Guid id) =>
        UpdateComposerQueue("DELETE FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id;", threadId, id);

    /// <summary>Cancel the displayed queue item only if its persisted content and claim still match.</summary>
    public bool TryRemoveComposerPrompt(StoredComposerPrompt expected)
    {
        if (expected.Id == Guid.Empty) return false;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT q.payload_json
            FROM composer_queue q JOIN threads t ON t.thread_id = q.thread_id
            WHERE q.thread_id = $thread AND q.prompt_id = $id AND q.claimed = $claimed
                AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id);
            """;
        cmd.Parameters.AddWithValue("$thread", expected.ThreadId);
        cmd.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        cmd.Parameters.AddWithValue("$claimed", expected.Claimed);
        if (cmd.ExecuteScalar() is not string payload ||
            DecodeComposerPrompt(payload, expected.ThreadId, expected.Id) is not { } stored ||
            !SameComposerPromptContent(stored, expected))
            return false;

        cmd.CommandText = """
            DELETE FROM composer_queue
            WHERE thread_id = $thread AND prompt_id = $id AND claimed = $claimed;
            """;
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public bool MatchesUnclaimedComposerPromptForEdit(StoredComposerPrompt expected)
    {
        if (expected.Id == Guid.Empty || expected.Claimed) return false;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT q.payload_json
            FROM composer_queue q JOIN threads t ON t.thread_id = q.thread_id
            WHERE q.thread_id = $thread AND q.prompt_id = $id AND q.claimed = 0
              AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id);
            """;
        cmd.Parameters.AddWithValue("$thread", expected.ThreadId);
        cmd.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        return cmd.ExecuteScalar() is string payload &&
            DecodeComposerPrompt(payload, expected.ThreadId, expected.Id) is { } content &&
            SameComposerPromptContent(content, expected);
    }

    private static bool SameComposerPromptContent(StoredComposerPrompt stored, StoredComposerPrompt expected) =>
        stored.Text == expected.Text && stored.Selection == expected.Selection &&
        stored.RuntimeCeiling == expected.RuntimeCeiling && stored.InteractionCeiling == expected.InteractionCeiling &&
        stored.FreshContext == expected.FreshContext && stored.ReplyTurnId == expected.ReplyTurnId &&
        stored.RequiredLocalCheckout == expected.RequiredLocalCheckout &&
        (stored.Attachments ?? []).SequenceEqual(expected.Attachments ?? []);

    /// <summary>Recovers a parked edit only for a still-claimed exact queue submission, never over another draft.</summary>
    public bool TryRecoverStartedQueueEdit(StoredComposerPrompt expected, string body)
    {
        if (expected.Id == Guid.Empty || expected.RequiredLocalCheckout is not null ||
            expected.ReplyTurnId is not null || expected.Attachments is { Length: > 0 } ||
            string.IsNullOrWhiteSpace(body) || body == expected.Text || StoredComposerPrompt.RequiresCommandReview(body.TrimStart()) ||
            !ComposerSubmissionValidator.ValidateProviderTurn(body).CanDispatch)
            return false;

        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            SELECT q.payload_json FROM composer_queue q JOIN threads t ON t.thread_id = q.thread_id
            WHERE q.thread_id = $thread AND q.prompt_id = $id AND q.claimed = 1
              AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id)
              AND NOT EXISTS (SELECT 1 FROM thread_ui_state u WHERE u.thread_id = q.thread_id AND u.is_archived = 1);
            """;
        cmd.Parameters.AddWithValue("$thread", expected.ThreadId);
        cmd.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        if (cmd.ExecuteScalar() is not string payload ||
            DecodeComposerPrompt(payload, expected.ThreadId, expected.Id) is not { } original ||
            !SameComposerPromptContent(original, expected))
            return false;

        cmd.CommandText = """
            INSERT INTO composer_drafts (thread_id, body)
            VALUES ($thread, $body) ON CONFLICT (thread_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$body", body);
        var inserted = cmd.ExecuteNonQuery() == 1;
        tx.Commit();
        return inserted;
    }

    public bool ReorderComposerQueue(string threadId, IReadOnlyList<ComposerQueuePosition> order)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE composer_queue SET queue_order = $rank WHERE thread_id = $thread AND prompt_id = $id;";
        cmd.Parameters.AddWithValue("$thread", threadId);
        var rank = cmd.Parameters.Add("$rank", SqliteType.Integer);
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        for (var index = 0; index < order.Count; index++)
        {
            var slot = order[index];
            if (slot.ComposerId is { } composer)
            {
                rank.Value = index;
                id.Value = composer.ToString("N");
                if (cmd.ExecuteNonQuery() != 1) return false;
            }
            else if (slot.DeliveryId is { } deliveryId)
            {
                if (ReadThreadDelivery(conn, tx, deliveryId) is not { Status: ThreadStatus.Queued } receipt ||
                    receipt.ThreadId != threadId) return false;
                WriteThreadDelivery(conn, tx, receipt with { QueueOrder = index });
            }
            else return false;
        }
        tx.Commit();
        return true;
    }

    public bool SwapComposerPromptOrder(string threadId, Guid first, Guid second)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT queue_order FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id;";
        cmd.Parameters.AddWithValue("$thread", threadId);
        var id = cmd.Parameters.AddWithValue("$id", first.ToString("N"));
        var from = cmd.ExecuteScalar();
        id.Value = second.ToString("N");
        var to = cmd.ExecuteScalar();
        if (from is not long || to is not long) return false;
        cmd.CommandText = """
            UPDATE composer_queue SET queue_order = CASE prompt_id WHEN $first THEN $to ELSE $from END
            WHERE thread_id = $thread AND prompt_id IN ($first, $id);
            """;
        cmd.Parameters.AddWithValue("$first", first.ToString("N"));
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    public bool MoveComposerPromptToDraft(StoredComposerPrompt focused, StoredComposerPrompt? replacement) =>
        MoveComposerPromptToDraft(focused, replacement, out _);

    public bool MoveComposerPromptToDraft(StoredComposerPrompt focused, StoredComposerPrompt? replacement,
        out StoredComposerPrompt? restored)
    {
        restored = null;
        if (replacement is not null && replacement.ThreadId != focused.ThreadId)
            throw new ArgumentException("Replacement must belong to the same conversation.", nameof(replacement));
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT q.queue_order, q.payload_json FROM composer_queue q
            WHERE q.thread_id = $thread AND q.prompt_id = $id AND q.claimed = $claimed
                AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id);
            """;
        cmd.Parameters.AddWithValue("$thread", focused.ThreadId);
        cmd.Parameters.AddWithValue("$id", focused.Id.ToString("N"));
        cmd.Parameters.AddWithValue("$claimed", focused.Claimed);
        long order;
        StoredComposerPrompt captured;
        using (var rows = cmd.ExecuteReader())
        {
            // Treat the view as an identity/claim snapshot only. Recovery
            // moves the transaction's durable text, reply and file descriptors.
            if (!rows.Read() || DecodeComposerPrompt(rows.GetString(1), focused.ThreadId, focused.Id) is not { } durable ||
                durable.RequiredLocalCheckout is not null)
                return false;
            order = rows.GetInt64(0);
            captured = durable;
        }
        cmd.CommandText = "DELETE FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id;";
        cmd.ExecuteNonQuery();
        if (replacement is not null && !InsertComposerPrompt(conn, tx, replacement with { QueueOrder = order }, promote: false))
            return false;

        cmd.CommandText = """
            INSERT INTO composer_drafts(thread_id, body, reply_turn_id, attachments_json) VALUES ($thread, $body, $reply, $files)
            ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body, reply_turn_id = excluded.reply_turn_id, attachments_json = excluded.attachments_json;
            """;
        cmd.Parameters.AddWithValue("$body", captured.Text);
        cmd.Parameters.AddWithValue("$reply", (object?)captured.ReplyTurnId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(captured.Attachments));
        cmd.ExecuteNonQuery();
        tx.Commit();
        restored = captured with { QueueOrder = order, Claimed = focused.Claimed };
        return true;
    }

    private bool UpdateComposerQueue(string statement, string threadId, Guid id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = statement;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        return cmd.ExecuteNonQuery() == 1;
    }

    private static bool InsertComposerPrompt(SqliteConnection conn, SqliteTransaction tx, StoredComposerPrompt prompt, bool promote)
    {
        if (prompt.Id == Guid.Empty) return false;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO composer_queue(prompt_id, thread_id, queue_order, claimed, payload_json)
            SELECT $id, thread_id,
                CASE WHEN $promote THEN COALESCE((
                    SELECT MIN(rank) - 1 FROM (
                        SELECT queue_order AS rank FROM composer_queue WHERE thread_id = $thread
                        UNION ALL
                        SELECT json_extract(payload_json, '$.queueOrder') AS rank FROM thread_deliveries
                        WHERE json_extract(payload_json, '$.threadId') = $thread AND json_extract(payload_json, '$.status') = $queued
                    )
                ), $order) ELSE $order END,
                0, $payload
            FROM threads WHERE thread_id = $thread
            ON CONFLICT(prompt_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$id", prompt.Id.ToString("N"));
        cmd.Parameters.AddWithValue("$thread", prompt.ThreadId);
        cmd.Parameters.AddWithValue("$order", prompt.QueueOrder);
        cmd.Parameters.AddWithValue("$promote", promote);
        cmd.Parameters.AddWithValue("$queued", (int)ThreadStatus.Queued);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(prompt, ComposerQueueJson.Default.StoredComposerPrompt));
        return cmd.ExecuteNonQuery() == 1;
    }

    private static ComposerQueueReceipt? ReadComposerQueueReceipt(SqliteConnection conn, SqliteTransaction tx, Guid id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT thread_id, turn_id FROM composer_queue_receipts WHERE prompt_id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        using var row = cmd.ExecuteReader();
        return row.Read() ? new(row.IsDBNull(0) ? null : row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1)) : null;
    }

    private static bool OwnsClaimedComposerPrompt(SqliteConnection conn, SqliteTransaction tx, string threadId, Guid id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id AND claimed = 1;";
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        return cmd.ExecuteScalar() is not null;
    }

    private static void SettleComposerQueueWithTurn(SqliteConnection conn, SqliteTransaction tx, string threadId, Guid id, string turnId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO composer_queue_receipts(prompt_id, thread_id, turn_id) VALUES ($id, $thread, $turn);
            DELETE FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id AND claimed = 1;
            """;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        cmd.Parameters.AddWithValue("$turn", turnId);
        cmd.ExecuteNonQuery();
    }
}
