using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

/// <summary>Reads display-only Claude tasks for a locally confirmed resumed session.</summary>
internal static class ClaudeStoredTaskList
{
    private const int MaxTaskFileBytes = 64 * 1024;
    private const int MaxDirectoryEntries = 1_024;

    internal static IEnumerable<(string Id, ProviderPlanStep Step)> Read(ProcessStartInfo launch,
        string ownerId, string resumedSessionId)
    {
        if (!SafeId(resumedSessionId)) return [];
        try
        {
            launch.Environment.TryGetValue("CLAUDE_CONFIG_DIR", out var configuredHome);
            var home = string.IsNullOrWhiteSpace(configuredHome)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude")
                : Path.GetFullPath(configuredHome.Trim(), Path.GetFullPath(launch.WorkingDirectory));
            if (!Path.IsPathFullyQualified(home) || home.StartsWith("//", StringComparison.Ordinal) ||
                home.StartsWith(@"\\", StringComparison.Ordinal) || !PlainDirectory(home))
                return [];
            var tasks = Path.Combine(home, "tasks");
            if (!PlainDirectory(tasks)) return [];
            launch.Environment.TryGetValue("CLAUDE_CODE_TASK_LIST_ID", out var configuredList);
            if (!string.IsNullOrWhiteSpace(configuredList))
                return SafeId(configuredList.Trim()) ? ReadDirectory(Path.Combine(tasks, configuredList.Trim())) : [];

            // Native workspace IDs use the "thread:" prefix. Claude's on-disk
            // task directories replace that namespace separator with "-".
            var listId = ownerId.StartsWith("thread:", StringComparison.Ordinal) ? "thread-" + ownerId[7..] : ownerId;
            if (!SafeId(listId)) return [];
            var ownerList = Path.Combine(tasks, listId);
            // The old native session layout is a read-only compatibility path,
            // used only when no current list directory already exists.
            try
            {
                _ = File.GetAttributes(ownerList);
                return ReadDirectory(ownerList);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            return ReadDirectory(Path.Combine(tasks, resumedSessionId));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static IReadOnlyList<(string Id, ProviderPlanStep Step)> ReadDirectory(string directory)
    {
        if (!PlainDirectory(directory)) return [];
        var files = Directory.EnumerateFileSystemEntries(directory).Take(MaxDirectoryEntries + 1).ToArray();
        if (files.Length > MaxDirectoryEntries) return [];
        var rows = new List<(string Id, ProviderPlanStep Step)>();
        var characters = 0;
        foreach (var file in files.Where(path => TaskNumber(path) >= 0).OrderBy(TaskNumber).ThenBy(Path.GetFileName, StringComparer.Ordinal))
        {
            if (rows.Count == ProviderTurnPlanProjection.MaximumSteps) break;
            if (ReadTask(file) is not { } row || row.Step.Text.Length > ProviderTurnPlanProjection.MaximumChecklistCharacters - characters)
                continue;
            rows.Add(row);
            characters += row.Step.Text.Length;
        }
        return rows;
    }

    private static (string Id, ProviderPlanStep Step)? ReadTask(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                info.Length is <= 0 or > MaxTaskFileBytes)
                return null;
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > MaxTaskFileBytes) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) return null;
            using var parsed = JsonDocument.Parse(bytes);
            var task = parsed.RootElement;
            var expectedId = Path.GetFileNameWithoutExtension(path);
            if (task.Text("id") != expectedId || task.Field("metadata").Field("_internal").ValueKind == JsonValueKind.True ||
                task.Text("subject")?.Trim() is not { Length: > 0 and <= ProviderTurnPlanProjection.MaximumStepCharacters } subject ||
                subject.Any(char.IsControl))
                return null;
            var status = task.Text("status") switch
            {
                "pending" => ProviderPlanStepStatus.Pending,
                "in_progress" => ProviderPlanStepStatus.InProgress,
                "completed" => ProviderPlanStepStatus.Completed,
                _ => (ProviderPlanStepStatus?)null,
            };
            return status is { } value ? (expectedId, new(subject, value) { Id = "task-" + expectedId }) : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static long TaskNumber(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return Path.GetExtension(path) == ".json" && name.Length is > 0 and <= 19 && name.All(char.IsAsciiDigit) &&
            long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number : -1;
    }

    private static bool PlainDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static bool SafeId(string value) => value.Length is > 0 and <= 200 &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');
}
