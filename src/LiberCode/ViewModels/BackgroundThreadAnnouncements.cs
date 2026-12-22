using System.Globalization;
using System.Runtime.CompilerServices;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private IReadOnlyDictionary<string, BackgroundThreadAnnouncement.MemoryEntry> _backgroundAnnouncementMemory =
        new Dictionary<string, BackgroundThreadAnnouncement.MemoryEntry>(StringComparer.Ordinal);

    private readonly Dictionary<string, (string RunId, ThreadStatus Status, DateTimeOffset? CompletedAt)> _backgroundAnnouncementSettlements =
        new(StringComparer.Ordinal);
    private DateTimeOffset _latestBackgroundCompletion;

    private readonly ConditionalWeakTable<ComposerProviderQuestion, string> _backgroundQuestionIds = new();

    internal event Action<MainWindowViewModel, string, bool>? BackgroundAnnouncementRequested;
    internal event Action<MainWindowViewModel, string, string, bool?>? ForegroundThreadActivityRequested;

    private void RecordBackgroundAnnouncementSettlement(string threadId, string runId, TurnExecutionInfo? execution,
        DateTimeOffset completedAt)
    {
        _backgroundAnnouncementSettlements.Remove(threadId);
        if (execution is { Started: true } && execution.ApplicationRunId == runId &&
            _backgroundAnnouncementSettlements.Count < BackgroundThreadAnnouncement.MaximumThreads)
        {
            DateTimeOffset? orderedCompletion = null;
            if (execution.Status == ThreadStatus.Completed)
            {
                // Owned durable settlements are recorded in order in this window.
                // Preserve that order when the wall clock ties or moves backwards.
                _latestBackgroundCompletion = completedAt > _latestBackgroundCompletion
                    ? completedAt : _latestBackgroundCompletion.AddTicks(1);
                orderedCompletion = _latestBackgroundCompletion;
            }
            _backgroundAnnouncementSettlements[threadId] = (runId, execution.Status, orderedCompletion);
        }
    }

    private BackgroundThreadAnnouncement.Snapshot BackgroundAnnouncementSnapshot(ThreadRecord thread,
        LocalThreadActivityPhase phase, bool owned, PendingPreviewAction? pending, string? childApprovalId)
    {
        BackgroundThreadAnnouncement.Request? request = null;
        string? requestId = null;
        if (owned && pending is { IsApproval: true, DecisionSubmitted: false, Approval: { } approval })
        {
            request = BackgroundThreadAnnouncement.Request.Approval;
            requestId = approval.Id.ToString();
        }
        else if (childApprovalId is not null)
        {
            request = BackgroundThreadAnnouncement.Request.Approval;
            requestId = childApprovalId;
        }
        else if (owned && _providerQuestions.GetValueOrDefault(thread.ThreadId) is { Request.IsPending: true } question)
        {
            request = BackgroundThreadAnnouncement.Request.Input;
            // Correlate this owned request instance without exposing its wire identifier.
            requestId = _backgroundQuestionIds.GetValue(question, static _ => Guid.NewGuid().ToString("N"));
        }

        // Only a successfully persisted local run can end. The sidebar can carry
        // a thinned history or an in-memory save failure, neither is evidence.
        // A waiting parent remains quiet under the same child-work phase.
        var settled = _backgroundAnnouncementSettlements.GetValueOrDefault(thread.ThreadId);
        var result = phase == LocalThreadActivityPhase.Inactive && settled.RunId is not null && settled.Status == thread.Status
            ? thread.Status switch
            {
                ThreadStatus.Completed => BackgroundThreadAnnouncement.Outcome.Done,
                ThreadStatus.Failed => BackgroundThreadAnnouncement.Outcome.Failed,
                ThreadStatus.Interrupted or ThreadStatus.Cancelled => BackgroundThreadAnnouncement.Outcome.Stopped,
                _ => (BackgroundThreadAnnouncement.Outcome?)null
            }
            : null;
        return new(thread.ThreadId, thread.Title, request, requestId, settled.RunId, result,
            null, IsSnoozed(thread))
        {
            CompletedAt = result == BackgroundThreadAnnouncement.Outcome.Done ? settled.CompletedAt : null,
        };
    }

    private void PublishBackgroundAnnouncementFrame(IReadOnlyList<BackgroundThreadAnnouncement.Snapshot>? snapshots)
    {
        var frame = BackgroundThreadAnnouncement.Next(_backgroundAnnouncementMemory, snapshots ?? [],
            ActiveThread?.ThreadId);
        _backgroundAnnouncementMemory = frame.Memory;
        if (_backgroundAnnouncementSettlements.Count > 0)
            foreach (var id in _backgroundAnnouncementSettlements.Keys.Where(id => !frame.Memory.ContainsKey(id)).ToArray())
                _backgroundAnnouncementSettlements.Remove(id);
        if (frame.Notices.Count == 0 || BackgroundAnnouncementRequested is not { } announce) return;
        // Match the live region's one-event update without unbounded text or a repeated focus change.
        var visibleNotices = frame.Notices.Take(8).ToArray();
        var text = string.Join(". ", visibleNotices.Select(notice =>
        {
            var label = notice.Kind switch
            {
                BackgroundThreadAnnouncement.Kind.NeedsApproval => "需要审批：{0}",
                BackgroundThreadAnnouncement.Kind.NeedsInput => "需要你的输入：{0}",
                BackgroundThreadAnnouncement.Kind.Done => "已完成：{0}",
                BackgroundThreadAnnouncement.Kind.Failed => "失败：{0}",
                _ => "已停止：{0}"
            };
            string title = new(notice.Title.Take(256).Where(c => !char.IsControl(c)).ToArray());
            return string.Format(CultureInfo.CurrentCulture, UiText.T(label), title);
        }));
        // Approval, input, failure, and stopped/mixed frames must not
        // wait on the focus debounce for ordinary background completions.
        announce(this, text, visibleNotices.All(notice => notice.Kind == BackgroundThreadAnnouncement.Kind.Done));
    }
}
