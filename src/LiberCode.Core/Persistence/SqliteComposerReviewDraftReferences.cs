using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ComposerReviewDraftReference(string Id, string ScopeKey, string Marker, string Path,
    string Header, string Note, string Diff, bool AddedLeadingSpace, long Revision);

public sealed partial class SqliteOrchestrationEngine
{
    private const int MaximumReviewDraftReferences = 32;
    private const string ReviewDraftReferenceFields =
        "reference_id, scope_key, marker, relative_path, hunk_header, note, diff, added_leading_space, revision";

    public IReadOnlyList<ComposerReviewDraftReference> ReadReviewDraftReferences(string threadId)
    {
        using var connection = OpenConnection();
        using var read = connection.CreateCommand();
        read.CommandTimeout = 1;
        read.CommandText = $"""
            SELECT {ReviewDraftReferenceFields} FROM composer_review_draft_references AS r
            WHERE thread_id = $owner AND EXISTS (
                SELECT 1 FROM composer_drafts AS d WHERE d.thread_id = r.thread_id AND instr(d.body, r.marker) > 0
            )
            ORDER BY reference_id LIMIT $limit;
            """;
        read.Parameters.AddWithValue("$owner", threadId);
        read.Parameters.AddWithValue("$limit", MaximumReviewDraftReferences);
        using var rows = read.ExecuteReader();
        var references = new List<ComposerReviewDraftReference>();
        while (rows.Read())
        {
            var row = ReadReviewDraftReference(rows);
            if (IsValidReviewDraftReference(row)) references.Add(row);
        }
        return references;
    }

    // Locate the exact owned marker once. Do not trim authored punctuation or
    // adjacent whitespace generally: only the insertion's synthetic spaces.
    public static string? RemoveReviewDraftMarker(string body, ComposerReviewDraftReference value) =>
        RemoveReviewDraftMarker(body, value, out _);

    private static string? RemoveReviewDraftMarker(string body, ComposerReviewDraftReference value, out int followingMarkerAt)
    {
        followingMarkerAt = -1;
        if (!IsValidReviewDraftMarker(value.Id, value.Marker)) return null;
        var at = body.IndexOf(value.Marker, StringComparison.Ordinal);
        if (at < 0 || body.LastIndexOf(value.Marker, StringComparison.Ordinal) != at) return null;
        var end = at + value.Marker.Length;
        var dropBefore = value.AddedLeadingSpace && at > 0 && body[at - 1] == ' ';
        var dropAfter = end < body.Length && body[end] == ' ';
        var first = dropBefore ? at - 1 : at;
        var last = dropAfter ? end + 1 : end;
        // A synthetic separator can have become the only boundary before an
        // independently added note or ordinary text. Keep one in that case.
        var preserve = (dropBefore || dropAfter) && first > 0 && last < body.Length &&
            !char.IsWhiteSpace(body[first - 1]) && !char.IsWhiteSpace(body[last]);
        // When that retained separator precedes another owned marker, it
        // remains synthetic. Hand ownership to the next reference so removing
        // either order restores the authored draft, not an extra space.
        if (preserve && dropBefore && dropAfter) followingMarkerAt = last;
        return body[..first] + (preserve ? " " : "") + body[last..];
    }

