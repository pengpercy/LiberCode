using System.Buffers.Binary;

namespace LiberCode.Core.Preview;

public sealed record WorkspaceSqliteTablePreview(string Name, long RowCount, bool RowCountCapped, XlsxSheetPreview Grid);

/// <summary>Bounded, ordinary local SQLite snapshots only. This is not a live database view or a SQL console.</summary>
public static class WorkspaceSqliteSnapshotPreview
{
    private const int MaximumDirectoryEntries = 8192;

    // A directory's entry names are metadata only. In particular, do not
    // open or follow a sidecar, even a dangling link or a directory.
    public static async Task<bool> HasNoAdjacentStateFilesAsync(string path, string root, string identity,
        CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(identity) || await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, root, [root], token) != identity) return false;
        try
        {
            var full = LocalMediaPreviewSource.CanonicalMediaPath(path);
            var parent = Path.GetDirectoryName(full);
            var leaf = Path.GetFileName(full);
            if (parent is null || string.IsNullOrEmpty(leaf)) return false;
            var count = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false, IgnoreInaccessible = false,
                AttributesToSkip = 0, ReturnSpecialDirectories = false
            };
            foreach (var entry in Directory.EnumerateFileSystemEntries(parent, "*", options))
            {
                token.ThrowIfCancellationRequested();
                if (++count > MaximumDirectoryEntries) return false;
                var name = Path.GetFileName(entry);
                // Case aliases are conservatively refused on all filesystems.
                if (string.Equals(name, leaf + "-wal", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, leaf + "-shm", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, leaf + "-journal", StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException) { return false; }
        return await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, root, [root], token) == identity;
    }

    public static bool IsCompleteRollbackSnapshot(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 100 or > OwnedSqliteAttachmentPreview.MaximumFileBytes ||
            !bytes.StartsWith("SQLite format 3\0"u8) || bytes[18] != 1 || bytes[19] != 1) return false;
        var encodedSize = BinaryPrimitives.ReadUInt16BigEndian(bytes[16..18]);
        int pageSize = encodedSize == 1 ? 65536 : encodedSize;
        if (pageSize is < 512 or > 65536 || (pageSize & (pageSize - 1)) != 0) return false;
        var pageCount = BinaryPrimitives.ReadUInt32BigEndian(bytes[28..32]);
        var changeCounter = BinaryPrimitives.ReadUInt32BigEndian(bytes[24..28]);
        var validFor = BinaryPrimitives.ReadUInt32BigEndian(bytes[92..96]);
        // A zero or stale header page count cannot establish a complete
        // rollback snapshot. Never try to recover it from related files.
        return pageCount > 0 && changeCounter == validFor && (ulong)pageCount * (uint)pageSize == (ulong)bytes.Length;
    }

    public static IReadOnlyList<WorkspaceSqliteTablePreview>? Read(byte[] snapshot, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCompleteRollbackSnapshot(snapshot) || OwnedSqliteAttachmentPreview.Read(snapshot, token) is not { } tables)
            return null;
        var result = new List<WorkspaceSqliteTablePreview>(tables.Count);
        foreach (var table in tables)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<IReadOnlyList<string>> rows = [table.Columns, .. table.Rows];
            if (XlsxSheetNavigation.CreatePlain(rows) is not { } navigation) return null;
            var grid = new XlsxSheetPreview(table.Name, rows, table.RowCountCapped || table.RowCount > table.Rows.Length)
                { Navigation = navigation };
            result.Add(new(table.Name, table.RowCount, table.RowCountCapped, grid));
        }
        return result.AsReadOnly();
    }
}
