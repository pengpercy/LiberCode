using System.Text;

namespace LiberCode.Core.Git;

public sealed record GitPullRequestDraftInputs(string BaseReference, string BaseCommit, string HeadCommit,
    string CommitSummary, string DiffSummary, string DiffPatch, string ChangeRequestTemplate);

public sealed partial class GitWorkspaceService
{
    /// <summary>Reads a configured local worktree range only. Does not refresh refs, ask a provider, or publish anything.</summary>
    public async Task<GitPullRequestDraftInputs?> ReadConfiguredPullRequestDraftInputsAsync(string directory,
        string? expectedHead = null, CancellationToken token = default)
    {
        if (_machine.IsRemote || !_machine.SupportsLosslessLocalOutput || !_machine.IsAbsolute(directory) ||
            expectedHead is not null && !IsFullObjectId(expectedHead)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        var ct = budget.Token;
        const string template = ".github/pull_request_template.md";
        const string heads = "refs/heads/", remotes = "refs/remotes/";
        try
        {
            var start = await ObserveAsync();
            if (start is not { } input) return null;
            // Scope this preview to a real ancestor. A divergent upstream
            // would require an explicitly specified merge-base policy.
            if ((await RunReadOnlyComparisonAsync(input.Root,
                ["merge-base", "--is-ancestor", input.BaseOid, input.HeadOid], ct)).ExitCode != 0) return null;
            var commits = await ReadAsync(input.Root, 128 * 1024, "log", "--no-show-signature", "--no-notes", "--no-decorate",
                "--format=%s", input.BaseOid + ".." + input.HeadOid, "--");
            var filenames = await ReadAsync(input.Root, 256 * 1024, "diff", "--no-color", "--no-ext-diff", "--no-textconv",
                "--no-renames", "--no-relative", "--submodule=short", "--name-only", "-z", input.BaseOid, input.HeadOid, "--");
            var patch = await ReadCommitPatchAsync(input.Root, input.BaseOid, input.HeadOid, [], ct);
            if (string.IsNullOrWhiteSpace(commits) || string.IsNullOrEmpty(filenames) || !filenames.EndsWith('\0') ||
                string.IsNullOrEmpty(patch)) return null;
            var names = filenames[..^1].Split('\0');
            if (names.Any(name => name.Length == 0 || name.Any(char.IsControl))) return null;
            var entry = await ReadAsync(input.Root, 1024, "--literal-pathspecs", "ls-tree", "-z", input.BaseOid, "--", template);
            if (entry is null) return null;
            var body = "";
            if (entry.Length != 0)
            {
                var fixedEntry = ParseTemplateEntry(entry, template, input.BaseOid);
                if (fixedEntry is not { } selected) return null;
                if (selected.Mode == "120000")
                {
                    // Exclude the committed link without even reading its blob.
                    // The only alternative is this exact ordinary root template
                    // in the same immutable base, never a resolved target.
                    const string rootTemplate = "pull_request_template.md";
                    var rootEntry = await ReadAsync(input.Root, 1024, "--literal-pathspecs", "ls-tree",
                        "-z", input.BaseOid, "--", rootTemplate);
                    if (rootEntry is null ||
                        ParseTemplateEntry(rootEntry, rootTemplate, input.BaseOid) is not { } rootSelected ||
                        rootSelected.Mode is not ("100644" or "100755")) return null;
                    selected = rootSelected;
                }
                var source = await ReadAsync(input.Root, 64 * 1024, "cat-file", "blob", selected.ObjectId);
                if (source is null || source.Contains('\0')) return null;
                body = source;
            }
            else
            {
                // Only the absence of the existing fixed template permits this
                // conventional directory lookup on the already pinned base tree.
                var directoryBody = await ReadDirectoryTemplateAsync(input.Root, input.BaseOid);
                if (directoryBody is null) return null;
                body = directoryBody;
            }
            return start == await ObserveAsync() ? new(input.BaseRef, input.BaseOid, input.HeadOid,
                commits.TrimEnd('\r', '\n'), string.Join('\n', names), patch, body) : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or
                                      ArgumentException or NotSupportedException) { return null; }

        static (string Mode, string ObjectId)? ParseTemplateEntry(string entry, string path, string baseOid)
        {
            var fields = entry.Split('\t');
            if (fields is not [var metadata, var exactPath] || exactPath != path + "\0" ||
                metadata.Split(' ') is not [var mode, "blob", var objectId] ||
                mode is not ("100644" or "100755" or "120000") ||
                !IsFullObjectId(objectId) || objectId.Length != baseOid.Length) return null;
            return (mode, objectId);
        }

        async Task<string?> ReadDirectoryTemplateAsync(string root, string baseOid)
        {
            const string directory = ".github/PULL_REQUEST_TEMPLATE";
            const string prefix = directory + "/";
            const int listLimit = 100_000;
            const int blobLimit = 64 * 1024;
            const int maxCandidates = 8;
            // Committed objects only: never turn a tree path into a filesystem
            // path, follow symlinks, recurse into submodules, or refresh refs.
            var listing = await ReadAsync(root, listLimit, "--literal-pathspecs", "ls-tree",
                "-r", "-z", "--full-tree", baseOid, "--", directory);
            if (listing is null) return null;
            if (listing.Length == 0) return await ReadMixedCaseDocsTemplateAsync(root, baseOid);
            if (!listing.EndsWith('\0')) return null;
            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in listing[..^1].Split('\0'))
            {
                ct.ThrowIfCancellationRequested();
                var fields = item.Split('\t');
                if (fields is not [var metadata, var path] ||
                    !path.StartsWith(prefix, StringComparison.Ordinal) || path.Any(char.IsControl) ||
                    path.Contains('\\') || !seen.Add(path) ||
                    metadata.Split(' ') is not [var mode, var type, var objectId] ||
                    !IsFullObjectId(objectId) || objectId.Length != baseOid.Length)
                    return null;
                var relative = path[prefix.Length..];
                if (relative.Split('/').Any(part => part is "" or "." or "..")) return null;
                if (mode is "120000" && type is "blob" || mode is "160000" && type is "commit")
                    continue; // A link or gitlink is never a template body.
                if (mode is not ("100644" or "100755") || type != "blob") return null;
                if (relative.Contains('/') ||
                    !(relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                      relative.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))) continue;
                if (candidates.Count >= maxCandidates) return null;
                candidates.Add(objectId);
            }

            string? found = null;
            var remaining = blobLimit;
            foreach (var objectId in candidates)
            {
                if (remaining <= 0) return null;
                var source = await ReadAsync(root, remaining, "cat-file", "blob", objectId);
                if (source is null || source.Contains('\0')) return null;
                remaining -= Encoding.UTF8.GetByteCount(source);
                if (remaining < 0) return null;
                var trimmed = source.Trim();
                if (trimmed.Length == 0) continue;
                if (found is not null) return ""; // No implicit choice between multiple templates.
                found = trimmed;
            }
            return found ?? "";
        }

