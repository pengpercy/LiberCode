using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool SupportsLocalThreadGoals => PersistentEngine is not null;

    internal ThreadGoalSnapshot? ReadThreadGoal(string threadId) =>
        PersistentEngine?.ReadThreadGoal(threadId);

    internal ThreadGoalChange SetThreadGoal(string threadId, string? revision, string? objective) =>
        PersistentEngine?.SetThreadGoal(threadId, revision, objective) ?? ThreadGoalChange.ThreadUnavailable;
}
