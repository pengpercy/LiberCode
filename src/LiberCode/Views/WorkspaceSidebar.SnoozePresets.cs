using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    internal TimeProvider SnoozeClock { get; set; } = TimeProvider.System;

    private void AddSnoozePresets(ItemsControl menu, MainWindowViewModel workspace, Button anchor,
        Func<bool> stillOwns, Action<DateTimeOffset> apply, bool manage, ThreadRecord? single = null)
    {
        var canRead = workspace.TryReadSidebarSnoozePresets(out var snapshot);
        var presets = SidebarSnoozePresets.Read(snapshot);
        var ownedPreset = single is not null && canRead && (snapshot is null or SidebarSnoozePresets.Defaults || presets is not null)
            ? workspace.CaptureSidebarPresetSnooze(single, snapshot) : null;
        if (presets is null || single is not null && ownedPreset is null)
        {
            // Unconfigured or unavailable preferences keep the existing local actions.
            Add(menu, "30 分钟", () => Schedule(() => DateTimeOffset.Now.AddMinutes(30), ownedPreset));
            Add(menu, "1 小时", () => Schedule(() => DateTimeOffset.Now.AddHours(1), ownedPreset));
            Add(menu, "明天", () => Schedule(() => DateTimeOffset.Now.Date.AddDays(1).AddHours(9), ownedPreset));
        }
        else
        {
            var shown = SidebarSnoozePresets.Resolve(presets, SnoozeClock.GetUtcNow(), SnoozeClock.LocalTimeZone, UiText.IsEnglish);
            foreach (var choice in shown)
                Add(menu, choice.Label, () => Schedule(() =>
                {
                    var now = SnoozeClock.GetUtcNow();
                    return choice.Preset.Mode == SidebarSnoozeMode.After
                        ? SidebarSnoozePresets.Wake(choice.Preset, now, SnoozeClock.LocalTimeZone)
                        : choice.Wake > now ? choice.Wake : null;
                }, ownedPreset ?? apply));
        }

        if (manage && canRead)
            Add(menu, "管理暂缓预设…", async () =>
            {
                if (!stillOwns() || TopLevel.GetTopLevel(anchor) is not Window owner) return;
                await PreviewDialog.EditSidebarSnoozePresetsAsync(owner, presets, value =>
                    ReferenceEquals(Workspace, workspace) && owner.IsVisible
                        ? workspace.SaveSidebarSnoozePresets(snapshot, value)
                        : UiText.T("无法保存暂缓预设。"));
            });

        void Schedule(Func<DateTimeOffset?> deadline, Action<DateTimeOffset>? usePreset = null)
        {
            if (!stillOwns() || canRead && (!workspace.TryReadSidebarSnoozePresets(out var current) || current != snapshot)) return;
            if (deadline() is { } until) (usePreset ?? apply)(until);
        }
    }

    private bool StillOwnsSingleSnooze(MainWindowViewModel workspace, Button button, object? context, ThreadRow row) =>
        ReferenceEquals(Workspace, workspace) && ReferenceEquals(button.DataContext, context) &&
        button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
        (context is SidebarSearchRow result
            ? workspace.IsSearchingThreads && workspace.SearchResults.Any(candidate => ReferenceEquals(candidate, result))
            : !workspace.IsSearchingThreads) && workspace.IsCurrentSidebarSnoozeSource(row.Thread);
}
