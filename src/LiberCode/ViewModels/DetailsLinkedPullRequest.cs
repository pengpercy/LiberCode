using System.Data.Common;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailsLinkedPullRequest))]
    private string _detailsLinkedPullRequestLabel = "";
    public bool HasDetailsLinkedPullRequest => DetailsLinkedPullRequestLabel.Length != 0;
    private bool _detailsLinkedPullRequestRefreshQueued;

    // Coalesce native snapshot-list changes and retire stale labels immediately.
    // This projection never gives the linked row any branch/publication action.
    private void QueueDetailsLinkedPullRequestRefresh()
    {
        DetailsLinkedPullRequestLabel = "";
        if (_detailsLinkedPullRequestRefreshQueued || IsOrchestrationClosing) return;
        _detailsLinkedPullRequestRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _detailsLinkedPullRequestRefreshQueued = false;
            RefreshDetailsLinkedPullRequestDisplay();
        }, DispatcherPriority.Background);
    }

    private LocalLinkedPrOwner? CurrentDetailsLinkedPullRequestOwner() =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { ImportedConversation: null, LocalSideChatParentId: null } thread &&
        thread.ProjectId == project.Id && !_archivedThreads.Contains(thread.ThreadId) &&
        Path.IsPathFullyQualified(InspectorWorkingDirectory)
            ? new(thread.ThreadId, project.Id, InspectorWorkingDirectory, _workspaceRequest, ComposerDraftVisit) : null;

    private void RefreshDetailsLinkedPullRequestDisplay()
    {
        if (CurrentDetailsLinkedPullRequestOwner() is not { } owner ||
            PersistentEngine is not { } store ||
            InspectorRecentPullRequests.Count > LocalLinkedPrDisplay.MaximumReceipts) return;
        try
        {
            var links = store.ReadLocalPullRequestPaletteLinks(null, owner.ProjectId, [owner.ThreadId]);
            var receipts = InspectorRecentPullRequests
                .Where(row => row.PaletteObservation is not null)
                .Select(row =>
                {
                    var receipt = row.PaletteObservation!;
                    return new LocalLinkedPrReceipt(receipt.ProjectId, receipt.Directory, receipt.Request, receipt.Key, row.Model);
                }).ToArray();
            if (LocalLinkedPrDisplay.Resolve(owner, links, receipts) is not { } status ||
                CurrentDetailsLinkedPullRequestOwner() != owner) return;
            var state = status.State switch
            {
                LocalLinkedPrState.Merged => UiText.T("PR 已合并"),
                LocalLinkedPrState.Closed => UiText.T("PR 已关闭"),
                LocalLinkedPrState.Open => UiText.T("PR 已打开"),
                _ => UiText.T("草稿")
            };
            var number = status.Number.ToString(CultureInfo.InvariantCulture);
            DetailsLinkedPullRequestLabel = $"{status.Provider} · PR #{number} - {state}: {status.Title}";
        }
        catch (DbException) { DetailsLinkedPullRequestLabel = ""; }
    }
}
