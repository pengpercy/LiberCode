using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ThreadFolderPromotion(string ProjectId, string Title, string Folder, IReadOnlyList<ThreadRecord> Threads);

internal sealed record FolderPromotionReceipt(string SourceProject, string[] MemberIds);

[JsonSerializable(typeof(FolderPromotionReceipt))]
internal sealed partial class FolderPromotionJson : JsonSerializerContext;

public sealed partial class SqliteOrchestrationEngine
{
    private const string FolderPromotionSource = "project.promoted-from:";

    public bool IsPromotedFolderProject(string projectId) => ReadSetting(FolderPromotionSource + projectId) is not null;

    /// <summary>Promotes an unregistered local folder, without moving any files or starting any bound task.</summary>
    public ThreadFolderPromotion? PromoteThreadFolder(string threadId, string expectedProjectId, string expectedFolder)
    {
        lock (_sync)
        {
            // Separate, unpooled connection; the attachment must not leak to normal readers.
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = new Uri(DatabasePath).AbsoluteUri + "?mode=rw", Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 1 }.ToString());
            connection.Open();
            var schedules = DatabasePath + ".schedules.db";
            var hasSchedules = File.Exists(schedules);
            if (hasSchedules)
            {
                if ((File.GetAttributes(schedules) & FileAttributes.ReparsePoint) != 0) return null;
                using var attach = connection.CreateCommand();
                attach.CommandText = "ATTACH DATABASE $path AS folder_promotion_schedules;";
                attach.Parameters.AddWithValue("$path", new Uri(schedules).AbsoluteUri + "?mode=rw");
                attach.ExecuteNonQuery();
            }

            using var tx = connection.BeginTransaction(deferred: false);
            var primary = LoadThreadInternal(connection, tx, threadId);
            if (primary is null || primary.ThreadId != threadId) return null;
            string? Setting(string key)
            {
                using var select = connection.CreateCommand();
                select.Transaction = tx;
                select.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
                select.Parameters.AddWithValue("$key", key);
                return select.ExecuteScalar() as string;
            }
            var currentRoot = Setting("project.location:" + primary.ProjectId);
            var receipt = Setting(FolderPromotionSource + primary.ProjectId) is { } stored
                ? JsonSerializer.Deserialize(stored, FolderPromotionJson.Default.FolderPromotionReceipt) : null;
            var existing = receipt is { MemberIds: not null } && receipt.MemberIds.Contains(threadId, StringComparer.Ordinal) &&
                ProjectWorkspace.PathComparer.Equals(currentRoot, expectedFolder);
            string originalProject;
            string newProject;
            if (existing)
            {
                originalProject = receipt!.SourceProject;
                newProject = primary.ProjectId;
                if (expectedProjectId != newProject && expectedProjectId != originalProject) return null;
            }
            else
            {
                if (primary.ProjectId != expectedProjectId || string.IsNullOrWhiteSpace(currentRoot) ||
                    !Path.IsPathFullyQualified(expectedFolder) || !Directory.Exists(expectedFolder) ||
                    ProjectWorkspace.PathComparer.Equals(currentRoot, expectedFolder) ||
                    !ProjectWorkspace.ContainsFolder(currentRoot, expectedFolder))
                    return null;
                var config = ProjectConfiguration.Read(Setting(ProjectConfiguration.SettingKey(expectedProjectId)));
                if (config.Archived || config.RemoteHost is { Length: > 0 }) return null;

                using var check = connection.CreateCommand();
                check.Transaction = tx;
                check.CommandText = """
                    SELECT 1 FROM thread_ui_state WHERE thread_id = $thread AND worktree_path = $folder
                      AND NOT EXISTS (SELECT 1 FROM managed_worktrees WHERE workspace_path = $folder)
                      AND NOT EXISTS (SELECT 1 FROM app_settings WHERE key GLOB 'project.location:*' AND value = $folder);
                    """;
                check.Parameters.AddWithValue("$folder", expectedFolder);
                check.Parameters.AddWithValue("$thread", threadId);
                if (check.ExecuteScalar() is null) return null;
                originalProject = expectedProjectId;
                // Stable across a reply lost or a retry after an interrupted two-database commit.
                newProject = "promoted-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    originalProject + "\0" + expectedFolder))).ToLowerInvariant();
            }

