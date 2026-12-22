using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record DocxSectionLease(InlineFileReference File, string Root, string Project,
        string? Thread, int Request, long Visit);

    public bool CanOpenDocxSections => ObservedDocxSectionSnapshot.IsSupported && !IsStaticPreview &&
        !IsImportedPreview && CurrentProject is { IsRemote: false, IsArchived: false } &&
        ActiveInspectorFile is { FullPath: { Length: > 0 } path } && PreviewFileFormat.LiteralKind(path) == PreviewFileKind.Docx;

    internal DocxSectionLease? CaptureDocxSectionLease() =>
        CanOpenDocxSections && ActiveInspectorFile is { } file && CurrentProject is { } project &&
        InspectorWorkingDirectory is { Length: > 0 } root && IsRightPanelOpen && IsFilesTab && IsFileViewerVisible &&
        !IsOrchestrationClosing && !IsInspectorTextEditing
            ? new(file, root, project.Id, ActiveThread?.ThreadId, _fileRequest, ComposerDraftVisit)
            : null;

    internal bool OwnsDocxSectionLease(DocxSectionLease lease) =>
        CaptureDocxSectionLease() is { } current && ReferenceEquals(current.File, lease.File) &&
        current.Request == lease.Request && current.Visit == lease.Visit &&
        current.Project == lease.Project && current.Thread == lease.Thread &&
        ProjectMachine.Local.SamePath(current.Root, lease.Root);

    internal async Task<ObservedDocxSectionSnapshot?> ReadDocxSectionsAsync(DocxSectionLease lease, CancellationToken cancellation)
    {
        if (!OwnsDocxSectionLease(lease)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var snapshot = await ObservedDocxSectionSnapshot.CaptureAsync(lease.Root, lease.File.FullPath, timeout.Token);
            return !timeout.IsCancellationRequested && OwnsDocxSectionLease(lease) ? snapshot : null;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { return null; }
    }
}
