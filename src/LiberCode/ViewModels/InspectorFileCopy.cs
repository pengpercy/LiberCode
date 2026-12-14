using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorCopyScope(ProjectOption Project, string Context, string Checkout,
        InlineFileReference File, string Path, string[] Roots, int Revision);

    [ObservableProperty] private bool _copyingInspectorContents;
    [ObservableProperty] private string _inspectorCopyFeedback = "";

    private InspectorCopyScope? CaptureInspectorCopyScope()
    {
        if (IsStaticPreview || IsImportedPreview || !IsRightPanelOpen || !IsFilesTab || !IsFileViewerVisible ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ComposerContextId is not { } context || ActiveInspectorFile is not { } selected ||
            ActiveThread is { } thread && (_archivedThreads.Contains(thread.ThreadId) || _delegations.FindByChild(thread.ThreadId) is not null))
            return null;

        var checkout = InspectorWorkingDirectory;
        var roots = InspectorLocalPreviewRoots(checkout);
        var route = WorkspaceFilePreviewRoute.Resolve(selected.FullPath, checkout, roots);
        return route is { Kind: WorkspaceFilePreviewKind.File, Path: { } full } && roots.Length > 0
            ? new(project, context, checkout, selected, full, roots, _fileRequest) : null;
    }

    private bool OwnsInspectorSource(InspectorCopyScope captured) =>
        CaptureInspectorCopyScope() is { } current &&
        ReferenceEquals(captured.Project, current.Project) && captured.Context == current.Context &&
        captured.Revision == current.Revision && ReferenceEquals(captured.File, current.File) &&
        ProjectWorkspace.PathComparer.Equals(captured.Checkout, current.Checkout) &&
        ProjectWorkspace.PathComparer.Equals(captured.Path, current.Path) &&
        captured.Roots.SequenceEqual(current.Roots, ProjectWorkspace.PathComparer);

    // Both Files copy actions run on the dispatcher. Hold this workspace-local
    // claim across validation and the entire (non-cancelable) platform write.
    internal bool TryBeginInspectorCopy()
    {
        if (CopyingInspectorContents) return false;
        CopyingInspectorContents = true;
        return true;
    }

    internal async Task CopyInspectorContentsAsync(Func<bool> viewIsCurrent, Func<string, Task<bool>> writeClipboard,
        string? selectedSource = null)
    {
        if (CopyingInspectorContents || !viewIsCurrent()) return;
        InspectorCopyFeedback = "";
        if (CaptureInspectorCopyScope() is not { } captured)
        {
            InspectorCopyFeedback = UiText.T("只能复制当前工作区内的本地文本文件。");
            return;
        }

        bool StillCurrent() => viewIsCurrent() && OwnsInspectorSource(captured);

        if (PreviewFileFormat.Classify(captured.Path) is not
            (PreviewFileKind.Text or PreviewFileKind.Markdown or PreviewFileKind.Html or PreviewFileKind.Mermaid))
        {
            InspectorCopyFeedback = UiText.T("只能复制当前工作区内的本地文本文件。");
            return;
        }

        if (!TryBeginInspectorCopy()) return;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token = deadline.Token;
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(captured.Path, captured.Checkout, captured.Roots, token) is not { } identity ||
                !StillCurrent())
            {
                if (StillCurrent()) InspectorCopyFeedback = UiText.T("无法读取当前项目文件");
                return;
            }

            var expected = new FileInfo(captured.Path);
            var size = expected.Length;
            var modified = expected.LastWriteTimeUtc;
            if (size > PreviewTextDecoder.MaximumBytes)
            {
                InspectorCopyFeedback = UiText.T("文件超过 1 MB，无法复制完整内容。");
                return;
            }

            await using var file = new FileStream(captured.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length != size) throw new IOException("Selected file changed.");
            var bytes = new byte[(int)size];
            await file.ReadExactlyAsync(bytes, token);
            var extra = new byte[1];
            if (await file.ReadAsync(extra, token) != 0 ||
                File.GetLastWriteTimeUtc(captured.Path) != modified ||
                await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(captured.Path, captured.Checkout, captured.Roots, token) != identity)
                throw new IOException("Selected file changed.");

            if (!StillCurrent()) return;
            var decoded = DecodeInspectorText(bytes, truncated: false);
            if (decoded.Failure != InspectorTextFailure.None || decoded.Truncated)
            {
                InspectorCopyFeedback = FormatInspectorText(decoded);
                return;
            }

            if (selectedSource is not null && !string.Equals(selectedSource, decoded.Text, StringComparison.Ordinal))
            {
                InspectorCopyFeedback = UiText.T("文件已更改，请重新打开后再复制。");
                return;
            }

            // No selection fallback, normalization, line numbering or mounted
            // rows: write the complete, validated local text exactly once.
            token.ThrowIfCancellationRequested();
            if (!StillCurrent()) return;
            bool accepted;
            try { accepted = await writeClipboard(decoded.Text); }
            catch (Exception) { accepted = false; }
            if (StillCurrent()) InspectorCopyFeedback = UiText.T(accepted ? "已复制文件内容。" : "无法复制文件内容。");
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            if (StillCurrent()) InspectorCopyFeedback = UiText.T("无法读取当前项目文件");
        }
        finally
        {
            CopyingInspectorContents = false;
        }
    }
}
