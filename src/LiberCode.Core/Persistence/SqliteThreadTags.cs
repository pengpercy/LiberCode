namespace LiberCode.Core.Persistence;

public enum ThreadTagChange
{
    Applied,
    Unchanged,
    InvalidTag,
    ThreadUnavailable,
}

public sealed partial class SqliteOrchestrationEngine
{
    public const int ThreadTagMaxLength = 64;

    private const string ThreadTagsSchema = """
        CREATE TABLE IF NOT EXISTS thread_tags (
            tag_order INTEGER PRIMARY KEY,
            thread_id TEXT NOT NULL,
            tag TEXT NOT NULL COLLATE BINARY,
            UNIQUE (thread_id, tag)
        );
        CREATE INDEX IF NOT EXISTS idx_thread_tags_order ON thread_tags(thread_id, tag_order);
        CREATE INDEX IF NOT EXISTS idx_thread_tags_lookup ON thread_tags(tag, thread_id);
        CREATE TRIGGER IF NOT EXISTS cleanup_deleted_thread_tags
        AFTER DELETE ON threads
        BEGIN
            DELETE FROM thread_tags WHERE thread_id = OLD.thread_id;
        END;
        """;

    /// <summary>Tags match by exact spelling and case after trimming.</summary>
    public static string? NormalizeThreadTag(string? input)
    {
        var tag = input?.Trim();
        if (tag is null || tag.Length is 0 or > ThreadTagMaxLength)
            return null;
        for (var i = 0; i < tag.Length; i++)
        {
            if (char.IsControl(tag[i]) || tag[i] is '\u2028' or '\u2029')
                return null;
            if (char.IsHighSurrogate(tag[i]) && i + 1 < tag.Length && char.IsLowSurrogate(tag[i + 1]))
                i++;
            else if (char.IsSurrogate(tag[i]))
                return null;
        }

        return tag;
    }

    public IReadOnlyList<string> ReadThreadTags(string threadId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT tag FROM thread_tags WHERE thread_id = $id ORDER BY tag_order;";
        cmd.Parameters.AddWithValue("$id", threadId);
        using var reader = cmd.ExecuteReader();
        var tags = new List<string>();
        while (reader.Read())
            tags.Add(reader.GetString(0));
        return tags;
    }

    public IReadOnlySet<string> ReadThreadIdsWithTag(string? input)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (NormalizeThreadTag(input) is not { } tag) return ids;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT thread_id FROM thread_tags WHERE tag = $tag;";
        cmd.Parameters.AddWithValue("$tag", tag);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    public IReadOnlySet<string> ReadThreadIdsWithAnyTag(IReadOnlyList<string> tags)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (tags.Count == 0) return ids;
        var exactTags = tags.ToHashSet(StringComparer.Ordinal);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT tag, thread_id FROM thread_tags;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            if (exactTags.Contains(reader.GetString(0))) ids.Add(reader.GetString(1));
        return ids;
    }

    // One query, independent of the size of the project selection. Filter by
    // stable thread IDs rather than by editable titles or device labels.
    public IReadOnlyList<string> ReadThreadTagsInScope(IReadOnlySet<string> threadIds)
    {
        if (threadIds.Count == 0) return [];
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT tag, thread_id FROM thread_tags ORDER BY tag COLLATE BINARY;";
        using var reader = cmd.ExecuteReader();
        var tags = new SortedSet<string>(StringComparer.Ordinal);
        while (reader.Read())
            if (threadIds.Contains(reader.GetString(1)))
                tags.Add(reader.GetString(0));
        return tags.ToArray();
    }

    /// <summary>Adds or removes one exact tag without replacing any other tags or touching thread activity.</summary>
    public ThreadTagChange SetThreadTag(string threadId, string? input, bool tagged)
    {
        if (NormalizeThreadTag(input) is not { } tag)
            return ThreadTagChange.InvalidTag;
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction(deferred: false);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$id", threadId);
            cmd.CommandText = "SELECT 1 FROM threads WHERE thread_id = $id;";
            if (cmd.ExecuteScalar() is null)
                return ThreadTagChange.ThreadUnavailable;

            cmd.Parameters.AddWithValue("$tag", tag);
            cmd.CommandText = tagged
                ? "INSERT INTO thread_tags (thread_id, tag) VALUES ($id, $tag) ON CONFLICT (thread_id, tag) DO NOTHING;"
                : "DELETE FROM thread_tags WHERE thread_id = $id AND tag = $tag;";
            var result = cmd.ExecuteNonQuery() == 1 ? ThreadTagChange.Applied : ThreadTagChange.Unchanged;
            tx.Commit();
            return result;
        }
    }
}
