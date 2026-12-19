using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, (ModelSelection Base, ModelSelection Pick)> _pendingPickerSelections = new(StringComparer.Ordinal);

    private readonly Dictionary<string, PickerChoice> _deferredPickerSelections = new(StringComparer.Ordinal);
    private bool _pickerPersistencePosted;
    private sealed record PickerChoice(ThreadRecord Thread, ModelSelection Selection, bool OptionsUnknown);

    private bool IsPickerProviderAllowed(ProviderInstanceInfo provider) => IsPickerProviderAllowed(provider.InstanceId, provider.Driver);

    private const string ProviderLockFeedback = "当前会话正在准备运行，或使用无法交接的提供方。请等本轮结束，或另建会话切换。";

    private bool IsPickerProviderAllowed(string instanceId, ProviderDriverKind driver) =>
        ActiveThread is not { } thread || IsPickerProviderAllowed(thread.ThreadId, instanceId, driver);

    private bool IsPickerProviderAllowed(string threadId, string instanceId, ProviderDriverKind driver)
    {
        var preparing = _preparingProviderExecutions.GetValueOrDefault(threadId);
        var attached = _activeProviderExecutions.GetValueOrDefault(threadId)?.Selection;
        return ComposerProviderLock.Allows(attached ?? preparing, instanceId, driver, preparing: attached is null && preparing is not null);
    }

    private ModelSelection ResolveComposerPickerSelection(ThreadRecord thread)
    {
        var candidate = _deferredPickerSelections.TryGetValue(thread.ThreadId, out var deferred) &&
            deferred.Thread.Selection == thread.Selection
                ? deferred.Selection
                : ResolveStoredPickerSelection(thread);
        if (IsPickerProviderAllowed(thread.ThreadId, candidate.InstanceId, candidate.Driver)) return candidate;
        return _activeProviderExecutions.GetValueOrDefault(thread.ThreadId)?.Selection ??
            _preparingProviderExecutions.GetValueOrDefault(thread.ThreadId) ?? candidate;
    }

    private void RefreshProviderRuntimePicker(string threadId)
    {
        if (ActiveThread?.ThreadId != threadId) return;
        if (AttachmentFeedback == UiText.T(ProviderLockFeedback) && SelectedProvider is { } selected &&
            IsPickerProviderAllowed(selected))
            AttachmentFeedback = "";
        if (IsModelPickerOpen) RefreshPicker();
        RefreshPendingHandoffPresentation();
        RefreshComposerProviderStatus();
        NotifyQueueOnlyFollowUp();
    }

    private void ShowProviderLockFeedback() => AttachmentFeedback = UiText.T(ProviderLockFeedback);

    private void QueuePickerSelection(ThreadRecord thread, ModelSelection selection)
    {
        // Paint the choice and the pending handoff immediately. The dispatcher
        // collapses repeated picks before doing any SQLite work.
        _deferredPickerSelections[thread.ThreadId] = new(thread, selection, AreSelectedModelOptionsUnknown);
        RefreshComposerProviderStatus();
        if (PersistentEngine is null)
        {
            FlushDeferredPickerSelections();
            return;
        }

        if (_pickerPersistencePosted) return;
        _pickerPersistencePosted = true;
        Dispatcher.UIThread.Post(FlushDeferredPickerSelections, DispatcherPriority.Background);
    }

    private void FlushDeferredPickerSelections()
    {
        _pickerPersistencePosted = false;
        if (_deferredPickerSelections.Count == 0) return;
        var work = _deferredPickerSelections.Values.ToArray();
        _deferredPickerSelections.Clear();
        foreach (var choice in work)
        {
            var thread = choice.Thread;
            var current = ActiveThread?.ThreadId == thread.ThreadId ? ActiveThread
                : Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId);
            if (current?.Selection != thread.Selection || _archivedThreads.Contains(thread.ThreadId))
            {
                if (current is not null && !_archivedThreads.Contains(thread.ThreadId))
                    RestorePickerAfterConflict(current);
                continue;
            }

            var selection = ToPersistedPickerSelection(thread, choice.Selection, choice.OptionsUnknown);
            if (thread.Selection.InstanceId.Length > 0 && thread.Selection.InstanceId != selection.InstanceId)
                StagePickerSelection(thread, selection);
            else
                PersistPickerSelection(thread, selection, explicitPick: true);
        }
        RefreshPendingHandoffPresentation();
        RefreshComposerProviderStatus();
    }

    private void StagePickerSelection(ThreadRecord thread, ModelSelection pick)
    {
        try
        {
            if (PersistentEngine is { } store && !store.TryWritePendingComposerModel(thread.ThreadId, thread.Selection, pick))
            {
                RestorePickerAfterConflict(thread);
                return;
            }

            _pendingPickerSelections[thread.ThreadId] = (thread.Selection, pick);
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not save a pending model pick: {0}", exception.ErrorCode);
            if (ActiveThread?.ThreadId == thread.ThreadId)
                AttachmentFeedback = UiText.T("当前模型选择未能保存到本机草稿。");
        }
    }

    private void RestorePickerAfterConflict(ThreadRecord thread)
    {
        _pendingPickerSelections.Remove(thread.ThreadId);
        if (ActiveThread?.ThreadId != thread.ThreadId) return;
        try
        {
            // Recover the persisted chooser, not the losing optimistic edit.
            if (_engine.GetThread(thread.ThreadId) is { } latest && latest.Selection != ActiveThread?.Selection)
                UpdateThread(latest, preserveTimeline: true);
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not refresh the committed model pick: {0}", exception.ErrorCode);
        }
        SyncThreadSelection(ActiveThread);
        AttachmentFeedback = UiText.T("会话模型已变更，未应用这次模型选择。");
        RefreshPendingHandoffPresentation();
    }

    private ModelSelection? PendingPickerSelection(ThreadRecord thread)
    {
        if (thread.Selection.InstanceId.Length == 0) return null;
        var local = _pendingPickerSelections.TryGetValue(thread.ThreadId, out var pending) && pending.Base == thread.Selection
            ? pending.Pick : null;
        if (PersistentEngine is not { } store) return local;
        try { return store.ReadPendingComposerModel(thread.ThreadId, thread.Selection); }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not read a pending model pick: {0}", exception.ErrorCode);
            return local;
        }
    }

    private ModelSelection ResolveStoredPickerSelection(ThreadRecord thread) =>
        PendingPickerSelection(thread) ?? thread.Selection;

    private ModelSelection ToPersistedPickerSelection(ThreadRecord thread, ModelSelection selection, bool optionsUnknown) =>
        optionsUnknown
            ? ComposerModelOptionPolicy.ForPersistence(selection, ResolveStoredPickerSelection(thread), optionsUnknown: true)
            : selection;

    private bool CommitSelection()
    {
        if (ActiveThread is not { } thread || CurrentSelection() is not { } effective) return false;
        var selection = ToPersistedPickerSelection(thread, effective, AreSelectedModelOptionsUnknown);
        // Sending owns the authoritative commit. A posted chooser callback
        // cannot reapply the same pick or resurrect a superseded draft.
        var hadDeferredPick = _deferredPickerSelections.Remove(thread.ThreadId);
        return PersistPickerSelection(thread, selection, explicitPick: hadDeferredPick);
    }

    private bool PersistPickerSelection(ThreadRecord thread, ModelSelection selection, bool explicitPick)
    {
        try
        {
            if (selection != thread.Selection)
            {
                var updated = PersistentEngine is { } store
                    ? store.TryCommitComposerModel(thread.ThreadId, thread.Selection, selection)
                    : _engine.SwitchModel(thread.ThreadId, selection);
                if (updated is null)
                {
                    RestorePickerAfterConflict(thread);
                    return false;
                }

                _pendingPickerSelections.Remove(thread.ThreadId);
                if (ActiveThread?.ThreadId == thread.ThreadId)
                    UpdateThread(updated, preserveTimeline: true);
                else if (Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId) is { } current)
                    ReplaceSidebarThread(current with { Selection = updated.Selection });
            }
            else if (explicitPick)
            {
                PersistentEngine?.ClearPendingComposerModel(thread.ThreadId, thread.Selection);
                _pendingPickerSelections.Remove(thread.ThreadId);
            }
            RefreshPendingHandoffPresentation();
            return true;
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not apply a composer model pick: {0}", exception.ErrorCode);
            if (ActiveThread?.ThreadId == thread.ThreadId)
                AttachmentFeedback = UiText.T("未能应用本机草稿中的模型选择。");
            return false;
        }
    }
}
