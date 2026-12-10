using System.Reflection;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeRepositoryDraftScope()
    {
        var project = new ProjectOption("repository-draft-fixture", "Fixture", "offline", "");
        var draft = new WorktreeDraftOptions(project, () => null, () => null, _ => null);
        var worktree = draft.WorkspaceModes.Single(mode => mode.Value == "worktree");
        draft.WorkspaceMode = worktree;

        Require(ReadRepositories() is null && ReadOverride() is null,
            "an untouched worktree draft does not override default repository selection");
        typeof(WorktreeDraftOptions).GetMethod("SetRestoredRepositories", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(draft, [Array.Empty<string>()]);
        Require(ReadRepositories() is { Count: 0 } && ReadOverride() is { Length: 0 },
            "an explicit empty repository selection is kept distinct from no override");
        draft.WorkspaceMode = draft.WorkspaceModes.Single(mode => mode.Value == "local");
        Require(ReadRepositories() is null && ReadOverride() is { Length: 0 },
            "local draft mode does not apply the retained worktree repository override");
        // No repository IDs or paths are resolved, and no draft is submitted.
        IReadOnlySet<string>? ReadRepositories() => (IReadOnlySet<string>?)Read("SelectedRepositories");
        string[]? ReadOverride() => (string[]?)Read("RepositoryOverride");
        object? Read(string name) => typeof(WorktreeDraftOptions)
            .GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(draft);
    }
}
