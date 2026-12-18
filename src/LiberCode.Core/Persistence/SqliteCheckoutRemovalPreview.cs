
namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // Read only the listable local root count for the exact registered checkout.
    // Child and archived records are affected by deletion but not counted here.
    public int? ReadLocalCheckoutListedThreadCount(string projectId, string location)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(location)) return null;
        using var connection = OpenSchemaReader(DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            SELECT (SELECT COUNT(*) FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
                    WHERE t.project_id = $id AND COALESCE(u.is_archived,0) = 0
                      AND CASE WHEN json_valid(t.payload_json)
                          THEN json_extract(t.payload_json,'$.localSideChatParentId') IS NULL ELSE 0 END
                      AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id))
            FROM app_settings loc LEFT JOIN app_settings p ON p.key = 'project.settings:' || $id
            WHERE loc.key = 'project.location:' || $id AND loc.value = $location
              AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value)
                       THEN COALESCE(json_extract(p.value,'$.remoteHost'),'') = '' ELSE 0 END;
            """;
        command.Parameters.AddWithValue("$id", projectId);
        command.Parameters.AddWithValue("$location", location);
        return command.ExecuteScalar() is long count and >= 0 and <= int.MaxValue ? (int)count : null;
    }
}
