using System.Security.Cryptography;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

/// <summary>Reads revisions of one ordinary local DOCX through the bounded native identity route.</summary>
public sealed class ObservedDocxPreview
{
    private readonly string _root;
    private readonly string _identity;

    private ObservedDocxPreview(string root, string full, string identity)
    {
        _root = root;
        _identity = identity;
        FilePath = full;
    }

    public string FilePath { get; }
    public static bool IsSupported => ProjectContentSearch.IsSupported;

    public static async Task<(ObservedDocxPreview Source, string Digest, DocxDocumentPreview Document)?> CaptureAsync(
        string root, string path, CancellationToken token)
    {
        if (!IsSupported || PreviewFileFormat.LiteralKind(path) != PreviewFileKind.Docx ||
            WorkspaceFilePreviewRoute.Resolve(path, root, [root]) is not { Kind: WorkspaceFilePreviewKind.File, Path: { } full })
            return null;
        try
        {
            if (await ProjectContentSearch.ReadDocxRevisionAsync(root, full, null, token).ConfigureAwait(false)
                is not { } revision) return null;
            var source = new ObservedDocxPreview(root, full, revision.Identity);
            using var stream = new MemoryStream(revision.Bytes, writable: false);
            var digest = Convert.ToHexString(SHA256.HashData(revision.Bytes));
            return (source, digest, DocxDocumentPreview.Read(stream, token));
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return null;
        }
    }

    public async Task<(string Digest, DocxDocumentPreview Document)?> ReadChangedAsync(string? knownDigest,
        CancellationToken token)
    {
        try
        {
            if (await ProjectContentSearch.ReadDocxRevisionAsync(_root, FilePath, _identity, token).ConfigureAwait(false)
                is not { } revision)
                return null;
            var digest = Convert.ToHexString(SHA256.HashData(revision.Bytes));
            if (digest == knownDigest) return null;
            using var stream = new MemoryStream(revision.Bytes, writable: false);
            return (digest, DocxDocumentPreview.Read(stream, token));
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return null;
        }
    }

    private static bool IsUnavailable(Exception error) => error is IOException or UnauthorizedAccessException or
        InvalidDataException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception;
}