    public bool TrySaveReviewDraftReference(string threadId, ComposerDraftWriteGuard guard, string body,
        ComposerReviewDraftReference value, long? expectedRevision, string? replyTurnId, IReadOnlyList<ComposerQueueAttachment> files,
        string? pendingBody = null)
    {
        if (!IsValidReviewDraftReference(value) || expectedRevision is <= 0 or long.MaxValue) return false;
        // A pending editor body is authorized by its original exact stored guard.
        // Do not persist an intermediate body or rewrite either metadata column.
        var previousBody = pendingBody ?? guard.Body ?? "";
        if (expectedRevision is null)
        {
            // Add has no authority to modify any authored body or reuse a marker.
            var addLeading = previousBody.Length > 0 && !char.IsWhiteSpace(previousBody[^1]);
            if (value.AddedLeadingSpace != addLeading || previousBody.Contains(value.Marker, StringComparison.Ordinal) ||
                body != previousBody + (addLeading ? " " : "") + value.Marker + " ") return false;
        }
        else if (body != previousBody || !ContainsOneReviewMarker(body, value.Marker))
            return false;

        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!MatchesReviewDraftGuard(connection, transaction, threadId, guard, replyTurnId, files)) return false;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        AddReviewDraftParameters(command, threadId, value);
        if (expectedRevision is { } revision)
        {
            // Body CAS alone cannot detect another window editing the same note
            // without changing the marker or draft body.
            command.CommandText = """
                UPDATE composer_review_draft_references SET note = $note, revision = revision + 1
                WHERE thread_id = $owner AND reference_id = $id AND revision = $revision AND scope_key = $scope
                  AND marker = $marker AND relative_path = $path AND hunk_header = $header
                  AND diff = $diff AND added_leading_space = $leading;
                """;
            command.Parameters.AddWithValue("$revision", revision);
            if (command.ExecuteNonQuery() != 1 ||
                (body != guard.Body && !WriteReviewDraftBody(connection, transaction, threadId, guard, body))) return false;
        }
        else
        {
            command.CommandText = """
                INSERT INTO composer_review_draft_references
                  (thread_id, reference_id, scope_key, marker, relative_path, hunk_header, note, diff, added_leading_space, revision)
                SELECT $owner, $id, $scope, $marker, $path, $header, $note, $diff, $leading, 1
                WHERE (SELECT count(*) FROM composer_review_draft_references WHERE thread_id = $owner) < $limit
                ON CONFLICT DO NOTHING;
                """;
            command.Parameters.AddWithValue("$limit", MaximumReviewDraftReferences);
            if (command.ExecuteNonQuery() != 1 || !WriteReviewDraftBody(connection, transaction, threadId, guard, body))
                return false;
        }
        transaction.Commit();
        return true;
    }

    public bool TryRemoveReviewDraftReference(string threadId, ComposerDraftWriteGuard guard, string body,
        string referenceId, long expectedRevision, string? replyTurnId, IReadOnlyList<ComposerQueueAttachment> files,
        string? pendingBody = null)
    {
        if (guard.Body is null || expectedRevision <= 0 || !IsLowerHex(referenceId, 32)) return false;
        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!MatchesReviewDraftGuard(connection, transaction, threadId, guard, replyTurnId, files)) return false;

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        command.CommandText = $"""
            SELECT {ReviewDraftReferenceFields} FROM composer_review_draft_references
            WHERE thread_id = $owner AND reference_id = $id AND revision = $revision;
            """;
        command.Parameters.AddWithValue("$owner", threadId);
        command.Parameters.AddWithValue("$id", referenceId);
        command.Parameters.AddWithValue("$revision", expectedRevision);
        ComposerReviewDraftReference active;
        using (var row = command.ExecuteReader())
        {
            if (!row.Read()) return false;
            active = ReadReviewDraftReference(row);
        }
        var previousBody = pendingBody ?? guard.Body;
        if (!IsValidReviewDraftReference(active) ||
            !string.Equals(RemoveReviewDraftMarker(previousBody, active, out var followingMarkerAt), body,
                StringComparison.Ordinal)) return false;

        // Delete before changing body: the generic body trigger removes stale
        // references, so reversing the order could erase the CAS witness.
        command.CommandText = """
            DELETE FROM composer_review_draft_references
            WHERE thread_id = $owner AND reference_id = $id AND revision = $revision;
            """;
        if (command.ExecuteNonQuery() != 1) return false;
        if (followingMarkerAt >= 0)
        {
            command.CommandText = """
                UPDATE composer_review_draft_references
                SET added_leading_space = 1, revision = revision + 1
                WHERE thread_id = $owner AND added_leading_space = 0 AND revision < $maximum
                  AND substr($following, 1, length(marker)) = marker
                  AND instr($preceding, marker) = 0
                  AND instr(substr($following, length(marker) + 1), marker) = 0;
                """;
            command.Parameters.AddWithValue("$preceding", previousBody[..followingMarkerAt]);
            command.Parameters.AddWithValue("$following", previousBody[followingMarkerAt..]);
            command.Parameters.AddWithValue("$maximum", long.MaxValue);
            if (command.ExecuteNonQuery() > 1) return false;
        }
        if (!WriteReviewDraftBody(connection, transaction, threadId, guard, body)) return false;
        transaction.Commit();
        return true;
    }

    private static bool MatchesReviewDraftGuard(SqliteConnection connection, SqliteTransaction transaction, string threadId,
        ComposerDraftWriteGuard guard, string? replyTurnId, IReadOnlyList<ComposerQueueAttachment> files)
    {
        if (guard.ReplyTurnId != replyTurnId || ReadComposerDraftWriteGuard(connection, transaction, threadId) != guard)
            return false;
        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandTimeout = 1;
        check.CommandText = """
            SELECT d.attachments_json FROM threads AS t
            LEFT JOIN composer_drafts AS d ON d.thread_id = t.thread_id
            WHERE t.thread_id = $owner AND NOT EXISTS (
                SELECT 1 FROM thread_ui_state WHERE thread_id = t.thread_id AND is_archived = 1
            );
            """;
        check.Parameters.AddWithValue("$owner", threadId);
        using var row = check.ExecuteReader();
        return row.Read() && ReadSavedComposerDraftAttachments(row, 0).SequenceEqual(files);
    }

    private static bool WriteReviewDraftBody(SqliteConnection connection, SqliteTransaction transaction, string threadId,
        ComposerDraftWriteGuard guard, string body)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        command.Parameters.AddWithValue("$owner", threadId);
        if (body.Length == 0 && guard.ReplyTurnId is null && guard.AttachmentsJson is null)
        {
            command.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $owner;";
        }
        else
        {
            // Do not re-serialize attachments or normalize other metadata, even
            // if its raw representation contains forward-compatible properties.
            command.CommandText = """
                INSERT INTO composer_drafts (thread_id, body) VALUES ($owner, $body)
                ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body;
                """;
            command.Parameters.AddWithValue("$body", body);
        }
        return command.ExecuteNonQuery() == 1;
    }

    private static void AddReviewDraftParameters(SqliteCommand command, string threadId, ComposerReviewDraftReference value)
    {
        command.Parameters.AddWithValue("$owner", threadId);
        command.Parameters.AddWithValue("$id", value.Id);
        command.Parameters.AddWithValue("$scope", value.ScopeKey);
        command.Parameters.AddWithValue("$marker", value.Marker);
        command.Parameters.AddWithValue("$path", value.Path);
        command.Parameters.AddWithValue("$header", value.Header);
        command.Parameters.AddWithValue("$note", value.Note);
        command.Parameters.AddWithValue("$diff", value.Diff);
        command.Parameters.AddWithValue("$leading", value.AddedLeadingSpace ? 1 : 0);
    }

    private static ComposerReviewDraftReference ReadReviewDraftReference(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
            reader.GetString(5), reader.GetString(6), reader.GetInt32(7) == 1, reader.GetInt64(8));

    private static bool ContainsOneReviewMarker(string body, string marker)
    {
        var first = body.IndexOf(marker, StringComparison.Ordinal);
        return first >= 0 && first == body.LastIndexOf(marker, StringComparison.Ordinal);
    }

    private static bool IsValidReviewDraftReference(ComposerReviewDraftReference row) =>
        IsValidReviewDraftMarker(row.Id, row.Marker) && IsLowerHex(row.ScopeKey, 64) &&
        row.Path.Length is > 0 and <= 4096 && !row.Path.Any(char.IsControl) && !row.Path.Contains('\\') &&
        !row.Path.Split('/').Any(part => part is "" or "." or "..") &&
        row.Header.Length is > 0 and <= 4096 && row.Note.Length is > 0 and <= 4000 &&
        !string.IsNullOrWhiteSpace(row.Note) && row.Diff.Length is > 0 and <= 16_384;

    private static bool IsValidReviewDraftMarker(string id, string marker)
    {
        if (!IsLowerHex(id, 32) || marker.Length is < 2 or > 512 || marker[0] != '[') return false;
        var ending = $"](t3-context://v1/review-comment/review-comment_{id})";
        if (!marker.EndsWith(ending, StringComparison.Ordinal)) return false;
        var labelLength = marker.Length - ending.Length - 1;
        if (labelLength <= 0) return false;
        foreach (var ch in marker.AsSpan(1, labelLength))
            if (ch is '[' or ']' || char.IsControl(ch)) return false;
        return true;
    }

    private static bool IsLowerHex(string value, int length) =>
        value.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
