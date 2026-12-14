using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool TryReadSidebarSnoozePresets(out string? value)
    {
        value = null;
        if (IsOrchestrationClosing || IsScheduledWorker || IsImportedPreview || PersistentEngine is not { } store)
            return false;
        try
        {
            value = store.ReadSetting(SidebarSnoozePresets.SettingKey);
            return true;
        }
        catch (DbException) { return false; }
    }

    internal string? SaveSidebarSnoozePresets(string? expected, string value)
    {
        if (IsOrchestrationClosing || IsScheduledWorker || IsImportedPreview || PersistentEngine is not { } store)
            return UiText.T("无法保存暂缓预设。");
        try
        {
            return store.TryWriteSidebarSnoozePresets(expected, value) ? null
                : UiText.T("暂缓预设已在另一窗口更改。请关闭并重新打开。");
        }
        catch (DbException) { return UiText.T("无法保存暂缓预设。"); }
    }

    internal Action<DateTimeOffset>? CaptureSidebarPresetSnooze(ThreadRecord thread, string expectedPreference)
    {
        if (IsStaticPreview || IsImportedPreview || PersistentEngine is not { } store ||
            !CanBulkSnooze(thread) || IsSnoozed(thread)) return null;
        var target = BulkSnoozeTarget(thread);
        return until => _ = ParkSidebarThreadAsync(thread, until, () =>
        {
            if (IsOrchestrationClosing || !StillCurrent(target)) return false;
            try
            {
                if (store.SnoozeSidebarPreset(target, until, expectedPreference) is not { } applied) return false;
                ApplyBulkSnoozeTarget(applied);
                ScheduleThreadSnoozeExpiry();
                UpdateThreadRows();
                return true;
            }
            catch (DbException)
            {
                AttachmentFeedback = UiText.T("无法更新暂缓时间，请重试。");
                return false;
            }
        });
    }

    internal bool IsCurrentSidebarSnoozeSource(ThreadRecord thread) =>
        !IsOrchestrationClosing && !IsScheduledWorker && !IsImportedPreview &&
        Threads.Any(candidate => ReferenceEquals(candidate, thread)) && IsInSidebarSearchScope(thread) &&
        !IsSnoozed(thread) && !IsRunning(thread);
}
