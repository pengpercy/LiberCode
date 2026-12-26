using System.Text;
using System.Text.Json;

namespace LiberCode.Core.Projects;

// Linux root editor workspace discovery: first schema-valid ordinary local
// metadata file, not the first filename. The read path never follows links
// or falls back to opening a special file if the native helper is absent.
internal static class ProjectCodeWorkspace
{
    private const int MaximumRootEntries = 4096;
    private const int MaximumWorkspaceFiles = 32;
    internal sealed record Folder(string? Path, string? Name);

    internal static IReadOnlyList<Folder> ReadFolders(string root, int limit)
    {
        if (!ProjectContentSearch.IsSupported) return [];
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var names = new List<string>();
            var count = 0;
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false
            };
            foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
            {
                budget.Token.ThrowIfCancellationRequested();
                // Refuse a truncated name set instead of choosing an arbitrary
                // later workspace whose earlier candidate wasn't observed.
                if (++count > MaximumRootEntries) return [];
                if (!ProjectContentSearch.IsCodeWorkspaceName(entry.Name)) continue;
                if (names.Count == MaximumWorkspaceFiles) return [];
                names.Add(entry.Name);
            }
            foreach (var name in names.Order(StringComparer.Ordinal))
            {
                var result = ProjectContentSearch.ReadProjectWorkspaceAsync(root, name, budget.Token)
                    .ConfigureAwait(false).GetAwaiter().GetResult();
                if (result is not { Status: ProjectContentSearch.ProjectConfigStatus.Read, Bytes: { Length: < 131072 } bytes })
                    continue; // Keep the original strict < 128 KiB workspace cap.
                if (Parse(bytes, limit) is { } folders) return folders;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        { }
        return [];
    }

    private static IReadOnlyList<Folder>? Parse(byte[] bytes, int limit)
    {
        try
        {
            // Match JSON stream input's accepted UTF-8 BOM. Strict decoder
            // rejects malformed UTF-8 before any candidate path is published.
            ReadOnlyMemory<byte> json = bytes;
            if (json.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            _ = new UTF8Encoding(false, true).GetCharCount(json.Span);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("folders", out var entries) ||
                entries.ValueKind != JsonValueKind.Array) return null;
            var result = new List<Folder>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object ||
                    entry.TryGetProperty("path", out var path) && path.ValueKind != JsonValueKind.String ||
                    entry.TryGetProperty("name", out var name) && name.ValueKind != JsonValueKind.String)
                    return null;
                // Validate all entries before choosing this file. Keep the
                // previous native folder-count and path-resolution policy.
                var pathValue = entry.TryGetProperty("path", out path) ? path.GetString() : null;
                var nameValue = entry.TryGetProperty("name", out name) ? name.GetString() : null;
                if (result.Count < limit) result.Add(new(pathValue, nameValue));
            }
            return result; // A schema-valid empty folders array is authoritative.
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or InvalidOperationException)
        { return null; }
    }
}
