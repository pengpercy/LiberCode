using System.Security.Cryptography;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ReviewSnapshot(InspectorFileVersion Version, byte[] Digest);
    private ReviewSnapshot? _reviewSnapshot;

    internal sealed record ReviewCopySource(MainWindowViewModel Workspace, string RelativePath, string Source, int Rows,
        Func<bool> Current, Func<CancellationToken, Task<bool>> Revalidate);

    // Bind the menu to the complete source the person could review. A search hit,
    // rendered document or partial preview without a pinned file is not a grant.
    internal ReviewCopySource? CaptureFileReview()
    {
        if (CopyingInspectorContents || _reviewSnapshot is not { } snapshot || InspectorSelectableSource is not { } source ||
            IsInspectorTextEditing || IsOrchestrationClosing || !InspectorSourceViewportReady ||
            CaptureInspectorCopyScope() is not { } scope ||
            !ProjectWorkspace.PathComparer.Equals(scope.Path, snapshot.Version.Path) ||
            WorkspaceFilePreviewRoute.Resolve(scope.Path, scope.Checkout, [scope.Checkout]).Kind != WorkspaceFilePreviewKind.File ||
            PreviewFileFormat.Classify(scope.Path) is not
                (PreviewFileKind.Text or PreviewFileKind.Markdown or PreviewFileKind.Html or PreviewFileKind.Mermaid)) return null;

        // A complete, digest-pinned source can outlive the viewport's 200-row display limit.
        // Only the explicit selection is capped; the snapshot and revalidation limits do not change.
        var rows = PreviewTextDecoder.SplitSourceLines(source).Length;
        var path = Path.GetRelativePath(scope.Checkout, scope.Path).Replace(Path.DirectorySeparatorChar, '/');
        var visit = ComposerDraftVisit;
        var navigation = _inspectorOpenFileRequest;
        bool Current() => !IsOrchestrationClosing && !IsInspectorTextEditing && ComposerDraftVisit == visit &&
            navigation == _inspectorOpenFileRequest && ReferenceEquals(_reviewSnapshot, snapshot) &&
            ReferenceEquals(InspectorSelectableSource, source) && OwnsInspectorSource(scope);

        async Task<bool> Revalidate(CancellationToken token)
        {
            if (!Current()) return false;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _hostLifetime.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var bytes = await ReadVerifiedPreviewBytesAsync(scope.Path, scope.Checkout, [scope.Checkout],
                    256 * 1024, snapshot.Version, deadline.Token);
                return bytes is not null && !deadline.IsCancellationRequested && Current() &&
                    SHA256.HashData(bytes).AsSpan().SequenceEqual(snapshot.Digest);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or OperationCanceledException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        return new(this, path, source, rows, Current, Revalidate);
    }
}