        async Task<string?> ReadMixedCaseDocsTemplateAsync(string root, string baseOid)
        {
            const string docs = "docs";
            const string name = "pull_request_template.md";
            // Only a bounded, nonrecursive listing of an exact committed docs
            // tree is admitted. Never enumerate the working directory, grep
            // other blobs, traverse gitlinks, or read a symlink target.
            var tree = await ReadAsync(root, 1024, "--literal-pathspecs", "ls-tree",
                "-z", "--full-tree", baseOid, "--", docs);
            if (tree is null) return null;
            if (tree.Length == 0) return "";
            var fields = tree.Split('\t');
            if (fields is not [var metadata, "docs\0"] ||
                metadata.Split(' ') is not [var mode, var type, var treeId] ||
                !IsFullObjectId(treeId) || treeId.Length != baseOid.Length || !IsKnownTreeEntry(mode, type)) return null;
            if (mode != "040000" || type != "tree") return "";

            // No new precedence over the already recognized root template.
            // Its existing fixed-link route above remains the only such route.
            var rootEntry = await ReadAsync(root, 1024, "--literal-pathspecs", "ls-tree",
                "-z", "--full-tree", baseOid, "--", name);
            if (rootEntry is null) return null;
            if (rootEntry.Length != 0) return "";

            // 256 KiB admits large ordinary docs folders while bounding the
            // full direct metadata even when unrelated long names dominate it.
            var listing = await ReadAsync(root, 256 * 1024, "ls-tree", "-z", "--full-tree", treeId);
            if (listing is null) return null;
            if (listing.Length == 0) return "";
            if (!listing.EndsWith('\0')) return null;

            string? selected = null;
            var found = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in listing[..^1].Split('\0'))
            {
                ct.ThrowIfCancellationRequested();
                var separator = item.IndexOf('\t');
                if (separator <= 0 || separator == item.Length - 1 ||
                    item[..separator].Split(' ') is not [var entryMode, var entryType, var objectId] ||
                    !IsFullObjectId(objectId) || objectId.Length != baseOid.Length ||
                    !IsKnownTreeEntry(entryMode, entryType)) return null;
                var file = item[(separator + 1)..];
                if (file is "." or ".." || file.Contains('/') || !seen.Add(file)) return null;
                if (!file.All(char.IsAscii) || !file.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (found)
                {
                    selected = null; // Case-fold collisions never pick a winner.
                    continue;
                }
                found = true;
                if ((entryMode is "100644" or "100755") && entryType == "blob")
                    selected = objectId;
            }
            if (selected is null) return "";
            var source = await ReadAsync(root, 64 * 1024, "cat-file", "blob", selected);
            return source is null || source.Contains('\0') ? null : source.Trim();
        }

