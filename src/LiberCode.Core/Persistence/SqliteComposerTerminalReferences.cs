namespace LiberCode.Core.Persistence;

public sealed record ComposerTerminalReference(string Id, string Marker, int LineStart, int LineEnd, string Text);

public sealed partial class SqliteOrchestrationEngine
{
    public IReadOnlyList<ComposerTerminalReference> ReadTerminalDraftReferences(string threadId)
    {
        using var connection = OpenConnection();
        using var read = connection.CreateCommand();
        read.CommandTimeout = 1;
        read.CommandText = """
            SELECT r.reference_id, r.marker, r.line_start, r.line_end, r.snapshot
            FROM composer_terminal_references r JOIN composer_drafts d ON d.thread_id = r.thread_id
            WHERE r.thread_id = $owner AND instr(d.body, r.marker) > 0
            ORDER BY instr(d.body, r.marker), r.reference_id;
            """;
        read.Parameters.AddWithValue("$owner", threadId);
        using var rows = read.ExecuteReader();
        var references = new List<ComposerTerminalReference>();
        while (rows.Read())
            references.Add(new(rows.GetString(0), rows.GetString(1), rows.GetInt32(2), rows.GetInt32(3), rows.GetString(4)));
        return references;
    }

    public bool TryInsertTerminalDraftReference(string threadId, ComposerDraftWriteGuard expected, string body,
        ComposerTerminalReference reference, string? replyTurnId, IReadOnlyList<ComposerQueueAttachment> files)
    {
        if (reference.Text.Length is 0 or > 16_384 || reference.LineStart < 1 || reference.LineEnd < reference.LineStart ||
            !Guid.TryParseExact(reference.Id, "N", out _) || !reference.Marker.EndsWith(
                $"(t3-context://v1/terminal/{reference.Id})", StringComparison.Ordinal) ||
            !body.Contains(reference.Marker, StringComparison.Ordinal)) return false;

        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        if (ReadComposerDraftWriteGuard(connection, transaction, threadId) != expected ||
            WriteComposerDraft(connection, transaction, threadId, body, replyTurnId, files) != 1) return false;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO composer_terminal_references (thread_id, reference_id, marker, line_start, line_end, snapshot)
            VALUES ($owner, $id, $marker, $first, $last, $text);
            """;
        insert.Parameters.AddWithValue("$owner", threadId);
        insert.Parameters.AddWithValue("$id", reference.Id);
        insert.Parameters.AddWithValue("$marker", reference.Marker);
        insert.Parameters.AddWithValue("$first", reference.LineStart);
        insert.Parameters.AddWithValue("$last", reference.LineEnd);
        insert.Parameters.AddWithValue("$text", reference.Text);
        insert.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }
}
