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
    internal sealed record LocalEditorCitationGrant(string Path, string Root, Func<bool> Owns, CancellationToken Lifetime);

    internal static bool IsNetworkEditorCitationPath(string path) =>
        path.Length >= 2 && (path[0] is '/' or '\\') && (path[1] is '/' or '\\');

    internal InlineFileReference? MatchRawEditorCitation(ChatTurnViewModel turn, string spelling)
    {
        if (spelling is not { Length: > 0 and <= 4096 } ||
            spelling.Any(c => c is '\\' or '?' or '#' || char.IsControl(c)) ||
            CurrentProject is not { IsRemote: false, IsArchived: false }) return null;

        // Only the raw-code citation backed by an exact recorded file can
        // distinguish a Linux basename ending in :digits from a line reference.
        var absolute = spelling[0] == '/';
        var colon = spelling.IndexOf(':');
        var hasLiteralSuffix = colon >= 0;
        if (hasLiteralSuffix)
        {
            if (!OperatingSystem.IsLinux() || colon <= spelling.LastIndexOf('/') + 1 ||
                colon == spelling.Length - 1) return null;
            foreach (var c in spelling.AsSpan(colon + 1))
                if (!char.IsAsciiDigit(c)) return null;
        }
        else if (absolute) return null; // Ordinary raw paths still require checkout-relative spelling.
        if (spelling[(absolute ? 1 : 0)..].Split('/').Any(part => part is "" or "." or ".."))
            return null;
        var root = InspectorWorkingDirectory;
        if (!Path.IsPathFullyQualified(root)) return null;
        InlineFileReference? match = null;
        foreach (var file in turn.Record.ReferencedFiles)
        {
            if (!Path.IsPathFullyQualified(file.FullPath) || IsNetworkEditorCitationPath(file.FullPath))
                continue;
            string relative;
            try { relative = Path.GetRelativePath(root, file.FullPath).Replace(Path.DirectorySeparatorChar, '/'); }
            catch (ArgumentException) { continue; }
            if (hasLiteralSuffix && (file.LineRange is not null || file.Column is not null ||
                Path.IsPathFullyQualified(relative) || relative == ".." ||
                relative.StartsWith("../", StringComparison.Ordinal))) continue;
            var expected = absolute ? file.FullPath : relative;
            if (!string.Equals(expected, spelling, StringComparison.Ordinal)) continue;
            if (match is not null) return null; // Duplicate evidence cannot authorize an inferred action.
            match = file;
        }
        return match;
    }

    internal LocalEditorCitationGrant? BindLocalEditorCitation(
        ChatTurnViewModel turn, string href, InlineFileReference file, bool raw = false)
    {
        if (ActiveThread is not { } source || IsStaticPreview || IsImportedPreview || turn.Record.IsInherited ||
            CurrentProject is not { IsRemote: false, IsArchived: false, Location.Length: > 0 } project ||
            !Path.IsPathFullyQualified(file.FullPath)) return null;
        var root = InspectorWorkingDirectory;
        var projectId = project.Id;
        var projectLocation = project.Location;
        var threadId = source.ThreadId;
        var visit = _composerDraftVisit;
        bool Owns() => !_hostLifetime.IsCancellationRequested && !IsStaticPreview && !IsImportedPreview &&
            !turn.Record.IsInherited && visit == _composerDraftVisit && ActiveThread?.ThreadId == threadId &&
            CurrentProject is { IsRemote: false, IsArchived: false } current && ReferenceEquals(current, project) &&
            string.Equals(current.Id, projectId, StringComparison.Ordinal) &&
            string.Equals(current.Location, projectLocation, StringComparison.Ordinal) &&
            string.Equals(InspectorWorkingDirectory, root, StringComparison.Ordinal) &&
            !_archivedThreads.Contains(source.ThreadId) && _delegations.FindByChild(source.ThreadId) is null &&
            ActiveTurns.Contains(turn) && (raw
                ? MatchRawEditorCitation(turn, href)
                : TranscriptMarkdown.ResolveEditorCitation(href, turn.Record.ReferencedFiles)) == file;
        if (!Owns() || WorkspaceFilePreviewRoute.Resolve(file.FullPath, root, [root]) is not
            { Kind: WorkspaceFilePreviewKind.File, Path: { } path } || path != file.FullPath) return null;
        return new(path, root, Owns, _hostLifetime.Token);
    }

    internal Func<Task>? BindEditorCitation(ChatTurnViewModel turn, string href, InlineFileReference file, Func<bool> mounted, bool raw = false)
    {
        if (BindLocalEditorCitation(turn, href, file, raw) is not { } grant) return null;
        var (path, root, owns, lifetime) = grant;
        return OpenAsync;

        async Task OpenAsync()
        {
            if (!mounted() || !owns()) return;
            // Reserve the click before stat: a slower earlier choice must not
            // claim the Inspector request while the newer target is pending.
            var click = ++_editorCitationNavigation;
            var navigation = _inspectorOpenFileRequest;
            bool Current() => click == _editorCitationNavigation && mounted() && owns();
            var unavailable = UiText.T("无法读取当前项目文件");
            try
            {
                var identity = await EditorCitationVerifier(path, root, [root], lifetime);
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
