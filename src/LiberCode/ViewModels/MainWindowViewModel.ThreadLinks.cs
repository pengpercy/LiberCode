using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ThreadRecord? ResolveNativeThreadLink(ChatTurnViewModel source, NativeThreadLink link)
    {
        if (IsStaticPreview || !CanWriteMainConversation || source.IsReadOnlyConversation || source.IsLive ||
            ActiveThread is not { } owner || !ActiveTurns.Contains(source) || !IsAvailableLocalThread(owner))
            return null;

        foreach (var id in NativeThreadLinks.LocalCandidates(link))
        {
            // Never load a record remembered from another database or guess by
            // globally unique ID. An existing but inaccessible literal also
            // blocks reinterpreting that same link as the decoded ID.
            var thread = Threads.FirstOrDefault(candidate => candidate.ThreadId == id);
            if (thread is not null) return IsAvailableLocalThread(thread) ? thread : null;
        }
        return null;
    }

    private bool IsAvailableLocalThread(ThreadRecord thread) =>
        !_archivedThreads.Contains(thread.ThreadId) && !IsHiddenBySidebarTags(thread.ThreadId) &&
        _delegations.FindByChild(thread.ThreadId) is null &&
        Projects.Any(project => project.Id == thread.ProjectId && !project.IsRemote && !project.IsArchived);
}
