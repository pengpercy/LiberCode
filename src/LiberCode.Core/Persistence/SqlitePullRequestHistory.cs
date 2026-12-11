using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const int OfflinePrListLimit = 20;

    // Encode the scope before using it in the exact-prefix delete: project IDs
    // are opaque, so delimiters or wildcard characters cannot widen a clear.
    private static string OfflinePullRequestScope(string projectId) =>
        "cache.pr-list:v1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(projectId))) + ":";

    private static string OfflinePullRequestKey(string projectId, string checkout, ComposerPullRequestMatches.Repository repository) =>
        OfflinePullRequestScope(projectId) +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(checkout + "\n" + repository.Host + "/" + repository.Path)));

    /// <summary>Only PR list metadata is retained; details, comments and checks are not written to disk.</summary>
    public void SaveOfflinePullRequestList(string projectId, string checkout, string verifiedRepository,
        IReadOnlyList<PullRequestDetail> items)
    {
        if (ComposerPullRequestMatches.Repository.FromVerifiedRoute(verifiedRepository) is not { } repository) return;
        var rows = items.Where(item => ComposerPullRequestMatches.FromRepositorySnapshot(repository, item) is not null)
            .DistinctBy(item => item.Number).Take(OfflinePrListLimit)
            .Select(item => new OfflinePullRequestRow(item.Number, item.Title[..Math.Min(item.Title.Length, 512)],
                item.State, item.Url, item.UpdatedAt)).ToArray();
        // Do not let a late refresh recreate cache after its local project was removed.
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            INSERT INTO app_settings (key, value)
            SELECT $key, $value WHERE EXISTS (SELECT 1 FROM threads WHERE project_id = $project)
                OR EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("$key", OfflinePullRequestKey(projectId, checkout, repository));
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(rows, OfflinePullRequestJson.Default.OfflinePullRequestRowArray));
        command.Parameters.AddWithValue("$project", projectId);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<PullRequestDetail>? ReadOfflinePullRequestList(string projectId, string checkout, string verifiedRepository)
    {
        if (ComposerPullRequestMatches.Repository.FromVerifiedRoute(verifiedRepository) is not { } repository) return null;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        command.Parameters.AddWithValue("$key", OfflinePullRequestKey(projectId, checkout, repository));
        if (command.ExecuteScalar() is not string raw || raw.Length > 100_000) return null;
        try
        {
            var rows = JsonSerializer.Deserialize(raw, OfflinePullRequestJson.Default.OfflinePullRequestRowArray);
            return rows?.Take(OfflinePrListLimit).Where(row => row is { Title: not null, State: not null, Url: not null })
                .Select(row => new PullRequestDetail(row.Number, row.Title, row.State, row.Url, repository.Path,
                    "", "", "", 0, 0, 0, "", row.UpdatedAt))
                .Where(item => ComposerPullRequestMatches.FromRepositorySnapshot(repository, item) is not null)
                .ToArray();
        }
        catch (JsonException) { return null; }
    }
}

internal sealed record OfflinePullRequestRow(int Number, string Title, string State, string Url, DateTimeOffset? UpdatedAt);

[JsonSerializable(typeof(OfflinePullRequestRow[]))]
internal sealed partial class OfflinePullRequestJson : JsonSerializerContext;
