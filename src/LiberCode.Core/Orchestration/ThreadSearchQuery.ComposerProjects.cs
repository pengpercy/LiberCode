namespace LiberCode.Core.Orchestration;

public sealed record ComposerProjectCandidate(string Id, string? EnvironmentId, string Title, string WorkspaceRoot,
    bool Archived = false, bool Scratch = false);

public sealed record ComposerProjectItem(string Id, string Label, string Path, string Markdown)
{
    public string Type => "path";
    public string Description => Path;
}

public sealed partial class ThreadSearchQuery
{
    // T3 composerThreadItems: keep catalogue order, not fuzzy palette scores.
    // The opaque owner travels with the item so a same-id replacement cannot
    // authorize an old menu click. No directory enumeration or existence check.
    public static IEnumerable<(T Owner, ComposerProjectItem Item)> MatchComposerProjects<T>(
        IEnumerable<T> projects, string environmentId, string query, Func<T, ComposerProjectCandidate> describe)
    {
        if (query.Length is 0 or > MaximumLength || environmentId.Length == 0) yield break;
        var search = new ThreadSearchQuery(query);
        if (Comparison.Compare(search._phrase, "", Fold) == 0) yield break;

        var count = 0;
        foreach (var owner in projects)
        {
            var project = describe(owner);
            if (project.EnvironmentId != environmentId || project.Archived || project.Scratch ||
                project.Id.Length == 0 || project.Title.Length is 0 or > 1024) continue;
            var root = project.WorkspaceRoot;
            if (root.Length is 0 or > 4096 || MarkdownFileLinks.IsNetwork(root) ||
                !(root.StartsWith('/') || root.Length > 3 && char.IsAsciiLetter(root[0]) &&
                    root[1] == ':' && root[2] is '/' or '\\')) continue;

            // Never match a parent folder shared by unrelated projects.
            var name = root[(Math.Max(root.LastIndexOf('/'), root.LastIndexOf('\\')) + 1)..];
            if (name.Length == 0 || !Contains(project.Title) && !Contains(name) ||
                root.Split('/', '\\').Any(segment => segment is "." or "..") ||
                ComposerFileLink.SerializeReadableSelection(root) is not { } markdown) continue;
            yield return (owner, new ComposerProjectItem($"project:{environmentId}:{project.Id}",
                project.Title, root, markdown));
            if (++count == 5) yield break;
        }

        bool Contains(string value) => Comparison.IndexOf(Normalize(value), search._phrase, Fold) >= 0;
    }
}
