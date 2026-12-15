using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record SideModelChoice(string Label, ModelSelection Selection);
    internal sealed record SideModelMenu(ProjectOption Project, string Parent, ThreadRecord Child, long Visit,
        ProviderInstanceInfo Provider, IReadOnlyList<SideModelChoice> Choices);

    public string SideModelTriggerLabel => CurrentSideThread?.Selection is { } selection
        ? SideModelLabel(FindPickerModel(Providers.FirstOrDefault(p =>
            p.InstanceId == selection.InstanceId && p.Driver == selection.Driver), selection.ModelId)?.Label ??
            selection.ModelId, selection.Effort)
        : UiText.T("侧聊模型");

    private static string SideModelLabel(string label, string effort) =>
        string.IsNullOrEmpty(effort) || effort == "default" ? label : $"{label} · {effort}";

    private bool TryGetSideModelTarget(out ProjectOption project, out ThreadRecord parent,
        out ThreadRecord child, out ProviderInstanceInfo provider)
    {
        project = CurrentProject!;
        parent = ActiveThread!;
        child = CurrentSideThread!;
        provider = null!;
        if (PersistentEngine is null || IsStaticPreview || IsOrchestrationClosing || IsScheduledWorker ||
            !CanWriteMainConversation || IsViewingNativeAgent || !IsRightPanelOpen || !IsSideThreadTab || IsSettingsOpen ||
            IsOverlayOpen || IsModelPickerOpen || IsComposerMenuOpen || HasSideApproval ||
            project is not { IsRemote: false, IsArchived: false } ||
            parent is not { LocalSideChatParentId: null, ImportedConversation: null } ||
            child is not { ImportedConversation: null, ForkedFrom: null, IsSettled: false } ||
            parent.ProjectId != project.Id || child.ProjectId != project.Id || child.LocalSideChatParentId != parent.ThreadId ||
            !IsAvailableLocalThread(parent) || !IsAvailableLocalThread(child) || IsRunning(child) ||
            _liveRuns.ContainsKey(child.ThreadId) || _preparingProviderExecutions.ContainsKey(child.ThreadId) ||
            _queues.GetValueOrDefault(child.ThreadId) is { Count: > 0 } ||
            ComposerModelOptionPolicy.RequiresLiveOptions(child.Selection.Driver))
            return false;

        var selection = child.Selection;
        provider = ProvidersForProject(project).FirstOrDefault(p =>
            p.InstanceId == selection.InstanceId && p.Driver == selection.Driver &&
            string.IsNullOrEmpty(p.Configuration?.RemoteHost) && HasUsablePickerModels(p))!;
        return provider is not null;
    }

    internal SideModelMenu? OpenSideModelMenu()
    {
        if (!TryGetSideModelTarget(out var project, out var parent, out var child, out var provider)) return null;
        try
        {
            if (PersistentEngine?.CanRevealLocalSideChat(parent.ThreadId, project.Id, child.ThreadId) != true) return null;
        }
        catch (DbException) { return null; }

        var current = child.Selection;
        var rows = new List<SideModelChoice>();
        foreach (var model in OrderedPickerModels(provider).Where(model => model.Driver == current.Driver))
        {
            foreach (var effort in model.EffortLevels.DefaultIfEmpty(model.DefaultEffort).Distinct(StringComparer.Ordinal))
            {
                var candidate = current.ModelId == model.Id
                    ? current with { Effort = effort }
                    : new ModelSelection(current.InstanceId, current.Driver, model.Id, effort);
                if (ComposerModelOptionPolicy.ValidateCatalogSelection(candidate, model) is { } selection)
                    rows.Add(new(SideModelLabel(model.Label, selection.Effort), selection));
            }
        }
        return rows.Count == 0 ? null : new(project, parent.ThreadId, child, ComposerDraftVisit, provider,
            rows.DistinctBy(row => row.Selection).ToArray());
    }

    internal bool OwnsSideModelMenu(SideModelMenu menu) =>
        TryGetSideModelTarget(out var project, out var parent, out var child, out var provider) &&
        ReferenceEquals(project, menu.Project) && parent.ThreadId == menu.Parent && ReferenceEquals(child, menu.Child) &&
        ReferenceEquals(provider, menu.Provider) && ComposerDraftVisit == menu.Visit;

    internal bool TryPickSideModel(SideModelMenu menu, SideModelChoice choice)
    {
        if (!OwnsSideModelMenu(menu) || !menu.Choices.Any(row => ReferenceEquals(row, choice)) ||
            menu.Provider.Models.FirstOrDefault(model => model.Id == choice.Selection.ModelId) is not { } model ||
            IsProviderModelHidden(menu.Provider.InstanceId, model.Id) ||
            ComposerModelOptionPolicy.ValidateCatalogSelection(choice.Selection, model) != choice.Selection ||
            PersistentEngine is not { } store)
            return false;

        var index = Threads.IndexOf(menu.Child);
        if (index < 0 || !ReferenceEquals(Threads[index], menu.Child)) return false;
        try
        {
            if (store.TryCommitLocalSideChatModel(menu.Parent, menu.Project.Id, menu.Child.ThreadId, menu.Child.Selection,
                choice.Selection) is not { } saved) return false;
            if (saved.Selection != menu.Child.Selection)
                PublishSidebarThread(index, menu.Child with { Selection = saved.Selection });
            return true;
        }
        catch (DbException) { return false; }
    }
}
