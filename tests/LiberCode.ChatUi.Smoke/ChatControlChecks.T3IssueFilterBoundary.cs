using System.Reflection;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3IssueFilterBoundary()
    {
        // Feed the existing local filter the synthetic equivalent of an
        // already-loaded result. No repo, consent, credentials or service call.
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var bug = new GitLabInspectorRow(new(GitLabReviewKind.Issue, 1, "Broken fixture", "",
            ["bug"], ["demo"], [], false));
        var docs = new GitLabInspectorRow(new(GitLabReviewKind.Issue, 2, "Writing fixture", "",
            ["docs"], [], [], false));
        GitLabInspectorRow[] original = [bug, docs];
        typeof(MainWindowViewModel).GetField("_gitLabAllRows", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(workspace, original);

        workspace.GitLabSearch = "  DoCs  ";
        Require(workspace.GitLabRows.Count == 1 && ReferenceEquals(workspace.GitLabRows[0], docs) &&
                workspace.GitLabRows[0].Labels == "docs",
            "local title and label filters preserve the matching row and ignore case and surrounding spaces");

        workspace.GitLabSearch = "zzzz";
        Require(workspace.GitLabRows.Count == 0, "local filter shows no rows for a query without matches");

        workspace.GitLabOnlyTriage = true;
        workspace.GitLabSearch = "bug";
        Require(workspace.GitLabRows.Count == 0, "text search does not override the existing triage filter");
        workspace.GitLabSearch = "docs";
        Require(workspace.GitLabRows.Count == 1 && ReferenceEquals(workspace.GitLabRows[0], docs),
            "matching label remains visible within triage");

        workspace.GitLabOnlyTriage = false;
        workspace.GitLabSearch = "";
        Require(workspace.GitLabRows.SequenceEqual(original) && !workspace.HasGitLabConsent && workspace.GitLabToken == "",
            "clearing the local filters restores exact rows without changing repository consent");
    }
}
