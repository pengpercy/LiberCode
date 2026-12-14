using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _editorCitationNavigation;
    internal Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>> EditorCitationVerifier { get; set; } =
        WorkspaceFilePreviewRoute.VerifyRegularFileAsync;

    // Bind only during the lifetime of this mounted citation. Both attachment
    // and click are scoped to this visit, turn and exact local checkout.
    internal Func<Task>? BindEditorCitation(ChatTurnViewModel turn, string href, InlineFileReference file, Func<bool> mounted)
    {
        if (ActiveThread is not { } source || IsStaticPreview || IsImportedPreview || turn.Record.IsInherited ||
            CurrentProject is not { IsRemote: false, IsArchived: false, Location.Length: > 0 } project ||
            !Path.IsPathFullyQualified(file.FullPath)) return null;
        var root = InspectorWorkingDirectory;
        var visit = _composerDraftVisit;
        bool Owns() => !_hostLifetime.IsCancellationRequested && visit == _composerDraftVisit &&
            ActiveThread?.ThreadId == source.ThreadId && CurrentProject is { IsRemote: false, IsArchived: false } current &&
            current.Id == project.Id && current.Location == project.Location && InspectorWorkingDirectory == root &&
            !_archivedThreads.Contains(source.ThreadId) && _delegations.FindByChild(source.ThreadId) is null &&
            ActiveTurns.Contains(turn) && TranscriptMarkdown.ResolveEditorCitation(href, turn.Record.ReferencedFiles) == file;
        if (!Owns() || WorkspaceFilePreviewRoute.Resolve(file.FullPath, root, [root]) is not
            { Kind: WorkspaceFilePreviewKind.File, Path: { } path } || path != file.FullPath) return null;
        return OpenAsync;

        async Task OpenAsync()
        {
            if (!mounted() || !Owns()) return;
            // Reserve the click before stat: a slower earlier choice must not
            // claim the Inspector request while the newer target is pending.
            var click = ++_editorCitationNavigation;
            var navigation = _inspectorOpenFileRequest;
            bool Current() => click == _editorCitationNavigation && mounted() && Owns();
            var unavailable = UiText.T("无法读取当前项目文件");
            try
            {
                var identity = await EditorCitationVerifier(path, root, [root], _hostLifetime.Token);
                if (navigation != _inspectorOpenFileRequest || !Current()) return;
                if (identity is null)
                {
                    if (AttachmentFeedback.Length == 0) AttachmentFeedback = unavailable;
                    return;
                }
                if (AttachmentFeedback == unavailable) AttachmentFeedback = "";
                await OpenFileInRightPanelCoreAsync(file, Current);
            }
            catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Data.Common.DbException
                or System.ComponentModel.Win32Exception)
            {
                AppDiagnostics.Event("chat.editor_citation_unavailable");
                if (navigation == _inspectorOpenFileRequest && Current() && AttachmentFeedback.Length == 0)
                    AttachmentFeedback = unavailable;
            }
        }
    }
}
