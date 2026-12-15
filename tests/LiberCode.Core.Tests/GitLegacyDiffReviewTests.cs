using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitLegacyDiffReviewTests : IDisposable
{
    private readonly DirectoryInfo _checkout = Directory.CreateTempSubdirectory("libercode-legacy-git-diff-");

    [Theory]
    [InlineData("2f2f20b3f5cabcd6d0cec4d7a2cacd0a696e742061203d20313b0a",
        "2f2f20d0deb8c4baf3b5c4d6d0cec4d7a2cacd0a696e742061203d20323b0a", "// 初始中文注释", "// 修改后的中文注释")]
    [InlineData("2f2f20b9e8c1a4b9f8c8a320c1d6bcae0a696e742061203d20313b0a",
        "2f2f20b0c7c1b620b4e3b4e7c0da20baafb0e60a696e742061203d20323b0a", "// 배정번호 주석", "// 건조 담당자 변경")]
    public async Task RealLegacyDiffUsesPinnedBaseAndReadsBothUnicodeVersions(string oldHex, string newHex, string oldLine, string newLine)
    {
        var directory = _checkout.FullName;
        await Git("init", "-qb", "fixture");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.autocrlf", "false");
        await Git("config", "core.hooksPath", Path.Combine(directory, ".git", "no-hooks"));
        var project = _checkout.CreateSubdirectory("project").FullName;
        const string legacyFile = "legacy[1].c";
        const string visiblePath = "project/" + legacyFile;
        var file = Path.Combine(project, legacyFile);
        await File.WriteAllBytesAsync(file, Convert.FromHexString(oldHex));
        await File.WriteAllTextAsync(Path.Combine(project, "café.txt"), "plain UTF-8: 基线\n");
        await File.WriteAllTextAsync(Path.Combine(directory, "outside.txt"), "not in project\n");
        await Git("add", "--", ".");
        await Git("commit", "-qm", "base");
        var baseline = await Git("rev-parse", "HEAD");
        await Git("branch", "compare-base");
        const string headContents = "// third version stored only in HEAD\nint a = 99;\n";
        await File.WriteAllTextAsync(file, headContents);
        await Git("--literal-pathspecs", "add", "--", visiblePath);
        await Git("commit", "-qm", "advance HEAD with different file content");
        var head = await Git("rev-parse", "HEAD");
        await File.WriteAllBytesAsync(file, Convert.FromHexString(newHex));
        await File.WriteAllTextAsync(Path.Combine(project, "café.txt"), "plain UTF-8: café ☃\n");
        await File.WriteAllTextAsync(Path.Combine(directory, "outside.txt"), "outside scope\n");
        var index = Path.Combine(directory, ".git", "index");
        var indexBytes = await File.ReadAllBytesAsync(index);

        var service = new GitWorkspaceService();
        var snapshot = await service.GetWorkspaceFileDiffSnapshotAsync(project, "refs/heads/compare-base", CancellationToken.None);
        var legacy = Assert.Single(snapshot.Entries, row => row.RelativePath == visiblePath);
        Assert.Equal(baseline, snapshot.BaselineObject);
        Assert.NotEqual(head, snapshot.BaselineObject);
        Assert.Equal(headContents.TrimEnd('\n'), await Git("show", $"HEAD:{visiblePath}"));
        Assert.Equal(2, legacy.AddedLines);
        Assert.Equal(2, legacy.RemovedLines);
        Assert.Contains(legacy.Lines, line => line is { Marker: "-" } && line.Content == oldLine);
        Assert.Contains(legacy.Lines, line => line is { Marker: "+" } && line.Content == newLine);
        var utf8 = Assert.Single(snapshot.Entries, row => row.RelativePath == "project/café.txt");
        Assert.Contains(utf8.Lines, line => line is { Marker: "+" } && line.Content == "plain UTF-8: café ☃");
        Assert.Null(await service.ReadWorkspaceDiffFileVersionsAsync(project, directory, baseline, "outside.txt"));
        var full = Assert.IsType<GitDiffFileVersions>(await service.ReadWorkspaceDiffFileVersionsAsync(project, directory, baseline, visiblePath));
        Assert.Equal(oldLine + "\nint a = 1;\n", full.OldContents);
        var headVersions = Assert.IsType<GitDiffFileVersions>(await service.ReadWorkspaceDiffFileVersionsAsync(project, directory, head, visiblePath));
        Assert.Equal(headContents, headVersions.OldContents);
        Assert.Equal(full.NewContents, headVersions.NewContents);
        Assert.Equal(newLine + "\nint a = 2;\n", full.NewContents);
        Assert.Equal(indexBytes, await File.ReadAllBytesAsync(index));
        Assert.Equal(head, await Git("rev-parse", "HEAD"));
        Assert.False(File.Exists(Path.Combine(directory, ".git", "FETCH_HEAD")));
    }

    [Fact]
    public async Task AddedAndDeletedSidesUseTheScopedCheckoutAndNeverOpenTheAbsentSide()
    {
        var repo = _checkout.FullName;
        await Git("init", "-qb", "fixture");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));
        var folder = _checkout.CreateSubdirectory("project").FullName;
        var deleted = Path.Combine(folder, "README.md");
        await File.WriteAllTextAsync(deleted, "# test\n");
        await File.WriteAllTextAsync(Path.Combine(repo, "outside.txt"), "outside baseline\n");
        await Git("add", "--", ".");
        await Git("commit", "-qm", "base");
        var baseline = await Git("rev-parse", "HEAD");
        File.Delete(deleted);
        await File.WriteAllTextAsync(Path.Combine(folder, "added.ts"), "export const added = true;\n");
        File.Delete(Path.Combine(repo, "outside.txt"));
        var index = Path.Combine(repo, ".git", "index");
        var before = await File.ReadAllBytesAsync(index);

        var service = new GitWorkspaceService();
        Assert.Equal(new GitDiffFileVersions("", "export const added = true;\n"),
            await service.ReadWorkspaceDiffFileVersionsAsync(folder, repo, baseline, "project/added.ts",
                sides: GitDiffVersionSides.Added));
        Assert.Equal(new GitDiffFileVersions("# test\n", ""),
            await service.ReadWorkspaceDiffFileVersionsAsync(folder, repo, baseline, "project/README.md",
                sides: GitDiffVersionSides.Deleted));
        Assert.Null(await service.ReadWorkspaceDiffFileVersionsAsync(folder, repo, baseline, "outside.txt",
            sides: GitDiffVersionSides.Deleted));
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
    }

    [Fact]
    public async Task RenamedVersionsKeepOldTreeAndNewDiskPathsSeparateAndScoped()
    {
        await Git("init", "-qb", "fixture");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.autocrlf", "false");
        var repo = _checkout.FullName;
        await Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));
        var folder = _checkout.CreateSubdirectory("project").FullName;
        var a = Path.Combine(folder, "a.ts");
        var b = Path.Combine(folder, "b.ts");
        var gone = Path.Combine(folder, "gone.ts");
        var outside = Path.Combine(repo, "outside.ts");
        const string oldA = "base a\n", oldB = "base b\n", newA = "disk a\n", newB = "disk b\n", deleted = "removed base\n";
        await File.WriteAllTextAsync(a, oldA);
        await File.WriteAllTextAsync(b, oldB);
        await File.WriteAllTextAsync(gone, deleted);
        await File.WriteAllTextAsync(outside, "not authorized\n");
        var canLink = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
        if (canLink) File.CreateSymbolicLink(Path.Combine(folder, "alias.ts"), outside);
        await Git("add", "--", ".");
        await Git("commit", "-qm", "baseline");
        var baseline = await Git("rev-parse", "HEAD");
        await File.WriteAllTextAsync(a, newA);
        await File.WriteAllTextAsync(b, newB);
        File.Delete(gone);
        var index = Path.Combine(repo, ".git", "index");
        var before = await File.ReadAllBytesAsync(index);

        // Frozen swapped-rename and deleted-path oracle, independent of Git similarity
        // heuristics. The mounted native test separately uses genuine rename records.
        const string aToB = "diff --git a/a.ts b/b.ts\nrename from a.ts\nrename to b.ts\n";
        const string bToA = "diff --git a/b.ts b/a.ts\nrename from b.ts\nrename to a.ts\n";
        const string remove = "diff --git a/gone.ts b/gone.ts\ndeleted file mode 100644\n--- a/gone.ts\n+++ /dev/null\n";
        var rows = UnifiedDiffParser.Parse(aToB + bToA + remove);
        var toA = Assert.Single(rows, row => row.Content == "a.ts");
        var toB = Assert.Single(rows, row => row.Content == "b.ts");
        var toGone = Assert.Single(rows, row => row.Content == "gone.ts");
        Assert.Equal(ParsedDiffLineKind.Rename, toA.Kind);
        Assert.Equal("b.ts", toA.PreviousPath);
        Assert.Equal(ParsedDiffLineKind.Rename, toB.Kind);
        Assert.Equal("a.ts", toB.PreviousPath);
        Assert.Equal(ParsedDiffLineKind.EmptyRemoval, toGone.Kind);
        Assert.Null(toGone.PreviousPath);
        var service = new GitWorkspaceService();
        Task<GitDiffFileVersions?> Read(string next, string previous) =>
            service.ReadWorkspaceDiffFileVersionsAsync(folder, repo, baseline, next, previousPath: previous);
        Assert.Equal(new GitDiffFileVersions(oldB, newA), await Read("project/" + toA.Content, "project/" + toA.PreviousPath));
        Assert.Equal(new GitDiffFileVersions(oldA, newB), await Read("project/" + toB.Content, "project/" + toB.PreviousPath));
        Assert.Equal(new GitDiffFileVersions(deleted, ""), await service.ReadWorkspaceDiffFileVersionsAsync(
            folder, repo, baseline, "project/" + toGone.Content, sides: GitDiffVersionSides.Deleted));
        Assert.Null(await Read("project/a.ts", "outside.ts"));
        Assert.Null(await Read("outside.ts", "project/b.ts"));
        Assert.Null(await Read("project/a.ts", "project/../outside.ts"));
        Assert.Null(await Read("project/a.ts", "project/a.ts"));
        Assert.Null(await service.ReadWorkspaceDiffFileVersionsAsync(folder, repo, baseline, "project/a.ts",
            sides: GitDiffVersionSides.Added, previousPath: "project/b.ts"));
        if (canLink)
        {
            Assert.Null(await Read("project/a.ts", "project/alias.ts"));
            File.Delete(a);
            File.CreateSymbolicLink(a, outside);
            Assert.Null(await Read("project/a.ts", "project/b.ts"));
        }
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
        Assert.Equal(baseline, await Git("rev-parse", "HEAD"));
        Assert.False(File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")));
    }

    private async Task<string> Git(params string[] args)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var start = new ProcessStartInfo("git") { WorkingDirectory = _checkout.FullName };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, limit.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _checkout.Delete(recursive: true);
}
