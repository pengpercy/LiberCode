using System.Data.Common;
using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, (ModelSelection Base, ModelSelection Pick)> _pendingPickerSelections = new(StringComparer.Ordinal);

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
        var candidate = PendingPickerSelection(thread) ?? thread.Selection;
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
    }

    private void ShowProviderLockFeedback() => AttachmentFeedback = UiText.T(ProviderLockFeedback);

    private void StagePickerSelection(ThreadRecord thread, ModelSelection pick)
    {
        _pendingPickerSelections[thread.ThreadId] = (thread.Selection, pick);
        try
        {
            if (PersistentEngine is { } store && !store.TryWritePendingComposerModel(thread.ThreadId, thread.Selection, pick))
            {
                _pendingPickerSelections.Remove(thread.ThreadId);
                AttachmentFeedback = UiText.T("会话模型已变更，未保存这次模型选择。");
            }
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not save a pending model pick: {0}", exception.ErrorCode);
            AttachmentFeedback = UiText.T("当前模型选择未能保存到本机草稿。");
        }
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

    private ModelSelection ToPersistedPickerSelection(ThreadRecord thread, ModelSelection selection) =>
        AreSelectedModelOptionsUnknown
            ? ComposerModelOptionPolicy.ForPersistence(selection, ResolveComposerPickerSelection(thread), optionsUnknown: true)
            : selection;

    private bool CommitSelection(bool explicitPick = false)
    {
        if (ActiveThread is not { } thread || CurrentSelection() is not { } effective) return false;
        var selection = ToPersistedPickerSelection(thread, effective);
        try
        {
            if (selection != thread.Selection)
            {
                var updated = PersistentEngine is { } store
                    ? store.TryCommitComposerModel(thread.ThreadId, thread.Selection, selection)
                    : _engine.SwitchModel(thread.ThreadId, selection);
                if (updated is null)
                {
                    AttachmentFeedback = UiText.T("会话模型已变更，未应用这次模型选择。");
                    return false;
                }
                UpdateThread(updated, preserveTimeline: true);
                _pendingPickerSelections.Remove(thread.ThreadId);
            }
            else if (explicitPick)
            {
                PersistentEngine?.ClearPendingComposerModel(thread.ThreadId, thread.Selection);
                _pendingPickerSelections.Remove(thread.ThreadId);
            }
            return true;
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not apply a composer model pick: {0}", exception.ErrorCode);
            AttachmentFeedback = UiText.T("未能应用本机草稿中的模型选择。");
            return false;
        }
    }
}
