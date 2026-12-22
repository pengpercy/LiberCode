using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

/// <summary>A detached read-only snapshot of the plain body text from one authorized local DOCX.</summary>
public sealed class ObservedDocxSectionSnapshot
{
    private readonly DocxSectionTextSnapshot _snapshot;

    private ObservedDocxSectionSnapshot(DocxSectionTextSnapshot snapshot) => _snapshot = snapshot;

    public static bool IsSupported => ObservedDocxPreview.IsSupported;
    public int TotalParagraphs => _snapshot.Paragraphs.Count;
    public DocxSectionTextPage PageAt(int firstParagraph, int count) => _snapshot.PageAt(firstParagraph, count);

    public static async Task<ObservedDocxSectionSnapshot?> CaptureAsync(string root, string path, CancellationToken token)
    {
        if (!IsSupported || PreviewFileFormat.LiteralKind(path) != PreviewFileKind.Docx ||
            WorkspaceFilePreviewRoute.Resolve(path, root, [root]) is not { Kind: WorkspaceFilePreviewKind.File, Path: { } file })
            return null;
        try
        {
            if (await ProjectContentSearch.ReadDocxRevisionAsync(root, file, null, token).ConfigureAwait(false) is not { } revision)
                return null;
            var snapshot = await Task.Run(() => DocxSectionTextReader.ReadSnapshot(revision.Bytes, token), token)
                .ConfigureAwait(false);
            return new(snapshot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
