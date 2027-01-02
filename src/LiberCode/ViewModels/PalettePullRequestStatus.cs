using System.Data.Common;
using System.Globalization;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

// No relationship to the open-only review draft, checkout or linked action authority.
internal sealed record PalettePullRequestObservation(string ProjectId, string Directory, int Request,
    ComposerPullRequestMatches.Identity Key);

public sealed partial class MainWindowViewModel
{
    private void BindPalettePullRequestSnapshot(PullRequestItemViewModel row, string repository, string directory)
    {
        row.PaletteObservation = null;
        if (CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            !Path.IsPathFullyQualified(directory) ||
            !ProjectWorkspace.PathComparer.Equals(directory, InspectorWorkingDirectory) ||
            ComposerPullRequestMatches.Repository.FromVerifiedRoute(repository) is not { Host: "github.com" } route ||
            ComposerPullRequestMatches.FromRepositorySnapshot(route, row.Model) is not { } observed)
            return;
        row.PaletteObservation = new(project.Id, directory, _workspaceRequest, observed.Key);
    }

    // A pasted Files-tab reference can search the existing local PR link in
    // the palette. Only these passive palette reads use this spelling; the
    // original strict store parser still validates the complete root and all
    // link/dismissal/review authority paths continue to use their exact URLs.
    private static string PalettePullRequestSearchReference(string query)
    {
        const string filesSuffix = "/files";
        return query.Length <= 256 && query.StartsWith("https://github.com/", StringComparison.Ordinal) &&
            query.EndsWith(filesSuffix, StringComparison.Ordinal) ? query[..^filesSuffix.Length] : query;
    }

    internal IReadOnlyDictionary<string, string> PalettePullRequestBadges(string? query,
        IReadOnlyList<string> visibleThreadIds)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        if (CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            PersistentEngine is not { } store) return output;
        try
        {
            var links = store.ReadLocalPullRequestPaletteLinks(
                query is null ? null : PalettePullRequestSearchReference(query), project.Id, visibleThreadIds);
            // Only complete, current, trusted observations are indexed; a conflicting
            // duplicate snapshot becomes pending, not whichever entry arrived first.
            var snapshots = InspectorRecentPullRequests.Take(80)
                .Where(row => row.PaletteObservation is { } owner &&
                    owner.ProjectId == project.Id && owner.Request == _workspaceRequest &&
                    ProjectWorkspace.PathComparer.Equals(owner.Directory, InspectorWorkingDirectory))
                .ToLookup(row => (row.PaletteObservation!.Key.Repository.Path, row.Number));
            foreach (var group in links.GroupBy(link => link.ThreadId, StringComparer.Ordinal))
            {
                var owned = group.Take(2).ToArray();
                if (owned.Length != 1 || owned[0].ProjectId != project.Id) continue;
                var link = owned[0];
                var rows = snapshots[(link.Repository, link.Number)].Take(2).ToArray();
                var number = link.Number.ToString(CultureInfo.InvariantCulture);
                var pending = string.Format(CultureInfo.InvariantCulture, UiText.T("PR #{0}，状态待同步"), number);
                if (rows.Length != 1)
                {
                    output.Add(link.ThreadId, pending);
                    continue;
                }
                var row = rows[0];
                var state = row.Model.State.ToUpperInvariant() switch
                {
                    "MERGED" => UiText.T("PR 已合并"),
                    "CLOSED" => UiText.T("PR 已关闭"),
                    "OPEN" when row.Model.ObservedDraft == true => UiText.T("草稿"),
                    "OPEN" when row.Model.ObservedDraft == false => UiText.T("PR 已打开"),
                    _ => null
                };
                var title = string.Concat(row.Title.Take(160).Select(ch => char.IsControl(ch) ? ' ' : ch)).Trim();
                output.Add(link.ThreadId, state is not null && title.Length > 0 ? $"PR #{number} - {state}: {title}" : pending);
            }
        }
        catch (DbException) { output.Clear(); }
        return output;
    }
}
