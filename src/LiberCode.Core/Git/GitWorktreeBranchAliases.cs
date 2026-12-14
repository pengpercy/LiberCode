namespace LiberCode.Core.Git;

public sealed partial class GitWorkspaceService
{
    // A path alias is evidence for a label only. Never supply it as a Git
    // working directory or use it to grant file, switch or removal access.
    public sealed class BranchLabelAliases
    {
        private readonly string _root;
        private readonly string _project;
        private readonly HashSet<string> _aliases;
        private readonly Task<string?> _initialIdentity;
        private bool _confirmed;

        private BranchLabelAliases(string root, string project, HashSet<string> aliases, CancellationToken token)
        {
            _root = root;
            _project = project;
            _aliases = aliases;
            _initialIdentity = IdentityAsync(root, token);
        }

        public static BranchLabelAliases? Capture(string root, string project, IEnumerable<string> paths, CancellationToken token)
        {
            if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) ||
                !Canonical(project) || root == project) return null;
            // Bound additional filesystem work independently of the number of archived rows.
            var aliases = paths.Take(16).Where(path => PointsTo(path, root)).ToHashSet(StringComparer.Ordinal);
            return aliases.Count == 0 || !OrdinaryCheckout(root) ? null : new(root, project, aliases, token);
        }

        public bool Contains(string path) => _aliases.Contains(path);

        public async Task ConfirmAsync(GitWorkspaceService git, string branch, CancellationToken token)
        {
            _confirmed = false;
            if (git._machine.IsRemote || branch is "" or "HEAD" || !OrdinaryCheckout(_root) ||
                await _initialIdentity.WaitAsync(token) is not { } before) return;
            try
            {
                // Only the currently authorized checkout is queried. In particular, a
                // matching directory name is not evidence of a registration in this project.
                var registrations = await git.ReadWorktreeRegistrationsAsync(_root, token);
                _confirmed = registrations.Count is > 1 and <= 4096 &&
                    registrations[0] is { Bare: false, Prunable: false } primary && primary.Entry.Path == _project &&
                    registrations.Count(r => r.Entry.Path == _root) == 1 &&
                    registrations.Any(r => !r.Bare && !r.Prunable && r.Entry.Path == _root && r.Entry.Branch == branch) &&
                    await IdentityAsync(_root, token) == before;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // A failed auxiliary observation cannot authorize an alias.
            }
        }

        public bool StillMatches(string path) =>
            _confirmed && Contains(path) && OrdinaryCheckout(_root) && PointsTo(path, _root);

        private static async Task<string?> IdentityAsync(string root, CancellationToken token)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(1));
                return await GitRollbackPreflight.ReadDirectoryIdentityAsync(root, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or
                System.ComponentModel.Win32Exception) { return null; }
        }

        private static bool Canonical(string path) => path.Length is > 1 and <= 4096 &&
            path[0] == '/' && path[^1] != '/' && !path.Any(char.IsControl) &&
            path.Count(c => c == '/') <= 32 && Path.GetFullPath(path) == path;

        private static bool OrdinaryCheckout(string path)
        {
            try
            {
                if (!Canonical(path)) return false;
                for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
                    if (directory.LinkTarget is not null || !directory.Exists) return false;
                var marker = new FileInfo(Path.Combine(path, ".git"));
                return marker.LinkTarget is null && marker.Exists;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return false; }
        }

        // Inspect one literal directory link. Stop at that component: no
        // resolve-through, reading from its target, or normalizing away "..".
        internal static bool PointsTo(string alias, string root)
        {
            try
            {
                if (!Canonical(alias) || !Canonical(root) || alias == root) return false;
                for (var start = 1; start < alias.Length;)
                {
                    var end = alias.IndexOf('/', start);
                    if (end < 0) end = alias.Length;
                    var part = new DirectoryInfo(alias[..end]);
                    if (part.LinkTarget is { } target)
                        return (target == "/" ? "" : target) + alias[end..] == root;
                    if (!part.Exists) return false;
                    start = end + 1;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return false; }
            return false;
        }
    }
}
