using System.Reflection;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeDraftBaseBranch()
    {
        var project = new ProjectOption("draft-branch-fixture", "Fixture", "offline", "/synthetic/draft-branch");
        var options = new WorktreeDraftOptions(project, () => null, () => null, _ => null);
        var submittedBranch = typeof(WorktreeDraftOptions).GetProperty("BaseBranchOverride",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        string? BranchOverride() => (string?)submittedBranch.GetValue(options);
        var worktree = options.WorkspaceModes.Single(mode => mode.Value == "worktree");
        options.WorkspaceMode = worktree;
        options.BaseBranch = "previous-fixture";
        Require(BranchOverride() == "previous-fixture", "synthetic worktree draft starts with its original branch");
        options.BaseBranch = "feature-fixture";
        Require(BranchOverride() == "feature-fixture" && ReferenceEquals(options.WorkspaceMode, worktree),
            "editing only the draft base branch preserves the selected worktree mode");

        options.WorkspaceMode = options.WorkspaceModes.Single(mode => mode.Value == "local");
        Require(BranchOverride() is null && options.BaseBranch == "feature-fixture",
            "local mode does not apply the pending worktree branch");
        // Deliberately never load repositories, select a details branch, or submit the draft.
    }
}
