using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitCommitReviewTests : IDisposable
{
    private readonly DirectoryInfo _repo = Directory.CreateTempSubdirectory("libercode-commit-review-");

    [Fact]
    public async Task ReadsTheStoredParentAndNeverRunsConfiguredDiffPrograms()
    {
        var root = _repo.FullName;
        await InitializeAsync();
        var project = _repo.CreateSubdirectory("project").FullName;
        var text = Path.Combine(project, "scope.txt");
        var binary = Path.Combine(project, "fixture.bin");
        var capture = Path.Combine(root, "program-ran");
        var fixture = Path.Combine(root, ".git", "review-filter");
        await ExecutableFixture.WriteAsync(fixture, $"#!/bin/sh\nprintf 'ran' > '{capture.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal)}'\n");
        var command = "'" + fixture.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        await Git("config", "diff.fixture.command", command);
        await Git("config", "diff.fixture.textconv", command);
        await File.WriteAllTextAsync(Path.Combine(root, ".gitattributes"), "*.txt diff=fixture\n");
        await File.WriteAllTextAsync(Path.Combine(root, "outside.txt"), "outside base\n");
        await File.WriteAllTextAsync(text, "before\n");
        await File.WriteAllBytesAsync(binary, [0, 1, 2]);
        await CommitAsync("first");
        var parent = await Git("rev-parse", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(root, "outside.txt"), "outside new\n");
        await File.WriteAllTextAsync(text, "after\n");
        await File.WriteAllBytesAsync(binary, [0, 3, 4]);
        await CommitAsync("selected");
        var head = await Git("rev-parse", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(root, ".git", "info", "grafts"), head + "\n");
        await File.WriteAllTextAsync(text, "dirty working data\n");
        var service = new GitWorkspaceService();
        var review = Assert.IsType<GitCommitReview>(await service.ReadCommitReviewAsync(project, head, CancellationToken.None));
        Assert.Equal(parent, review.Base);
        Assert.Equal(head, review.Head);
        Assert.DoesNotContain("outside.txt", review.Patch, StringComparison.Ordinal);
        Assert.DoesNotContain("dirty working data", review.Patch, StringComparison.Ordinal);
        var selected = Assert.Single(review.Files, entry => entry.RelativePath == "project/scope.txt");
        var file = Assert.IsType<GitCommitFileReview>(
            await service.ReadCommitReviewFileAsync(project, review, selected, CancellationToken.None));
        Assert.Equal(new GitDiffFileVersions("before\n", "after\n"), file.Versions);
        Assert.DoesNotContain("fixture.bin", file.Patch, StringComparison.Ordinal);
        var binaryFile = Assert.Single(review.Files, entry => entry.RelativePath == "project/fixture.bin");
        Assert.True(binaryFile.IsBinary);
        Assert.Null(Assert.IsType<GitCommitFileReview>(
            await service.ReadCommitReviewFileAsync(project, review, binaryFile, CancellationToken.None)).Versions);
        Assert.False(File.Exists(capture));
    }

    [Fact]
    public async Task RefusesAnOversizedRawPatchWithoutChangingTheCheckout()
    {
        await InitializeAsync();
        var path = Path.Combine(_repo.FullName, "large.txt");
        await File.WriteAllTextAsync(path, "small\n");
        await CommitAsync("first");
        await File.WriteAllTextAsync(path, new string('x', 2 * 1024 * 1024 + 100) + "\n");
        await CommitAsync("large");
        await File.WriteAllTextAsync(path, "dirty\n");
        var head = await Git("rev-parse", "HEAD");
        var index = Path.Combine(_repo.FullName, ".git", "index");
        var bytes = await File.ReadAllBytesAsync(index);
        Assert.Null(await new GitWorkspaceService().ReadCommitReviewAsync(_repo.FullName, head, CancellationToken.None));
        Assert.Equal("dirty\n", await File.ReadAllTextAsync(path));
        Assert.Equal(head, await Git("rev-parse", "HEAD"));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(index));
    }

    [Fact]
    public async Task RootReviewUsesTheEmptyTreeButDoesNotTreatAShallowBoundaryAsRoot()
    {
        await InitializeAsync();
        var cwd = _repo.FullName;
        var readme = Path.Combine(cwd, "README.md");
        var emptyFile = Path.Combine(cwd, ".git", "fixture-empty");
        await File.WriteAllBytesAsync(emptyFile, []);
        var empty = await Git("hash-object", "-t", "tree", emptyFile);
        await File.WriteAllTextAsync(readme, "# test\n");
        await CommitAsync("root");
        var root = await Git("rev-parse", "HEAD");
        await File.WriteAllTextAsync(readme, "# boundary\n");
        await CommitAsync("boundary");
        var head = await Git("rev-parse", "HEAD");
        await File.WriteAllTextAsync(readme, "uncommitted\n");
        var index = Path.Combine(cwd, ".git", "index");
        var indexBefore = await File.ReadAllBytesAsync(index);
        string[] Objects() => Directory.GetFiles(Path.Combine(cwd, ".git", "objects"), "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).ToArray();
        var objectsBefore = Objects();
        var service = new GitWorkspaceService();
        var full = Assert.IsType<GitCommitReview>(await service.ReadCommitReviewAsync(cwd, root, CancellationToken.None));
        Assert.Equal(empty, full.Base);
        Assert.Equal(root, full.Head);
        Assert.Contains("+# test", full.Patch, StringComparison.Ordinal);
        Assert.DoesNotContain("boundary", full.Patch, StringComparison.Ordinal);
        var file = Assert.Single(full.Files);
        Assert.Equal(("A", "README.md", 1, 0), (file.Status, file.RelativePath, file.AddedLines, file.RemovedLines));
        var cheap = Assert.IsType<GitCommitReview>(await ReadDeferred(service, cwd, root));
        Assert.Equal(empty, cheap.Base);
        Assert.Empty(cheap.Patch);
        Assert.True(typeof(GitCommitReview).GetProperty("PatchesDeferred")?.GetValue(cheap) is true);
        Assert.Equal(full.Files.ToArray(), cheap.Files.ToArray());
        var picked = Assert.IsType<GitCommitFileReview>(await service.ReadCommitReviewFileAsync(cwd, cheap, Assert.Single(cheap.Files), CancellationToken.None));
        Assert.Equal(new GitDiffFileVersions("", "# test\n"), picked.Versions);
        var shallow = Directory.CreateTempSubdirectory("libercode-shallow-review-");
        try
        {
            await RunGit("file", "clone", "--quiet", "--depth=1", new Uri(cwd).AbsoluteUri, shallow.FullName);
            Assert.True(File.Exists(Path.Combine(shallow.FullName, ".git", "shallow")));
            Assert.Null(await service.ReadCommitReviewAsync(shallow.FullName, head, CancellationToken.None));
            Assert.Null(await ReadDeferred(service, shallow.FullName, head));
            Assert.Null(await service.ReadCommitReviewFileAsync(shallow.FullName,
                cheap with { Checkout = shallow.FullName, Head = head }, Assert.Single(cheap.Files), CancellationToken.None));
        }
        finally { shallow.Delete(recursive: true); }
        Assert.Equal(head, await Git("rev-parse", "HEAD"));
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(index));
        Assert.Equal("uncommitted\n", await File.ReadAllTextAsync(readme));
        Assert.Equal(objectsBefore, Objects());
    }

    [Fact]
    public async Task RootMetadataDoesNotReadOrRequireAnOversizedPatch()
    {
        await InitializeAsync();
        await File.WriteAllTextAsync(Path.Combine(_repo.FullName, "large.txt"), new string('x', 2 * 1024 * 1024 + 100) + "\n");
        await CommitAsync("oversized root");
        var root = await Git("rev-parse", "HEAD");
        var service = new GitWorkspaceService();
        var result = Assert.IsType<GitCommitReview>(await ReadDeferred(service, _repo.FullName, root));
        Assert.Empty(result.Patch);
        Assert.Equal(1, Assert.Single(result.Files).AddedLines);
        Assert.Null(await service.ReadCommitReviewAsync(_repo.FullName, root, CancellationToken.None));
    }

    [Fact]
    public async Task OwnsImmutableGitlinkRevisionsWithoutOpeningTheDirtySubmodule()
    {
        await InitializeAsync();
        var root = _repo.FullName;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = cancellation.Token;
        var childOrigin = Directory.CreateTempSubdirectory("libercode-commit-gitlink-origin-");
        const string relative = "module with space";
        var child = Path.Combine(root, relative);
        try
        {
            await InChild(childOrigin.FullName, "init", "-qb", "main");
            await File.WriteAllTextAsync(Path.Combine(childOrigin.FullName, "sub.txt"), "first sibling\n", token);
            await InChild(childOrigin.FullName, "add", "sub.txt");
            await InChild(childOrigin.FullName, "commit", "-qm", "first child");
            var oldOid = await InChild(childOrigin.FullName, "rev-parse", "HEAD");
            await File.WriteAllTextAsync(Path.Combine(root, "readme.txt"), "root\n", token);
            await CommitAsync("root");
            await RunGit("file", "submodule", "add", "--", new Uri(childOrigin.FullName).AbsoluteUri, relative);
            await CommitAsync("base link");
            var parent = await Git("rev-parse", "HEAD");

            var childText = Path.Combine(child, "sub.txt");
            await File.WriteAllTextAsync(childText, "second sibling\n", token);
            await InChild(child, "add", "sub.txt");
            await InChild(child, "commit", "-qm", "second child");
            var newOid = await InChild(child, "rev-parse", "HEAD");
            await Git("add", "--", relative);
            await File.WriteAllTextAsync(childText, "private dirty child\n", token);
            var service = new GitWorkspaceService();
            var worktree = await service.GetWorkspaceFileDiffSnapshotAsync(root, token);
            Assert.True(worktree.IsAvailable);
            var mutableLink = Assert.Single(worktree.Entries, entry => entry.RelativePath == relative);
            // Reflect this property only in the mutable witness, so the exact old source can compile;
            // immutable kind and both concrete Gitlink OIDs below are the actual intended red.
            Assert.Null(typeof(GitFileDiffEntry).GetProperty("GitLinkRevisions")?.GetValue(mutableLink));
            await Git("commit", "-qm", "advance pin");
            var selected = await Git("rev-parse", "HEAD");
            await File.WriteAllTextAsync(Path.Combine(root, "readme.txt"), "different working HEAD\n", token);
            await Git("add", "readme.txt");
            await Git("commit", "-qm", "different HEAD");
            var currentHead = await Git("rev-parse", "HEAD");
            var index = Path.Combine(root, ".git", "index");
            var indexBytes = await File.ReadAllBytesAsync(index, token);

            var immutable = Assert.IsType<GitCommitReview>(await service.ReadCommitReviewAsync(root, selected, token));
            Assert.Equal((parent, selected), (immutable.Base, immutable.Head));
            var link = Assert.Single(immutable.Files, entry => entry.RelativePath == relative);
            Assert.True(link.IsGitLink);
            AssertGitLinkOid(link, "OldObject", oldOid);
            AssertGitLinkOid(link, "NewObject", newOid);
            // Immutable review uses the exact same OIDs even if a repository
            // normally prefers showing child history rather than short metadata.
            await Git("config", "diff.submodule", "log");
            var configured = Assert.IsType<GitCommitReview>(await service.ReadCommitReviewAsync(root, selected, token));
            var configuredLink = Assert.Single(configured.Files, entry => entry.RelativePath == relative);
            Assert.True(configuredLink.IsGitLink);
            AssertGitLinkOid(configuredLink, "OldObject", oldOid);
            AssertGitLinkOid(configuredLink, "NewObject", newOid);
            var picked = Assert.IsType<GitCommitFileReview>(await service.ReadCommitReviewFileAsync(root, immutable, link, token));
            Assert.Null(picked.Versions);
            Assert.Contains("-Subproject commit " + oldOid, picked.Patch, StringComparison.Ordinal);
            Assert.Contains("+Subproject commit " + newOid, picked.Patch, StringComparison.Ordinal);
            Assert.DoesNotContain("private dirty child", picked.Patch, StringComparison.Ordinal);
            Assert.DoesNotContain("second sibling", picked.Patch, StringComparison.Ordinal);
            Assert.Equal("private dirty child\n", await File.ReadAllTextAsync(childText, token));
            Assert.Equal(currentHead, await Git("rev-parse", "HEAD"));
            Assert.Equal(indexBytes, await File.ReadAllBytesAsync(index, token));
        }
        finally { childOrigin.Delete(recursive: true); }

        async Task<string> InChild(string workingDirectory, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(workingDirectory, "git",
                ["-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "-c", "commit.gpgsign=false", "-c", "core.hooksPath=fixture-no-hooks", .. args], token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_ALLOW_PROTOCOL"] = ""
                });
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void AssertGitLinkOid(GitFileDiffEntry entry, string property, string expected)
        {
            var revisions = typeof(GitFileDiffEntry).GetProperty("GitLinkRevisions")?.GetValue(entry);
            Assert.NotNull(revisions);
            Assert.Equal(expected, revisions.GetType().GetProperty(property)?.GetValue(revisions));
        }
    }

    private static Task<GitCommitReview?> ReadDeferred(GitWorkspaceService service, string cwd, string head)
    {
        var method = typeof(GitWorkspaceService).GetMethod("ReadCommitReviewMetadataAsync", [typeof(string), typeof(string), typeof(CancellationToken)]);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<Task<GitCommitReview?>>(method.Invoke(service, [cwd, head, CancellationToken.None]));
    }

    private async Task InitializeAsync()
    {
        await Git("init", "-qb", "main");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_repo.FullName, ".git", "no-hooks"));
    }

    private async Task CommitAsync(string subject)
    {
        await Git("add", "--", ".");
        await Git("commit", "-qm", subject);
    }

    private Task<string> Git(params string[] args) => RunGit("", args);

    private async Task<string> RunGit(string protocol, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _repo.FullName };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = protocol;
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.RunProcessAsync(start, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _repo.Delete(recursive: true);
}
