using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ThreadMailbox _threadMailbox;
    private bool _threadMailboxReady;

    private ThreadCommunicationTools CreateThreadCommunication(OrchestratorScope scope) => new(
        async ct => await Dispatcher.UIThread.InvokeAsync<IReadOnlyList<ThreadRecord>>(() =>
        {
            RequireLiveThreadCaller(scope, ct);
            return Threads.Where(thread => !_archivedThreads.Contains(thread.ThreadId)).ToArray();
        }, DispatcherPriority.Normal, ct),
        async (request, ct) => await Dispatcher.UIThread.InvokeAsync<ThreadDelivery>(() =>
        {
            var caller = RequireLiveThreadCaller(scope, ct);
            // The run's permissions and the user's current permissions both apply to cross-thread writes.
            var runtime = (RuntimeMode)Math.Min((int)scope.Parent.RuntimeMode, (int)caller.RuntimeMode);
            var interaction = scope.Parent.InteractionMode == InteractionMode.Plan || caller.InteractionMode == InteractionMode.Plan
                ? InteractionMode.Plan : InteractionMode.Default;
            return DeliverThreadMessage(caller with { RuntimeMode = runtime, InteractionMode = interaction }, request, enforceLimits: true);
        }, DispatcherPriority.Normal, ct),
        _threadMailbox);

    private ThreadRecord RequireLiveThreadCaller(OrchestratorScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var caller = Threads.FirstOrDefault(thread => thread.ThreadId == scope.Parent.ThreadId);
        if (_hostLifetime.IsCancellationRequested || caller is null || _archivedThreads.Contains(caller.ThreadId) ||
            !_liveRuns.TryGetValue(caller.ThreadId, out var active) || active.IsCancellationRequested)
            throw new InvalidOperationException("The calling provider no longer owns an active conversation run.");
        return caller;
    }

    public bool CanSendToConversation(ThreadRecord target) => CanWriteMainConversation && !IsStaticPreview &&
        ActiveThread is { } source && source.ThreadId != target.ThreadId &&
        !_archivedThreads.Contains(source.ThreadId) && !_archivedThreads.Contains(target.ThreadId) &&
        Threads.Any(thread => thread.ThreadId == source.ThreadId) && Threads.Any(thread => thread.ThreadId == target.ThreadId);

    public string? SendToConversation(ThreadRecord source, ThreadRecord target, string text)
    {
        try
        {
            if (!CanSendToConversation(target) || ActiveThread?.ThreadId != source.ThreadId ||
                Threads.FirstOrDefault(thread => thread.ThreadId == source.ThreadId) is not { } current)
                throw new InvalidOperationException("此会话不可发送消息。");
            DeliverThreadMessage(current, new(target.ThreadId, text, "auto", false, null), enforceLimits: false);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return UiText.T(ex.Message);
        }
    }

    private ThreadDelivery DeliverThreadMessage(ThreadRecord sender, ThreadSendRequest request, bool enforceLimits)
    {
        if (request.Message.Length is 0 or > 100_000 || string.IsNullOrWhiteSpace(request.Message))
            throw new InvalidOperationException("请输入 1 到 100000 个字符。");
        if (enforceLimits && request.Mode == "steer" && !request.FreshContext)
            throw new InvalidOperationException("Inline steering is unavailable. Use auto, queue, or restart.");
        var runId = ThreadMailbox.RunIdFor(sender.ThreadId, request.ClientRequestId);
        if (_threadMailbox.Get(runId) is { } existing)
            return MatchThreadDeliveryRequest(existing, request);

        var target = Threads.FirstOrDefault(thread => thread.ThreadId == request.ThreadId);
        if (target is null || _archivedThreads.Contains(target.ThreadId))
            throw new InvalidOperationException("目标会话不存在或已归档。");
        if (enforceLimits && (target.RuntimeMode > sender.RuntimeMode ||
            sender.InteractionMode == InteractionMode.Plan && target.InteractionMode != InteractionMode.Plan))
            throw new InvalidOperationException("The target conversation has broader permissions than the caller.");

        var selection = target.Selection;
        var provider = Providers.FirstOrDefault(item => item.InstanceId == selection.InstanceId && item.Driver == selection.Driver)
            ?? throw new InvalidOperationException("目标会话需要先选择一个已配置的模型。");
        EnsureDeliveryAdapter(target, provider, enforceLimits);
        if (provider.Configuration?.RemoteHost is not { Length: > 0 } && !Directory.Exists(ComposerDirectory(target)))
            throw new InvalidOperationException("目标会话的工作目录不可用。");

        var busy = IsRunning(target) || _liveRuns.ContainsKey(target.ThreadId);
        var restart = request.Mode == "restart" && !request.FreshContext;
        CancellationTokenSource? interrupted = null;
        if (restart && (target.ThreadId == sender.ThreadId || target.Status != ThreadStatus.Running ||
            !_liveRuns.TryGetValue(target.ThreadId, out interrupted)))
            throw new InvalidOperationException("Restart requires another conversation with an active running turn.");

        var hasBacklog = _queues.TryGetValue(target.ThreadId, out var queue) && queue.Count > 0;
        var dispatch = restart ? "restarted" : busy || hasBacklog ? "queued" : "started";
        var messageId = "message:" + runId["delivery:".Length..];
        var delivery = new ThreadDelivery(runId, messageId, sender.ThreadId, sender.Title, target.ThreadId, request.Message,
            selection, target.RuntimeMode, target.InteractionMode, request.FreshContext, dispatch, ThreadStatus.Queued,
            DateTime.UtcNow.Ticks, EnforceLimits: enforceLimits);
        if (!_threadMailbox.TryAccept(delivery, out var receipt))
            return MatchThreadDeliveryRequest(receipt, request);
        EnqueueThreadDelivery(delivery, promote: restart);
        if (interrupted is not null)
        {
            // This CLI can stop and start a new turn. Its in-flight prompt cannot accept inline input.
            _restartAfterSteer.Add(target.ThreadId);
            interrupted.Cancel();
        }
        else if (!busy)
            TryRunNextQueuedPrompt(target.ThreadId);
        return _threadMailbox.Get(runId)!;
    }

    private static ThreadDelivery MatchThreadDeliveryRequest(ThreadDelivery receipt, ThreadSendRequest request)
    {
        if (receipt.ThreadId != request.ThreadId || receipt.Message != request.Message ||
            receipt.FreshContext != request.FreshContext)
            throw new InvalidOperationException("The client request ID already belongs to a different message.");
        return receipt;
    }

    private void EnqueueThreadDelivery(ThreadDelivery delivery, bool promote)
    {
        // Use the normal composer queue so manual input and incoming agent messages share one execution lane.
        if (!_queues.TryGetValue(delivery.ThreadId, out var queue))
            _queues.Add(delivery.ThreadId, queue = []);
        var submission = new ComposerSubmission(delivery.Message, [], delivery.Selection.InstanceId, [], ThreadDelivery: delivery);
        var prompt = new QueuedPrompt(Guid.NewGuid(), delivery.Selection, submission);
        if (promote)
        {
            _threadMailbox.Promote(delivery.RunId);
            queue.Insert(0, prompt);
        }
        else queue.Add(prompt);
        if (ActiveThread?.ThreadId == delivery.ThreadId) NotifyQueue();
        NotifySideQueuedFollowUps(delivery.ThreadId);
    }

    private void RestoreThreadMailbox()
    {
        foreach (var delivery in _threadMailbox.Queued())
        {
            if (_archivedThreads.Contains(delivery.ThreadId))
                _threadMailbox.CancelIfQueued(delivery.RunId);
            else
                EnqueueThreadDelivery(delivery, promote: false);
        }
        RestoreComposerQueue();
        _threadMailboxReady = true;
        ResumeQueuedThreadMessages();
    }

    private void ResumeQueuedThreadMessages()
    {
        if (!_threadMailboxReady) return;
        foreach (var (id, queue) in _queues.ToArray())
            if (queue.FirstOrDefault()?.Submission.ThreadDelivery is { } delivery &&
                Threads.FirstOrDefault(thread => thread.ThreadId == id) is { } thread && !IsRunning(thread) &&
                Providers.Any(provider => provider.InstanceId == delivery.Selection.InstanceId && provider.IsAvailable))
                TryRunNextQueuedPrompt(id);
    }

    internal void OpenMessageSender(string threadId)
    {
        if (Threads.FirstOrDefault(thread => thread.ThreadId == threadId) is { } thread)
            OpenRelatedThread(thread);
    }

    private void CancelThreadDeliveries(string threadId)
    {
        foreach (var delivery in _threadMailbox.Queued().Where(delivery => delivery.ThreadId == threadId))
            _threadMailbox.CancelIfQueued(delivery.RunId);
        if (_queues.TryGetValue(threadId, out var queue))
            foreach (var prompt in queue.Where(item => item.Submission.ThreadDelivery is not null).ToArray())
                queue.Remove(prompt);
        NotifySideQueuedFollowUps(threadId);
    }

    private static void EnsureDeliveryAdapter(ThreadRecord target, ProviderInstanceInfo provider, bool enforceLimits)
    {
        if (!enforceLimits || target.RuntimeMode == RuntimeMode.FullAccess && target.InteractionMode != InteractionMode.Plan)
            return;
        if (provider.Driver is not (ProviderDriverKind.Codex or ProviderDriverKind.Claude) ||
            provider.Configuration?.LaunchArguments is { Length: > 0 } ||
            provider.Configuration?.RemoteHost is { Length: > 0 })
            throw new InvalidOperationException("The target adapter cannot enforce this conversation's permission mode.");
    }

    private static ThreadRecord BoundDeliveryPermissions(ThreadRecord thread, ThreadDelivery delivery) => thread with
    {
        RuntimeMode = (RuntimeMode)Math.Min((int)thread.RuntimeMode, (int)delivery.RuntimeMode),
        InteractionMode = thread.InteractionMode == InteractionMode.Plan || delivery.InteractionMode == InteractionMode.Plan
            ? InteractionMode.Plan : InteractionMode.Default
    };
}