            var title = existing ? primary.ProjectName : primary.Title;
            var members = new List<ThreadRecord>();
            using (var read = connection.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = existing
                    ? "SELECT t.payload_json, t.updated_at, t.thread_id FROM threads t WHERE t.project_id = $project;"
                    : """
                        SELECT t.payload_json, t.updated_at, t.thread_id FROM threads t
                        JOIN thread_ui_state s ON t.thread_id = s.thread_id
                        WHERE t.project_id = $project AND s.worktree_path = $folder;
                        """;
                read.Parameters.AddWithValue("$project", existing ? newProject : originalProject);
                if (!existing) read.Parameters.AddWithValue("$folder", expectedFolder);
                using var rows = read.ExecuteReader();
                while (rows.Read())
                {
                    if (existing && !receipt!.MemberIds.Contains(rows.GetString(2), StringComparer.Ordinal)) continue;
                    if (ReadThread(rows) is not { } member || member.ThreadId != rows.GetString(2) ||
                        member.ProjectId != (existing ? newProject : originalProject) ||
                        !existing && member.Status is (ThreadStatus.Preparing or ThreadStatus.Queued or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting))
                        return null;
                    members.Add(member);
                }
            }
            if (!members.Any(member => member.ThreadId == threadId)) return null;

            if (!existing)
            {
                using var project = connection.CreateCommand();
                project.Transaction = tx;
                project.CommandText = """
                    INSERT INTO app_settings (key, value) VALUES
                        ($locationKey, $folder), ($settingsKey, $settings), ($receiptKey, $source);
                    """;
                project.Parameters.AddWithValue("$locationKey", "project.location:" + newProject);
                project.Parameters.AddWithValue("$folder", expectedFolder);
                project.Parameters.AddWithValue("$settingsKey", ProjectConfiguration.SettingKey(newProject));
                project.Parameters.AddWithValue("$settings", new ProjectConfiguration { Title = title }.Serialize());
                project.Parameters.AddWithValue("$receiptKey", FolderPromotionSource + newProject);
                project.Parameters.AddWithValue("$source", JsonSerializer.Serialize(
                    new FolderPromotionReceipt(originalProject, members.Select(member => member.ThreadId).ToArray()),
                    FolderPromotionJson.Default.FolderPromotionReceipt));
                project.ExecuteNonQuery();

                using var move = connection.CreateCommand();
                move.Transaction = tx;
                move.CommandText = """
                    UPDATE threads SET project_id = $new, payload_json = $payload WHERE thread_id = $thread;
                    UPDATE thread_ui_state SET worktree_path = NULL WHERE thread_id = $thread;
                    """;
                move.Parameters.AddWithValue("$new", newProject);
                var id = move.Parameters.Add("$thread", SqliteType.Text);
                var payload = move.Parameters.Add("$payload", SqliteType.Text);
                for (var i = 0; i < members.Count; i++)
                {
                    var moved = members[i] with { ProjectId = newProject, ProjectName = title,
                        ProjectMonogram = title.Length >= 2 ? title[..2].ToUpperInvariant() : title.ToUpperInvariant() };
                    id.Value = moved.ThreadId;
                    payload.Value = JsonSerializer.Serialize(moved, LiberCodeJsonContext.Default.ThreadRecord);
                    move.ExecuteNonQuery();
                    members[i] = moved;
                }
            }
            if (hasSchedules)
            {
                // Transactional under application errors; also reapply on an
                // idempotent retry, since WAL is not crash-atomic across files.
                using var fixTasks = connection.CreateCommand();
                fixTasks.Transaction = tx;
                fixTasks.CommandText = """
                    UPDATE folder_promotion_schedules.local_scheduled_tasks
                    SET project_id = $new, definition_revision = lower(hex(randomblob(16)))
                    WHERE project_id = $source AND (environment_host IS NULL OR environment_host = '')
                      AND destination_thread_id = $member;
                    """;
                fixTasks.Parameters.AddWithValue("$new", newProject);
                fixTasks.Parameters.AddWithValue("$source", originalProject);
                var target = fixTasks.Parameters.Add("$member", SqliteType.Text);
                foreach (var member in members)
                {
                    target.Value = member.ThreadId;
                    fixTasks.ExecuteNonQuery();
                }
            }
            tx.Commit();
            return new(newProject, title, expectedFolder, existing ? [] : members);
        }
    }
}
