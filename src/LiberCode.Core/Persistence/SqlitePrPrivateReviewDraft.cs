using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

// This is a private, inert local editor receipt. It is not a GitHub action,
// a pending submission, or a source/line reference.
public sealed record PrPrivateDraftScope(string ProjectId, string Checkout,
    string RepositoryHost, string RepositoryPath, int Number, string Head);

public sealed record PrPrivateDraftReceipt(PrPrivateDraftScope Scope, string? Raw,
    string Summary, string CommentBody, string? Revision);

public sealed partial class SqliteOrchestrationEngine
{
    private const string PrPrivateDraftPrefix = "private.pr-review-draft:v1:";
    public const int PrPrivateDraftFieldLimit = 4096;
    private const int PrPrivateDraftRawLimit = 65536;
    private const int PrPrivateDraftLimit = 128;

    public PrPrivateDraftReceipt? ReadPrivatePrDraft(PrPrivateDraftScope scope, string threadId)
    {
        if (!ValidPrPrivateScope(scope)) return null;
        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: true);
        if (!OwnsPrivatePrDraft(connection, transaction, scope, threadId) ||
            !TryReadPrivatePrValue(connection, transaction, PrivatePrDraftKey(scope), PrPrivateDraftRawLimit, out var raw))
            return null;
        return DecodePrivatePrDraft(scope, raw);
    }

    public PrPrivateDraftReceipt? TrySavePrivatePrDraft(PrPrivateDraftReceipt expected,
        string threadId, string summary, string commentBody)
    {
        var scope = expected.Scope;
        if (!ValidPrPrivateScope(scope) || !ValidPrivatePrText(summary) || !ValidPrivatePrText(commentBody) ||
            DecodePrivatePrDraft(scope, expected.Raw) != expected ||
            summary == expected.Summary && commentBody == expected.CommentBody)
            return null;
        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!OwnsPrivatePrDraft(connection, transaction, scope, threadId)) return null;
        var key = PrivatePrDraftKey(scope);
        if (!TryReadPrivatePrValue(connection, transaction, key, PrPrivateDraftRawLimit, out var current)) return null;
        // Raw equality and an immutable revision distinguish empty/absent and
        // same-content ABA; stale or malformed records are never repaired.
        if (current != expected.Raw || DecodePrivatePrDraft(scope, current) != expected) return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (current is null)
        {
            command.CommandText = "SELECT count(*) FROM app_settings WHERE substr(key,1,length($prefix))=$prefix;";
            command.Parameters.AddWithValue("$prefix", PrPrivateDraftPrefix);
            if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) >= PrPrivateDraftLimit) return null;
            command.Parameters.Clear();
        }
        var revision = Guid.NewGuid().ToString("N");
        var raw = EncodePrivatePrDraft(scope, summary, commentBody, revision);
        if (Encoding.UTF8.GetByteCount(raw) > PrPrivateDraftRawLimit) return null;
        command.CommandText = current is null
            ? "INSERT INTO app_settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO NOTHING;"
            : "UPDATE app_settings SET value=$value WHERE key=$key AND value=$old;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", raw);
        if (current is not null) command.Parameters.AddWithValue("$old", current);
        if (command.ExecuteNonQuery() != 1) return null;
        transaction.Commit();
        return new(scope, raw, summary, commentBody, revision);
    }

    private static string PrivatePrDraftKey(PrPrivateDraftScope scope) =>
        PrPrivateDraftPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0",
            scope.ProjectId, scope.Checkout, scope.RepositoryHost, scope.RepositoryPath,
            scope.Number.ToString(CultureInfo.InvariantCulture), scope.Head))));

    private static bool ValidPrPrivateScope(PrPrivateDraftScope scope) =>
        scope.ProjectId is { Length: > 0 and <= 200 } && ValidPrivatePrText(scope.ProjectId) && !scope.ProjectId.Any(char.IsControl) &&
        scope.Checkout is { Length: > 0 and <= 4096 } && ValidPrivatePrText(scope.Checkout) && !scope.Checkout.Any(char.IsControl) &&
        Path.IsPathFullyQualified(scope.Checkout) && scope.RepositoryHost == "github.com" &&
        ComposerPullRequestMatches.Repository.FromVerifiedRoute(scope.RepositoryHost + "/" + scope.RepositoryPath) is { } repo &&
        repo.Host == scope.RepositoryHost && repo.Path == scope.RepositoryPath && scope.Number > 0 &&
        scope.Head is { Length: 40 or 64 } && scope.Head.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
        !scope.Head.All(c => c == '0');

    private static bool ValidPrivatePrText(string? text)
    {
        if (text is null || text.Length > PrPrivateDraftFieldLimit) return false;
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control && rune.Value is not ('\r' or '\n' or '\t'))
                return false;
            remaining = remaining[consumed..];
        }
        return true;
    }

    private static bool TryReadPrivatePrValue(SqliteConnection connection, SqliteTransaction transaction,
        string key, int byteLimit, out string? raw)
    {
        raw = null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT CASE WHEN typeof(value)='text' AND length(CAST(value AS BLOB)) <= $limit THEN value END
            FROM app_settings WHERE key=$key;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$limit", byteLimit);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return true; // genuinely absent
        if (reader.IsDBNull(0)) return false; // present, malformed/oversized
        raw = reader.GetString(0);
        return true;
    }

    private static bool OwnsPrivatePrDraft(SqliteConnection connection, SqliteTransaction transaction,
        PrPrivateDraftScope scope, string threadId)
    {
        // No checkout inspection, repository probe or PR call is performed.
        // Recheck durable local root/ownership in the same transaction.
        if (threadId.Length is 0 or > 200 || LoadThreadInternal(connection, transaction, threadId) is not
            { ImportedConversation: null, LocalSideChatParentId: null, IsBorrowedWorktree: false,
                ForkedFrom: null, IsSettled: false, ImportedOmittedMessageCount: 0, InteractionMode: InteractionMode.Default,
                Status: ThreadStatus.Idle or ThreadStatus.Completed } thread || thread.ThreadId != threadId ||
            thread.ProjectId != scope.ProjectId ||
            !TryReadPrivatePrValue(connection, transaction, "project.location:" + scope.ProjectId, 16384, out var location) ||
            location != scope.Checkout)
            return false;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
            WHERE t.thread_id=$thread AND t.project_id=$project
              AND COALESCE(u.is_archived,0)=0 AND COALESCE(u.is_settled,0)=0
              AND COALESCE(u.worktree_path,'')='' AND u.snoozed_until IS NULL
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id=t.thread_id)
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.parent_id=t.thread_id AND
                CASE WHEN NOT json_valid(d.payload_json) THEN 1
                  WHEN json_type(d.payload_json) != 'object' THEN 1
                  WHEN (SELECT count(*) FROM json_each(d.payload_json) WHERE key='State') != 1 OR
                       (SELECT count(*) FROM json_each(d.payload_json) WHERE key='State' AND type='integer') != 1 THEN 1
                  ELSE COALESCE(json_extract(d.payload_json,'$.State'),-1)
                    NOT IN ($done,$failed,$cancelled,$interrupted) END);
            """;
        command.Parameters.AddWithValue("$thread", threadId);
        command.Parameters.AddWithValue("$project", scope.ProjectId);
        command.Parameters.AddWithValue("$done", (int)DelegatedTaskState.Completed);
        command.Parameters.AddWithValue("$failed", (int)DelegatedTaskState.Failed);
        command.Parameters.AddWithValue("$cancelled", (int)DelegatedTaskState.Cancelled);
        command.Parameters.AddWithValue("$interrupted", (int)DelegatedTaskState.Interrupted);
        if (command.ExecuteScalar() is null ||
            !TryReadPrivatePrValue(connection, transaction, "project.settings:" + scope.ProjectId, 262144, out var config))
            return false;
        if (config is null) return true;
        try
        {
            using var document = JsonDocument.Parse(config);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() ==
                    root.EnumerateObject().Count() &&
                (!root.TryGetProperty("archived", out var archived) || archived.ValueKind == JsonValueKind.False) &&
                (!root.TryGetProperty("remoteHost", out var remote) || remote.ValueKind == JsonValueKind.Null ||
                    remote.ValueKind == JsonValueKind.String && remote.GetString() == "") &&
                JsonSerializer.Deserialize(config, ProjectConfigurationJson.Default.ProjectConfiguration) is { Archived: false } decoded &&
                string.IsNullOrEmpty(decoded.RemoteHost);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    private static PrPrivateDraftReceipt? DecodePrivatePrDraft(PrPrivateDraftScope scope, string? raw)
    {
        if (raw is null) return new(scope, null, "", "", null);
        if (raw.Length > PrPrivateDraftRawLimit) return null;
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            string? Text(string key) => root.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Count() != 9 ||
                root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != 9 ||
                Text("projectId") != scope.ProjectId || Text("checkout") != scope.Checkout ||
                Text("repositoryHost") != scope.RepositoryHost || Text("repositoryPath") != scope.RepositoryPath ||
                !root.TryGetProperty("number", out var number) || number.ValueKind != JsonValueKind.Number ||
                !number.TryGetInt32(out var actualNumber) || actualNumber != scope.Number ||
                Text("head") != scope.Head || Text("revision") is not { Length: 32 } revision ||
                !Guid.TryParseExact(revision, "N", out var id) || id == Guid.Empty ||
                Text("summary") is not { } summary || !ValidPrivatePrText(summary) ||
                Text("commentBody") is not { } comment || !ValidPrivatePrText(comment)) return null;
            return new(scope, raw, summary, comment, revision);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private static string EncodePrivatePrDraft(PrPrivateDraftScope scope, string summary, string commentBody, string revision)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("projectId", scope.ProjectId);
            writer.WriteString("checkout", scope.Checkout);
            writer.WriteString("repositoryHost", scope.RepositoryHost);
            writer.WriteString("repositoryPath", scope.RepositoryPath);
            writer.WriteNumber("number", scope.Number);
            writer.WriteString("head", scope.Head);
            writer.WriteString("summary", summary);
            writer.WriteString("commentBody", commentBody);
            writer.WriteString("revision", revision);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
