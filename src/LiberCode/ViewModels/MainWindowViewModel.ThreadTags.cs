using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool SupportsLocalThreadTags => PersistentEngine is not null;

    internal IReadOnlyList<string> ReadThreadTags(string threadId) =>
        PersistentEngine?.ReadThreadTags(threadId) ?? [];

    internal ThreadTagChange SetThreadTag(string threadId, string? tag, bool tagged) =>
        PersistentEngine?.SetThreadTag(threadId, tag, tagged) ?? ThreadTagChange.ThreadUnavailable;
}