        static bool IsKnownTreeEntry(string mode, string type) => (mode, type) is
            ("100644" or "100755" or "120000", "blob") or ("040000", "tree") or ("160000", "commit");

        async Task<string?> ReadAsync(string root, int max, params string[] argv)
        {
            var data = await _machine.RunLosslessLocalOutputAsync(root, "git", argv, ct,
                environment: CommitReviewEnvironment, maximumOutputBytes: max);
            return data.ExitCode == 0 ? new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(data.StdOut)) : null;
        }

        async Task<(string Root, string Common, string Branch, string BaseRef, string BaseOid, string HeadOid)?> ObserveAsync()
        {
            var owner = await ReadWorktreeOwnershipAsync(directory, ct);
            if (owner is null || !owner.Reference.StartsWith(heads, StringComparison.Ordinal) ||
                !_machine.SamePath(owner.Root, directory)) return null;
            var branch = owner.Reference[heads.Length..];
            if (branch.Length == 0 || branch.Any(char.IsControl)) return null;
            var key = await ReadAsync(owner.Root, 8192, "config", "--local", "--no-includes", "--null", "--get-all", $"branch.{branch}.t3-merge-base-ref");
            if (key is null || key.Length <= remotes.Length + 1 || key.IndexOf('\0') != key.Length - 1) return null;
            var full = key[..^1];
            if (!full.StartsWith(remotes, StringComparison.Ordinal) || !full[remotes.Length..].Contains('/') || full.Any(char.IsControl) ||
                (await RunReadOnlyComparisonAsync(owner.Root, ["check-ref-format", full], ct)).ExitCode != 0 ||
                (await RunReadOnlyComparisonAsync(owner.Root, ["symbolic-ref", "--quiet", full], ct)).ExitCode != 1) return null;
            var head = (await ReadAsync(owner.Root, 1024, "rev-parse", "--verify", "HEAD^{commit}"))?.TrimEnd('\r', '\n');
            var basis = (await ReadAsync(owner.Root, 1024, "rev-parse", "--verify", "--end-of-options", full + "^{commit}"))?.TrimEnd('\r', '\n');
            if (head is null || !IsFullObjectId(head) || basis is null ||
                expectedHead is not null && !string.Equals(head, expectedHead, StringComparison.OrdinalIgnoreCase) ||
                !IsFullObjectId(basis) || basis.Length != head.Length || basis == head) return null;
            return (owner.Root, owner.CommonDirectory, owner.Reference, full, basis, head);
        }
    }
}
