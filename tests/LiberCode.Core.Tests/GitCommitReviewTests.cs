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

    private async Task<string> Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _repo.FullName };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.RunProcessAsync(start, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _repo.Delete(recursive: true);
}
