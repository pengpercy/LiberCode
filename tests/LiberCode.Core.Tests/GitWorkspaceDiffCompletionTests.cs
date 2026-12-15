using System.Diagnostics;
using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitWorkspaceDiffCompletionTests
{
    private const string Body = "line 1\nline 2\nline 3\nline 4\n";

    // Frozen GitVcsDriverCore.test.ts:2672–2770, native synchronous owner rather than network DTO.
    [Fact]
    public async Task FrozenCompletionKeepsEmptyLegacyAndAppendSeparateAndFallsBackForUnstagedRename()
    {
        using var fixture = new GitFixture();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var workspace = new GitWorkspaceService();
        var root = fixture.Path;
        fixture.Write("README.md", "changed\n");

        var first = await workspace.BeginWorkspaceFileDiffAsync(root, null, metadataOnly: true, stop.Token);
        Assert.True(first.Tracked.IsIncomplete);
        var firstToken = Assert.IsType<GitWorkspaceDiffCompletion>(first.CompletionToken);
        var unchanged = await firstToken.CompleteAsync(completionDelta: true, stop.Token);
        Assert.Equal<GitWorkspaceDiffCompletionMode?>(GitWorkspaceDiffCompletionMode.Unchanged, unchanged.CompletionMode);
        Assert.Empty(unchanged.Entries);
        Assert.False(unchanged.IsIncomplete);
        Assert.False((await firstToken.CompleteAsync(completionDelta: true, stop.Token)).IsAvailable);

        var legacy = await Complete(delta: false);
        Assert.Null(legacy.CompletionMode);
        Assert.Equal("README.md", Assert.Single(legacy.Entries).RelativePath);

        fixture.Write("untracked.txt", "new line\n");
        var listed = await workspace.BeginWorkspaceFileDiffAsync(root, null, metadataOnly: true, stop.Token);
        Assert.Equal("README.md", Assert.Single(listed.Tracked.Entries).RelativePath);
        var appended = await Assert.IsType<GitWorkspaceDiffCompletion>(listed.CompletionToken)
            .CompleteAsync(completionDelta: true, stop.Token);
        Assert.Equal<GitWorkspaceDiffCompletionMode?>(GitWorkspaceDiffCompletionMode.AppendFiles, appended.CompletionMode);
        Assert.Equal("untracked.txt", Assert.Single(appended.Entries).RelativePath);
        Assert.All(appended.Entries, row => Assert.Empty(row.Lines));

        fixture.Write("origin.txt", Body);
        fixture.Git("add", "--", "origin.txt");
        fixture.Git("commit", "-qm", "add origin");
        File.Delete(fixture.FilePath("origin.txt"));
        fixture.Write("renamed.txt", Body);
        var index = File.ReadAllBytes(fixture.FilePath(".git/index"));
        var head = fixture.Git("rev-parse", "HEAD");
        var before = await workspace.BeginWorkspaceFileDiffAsync(root, null, metadataOnly: true, stop.Token);
        Assert.Contains(before.Tracked.Entries, row => row is { RelativePath: "origin.txt", Status: "D" });
        Assert.DoesNotContain(before.Tracked.Entries, row => row.RelativePath == "renamed.txt");
        var renameFallback = await Assert.IsType<GitWorkspaceDiffCompletion>(before.CompletionToken)
            .CompleteAsync(completionDelta: true, stop.Token);
        Assert.Null(renameFallback.CompletionMode);
        var moved = Assert.Single(renameFallback.Entries, row => row.RelativePath == "renamed.txt");
        Assert.Equal(("R", "origin.txt", 0, 0), (moved.Status, moved.PreviousPath, moved.AddedLines, moved.RemovedLines));
        Assert.DoesNotContain(renameFallback.Entries, row => row.RelativePath == "origin.txt");
        Assert.Contains(renameFallback.Entries, row => row.RelativePath == "README.md");
        Assert.Contains(renameFallback.Entries, row => row.RelativePath == "untracked.txt");
        Assert.Equal(index, File.ReadAllBytes(fixture.FilePath(".git/index")));
        Assert.Equal(head, fixture.Git("rev-parse", "HEAD"));
        Assert.Equal(Body, File.ReadAllText(fixture.FilePath("renamed.txt")));
        Assert.False(File.Exists(fixture.FilePath(".git/FETCH_HEAD")));

        async Task<GitWorkspaceFileDiffSnapshot> Complete(bool delta)
        {
            var pass = await workspace.BeginWorkspaceFileDiffAsync(root, null, metadataOnly: true, stop.Token);
            return await Assert.IsType<GitWorkspaceDiffCompletion>(pass.CompletionToken).CompleteAsync(delta, stop.Token);
        }
    }

    [Theory]
    [InlineData("ambiguous")]
    [InlineData("line endings")]
    [InlineData("outside scope")]
    [InlineData("link")]
    [InlineData("staged deletion")]
    public async Task DoesNotGuessAnUnstagedMove(string kind)
    {
        if (kind == "link" && OperatingSystem.IsWindows()) return;
        using var fixture = new GitFixture();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var dir = kind == "outside scope" ? Directory.CreateDirectory(fixture.FilePath("app")).FullName : fixture.Path;
        const string oldPath = "origin.txt";
        var newPath = Path.Combine(dir, "renamed.txt");
        fixture.Write(oldPath, Body);
        fixture.Git("add", "--", oldPath);
        fixture.Git("commit", "-qm", "add origin");
        File.Delete(fixture.FilePath(oldPath));
        if (kind == "staged deletion") fixture.Git("add", "-u", "--", oldPath);
        if (kind == "link")
            File.CreateSymbolicLink(newPath, fixture.FilePath("README.md"));
        else
            File.WriteAllText(newPath, kind == "line endings" ? Body.Replace("\n", "\r\n", StringComparison.Ordinal) : Body);
        if (kind == "ambiguous") fixture.Write("same-again.txt", Body);

        var index = File.ReadAllBytes(fixture.FilePath(".git/index"));
        var preview = await new GitWorkspaceService().GetWorkspaceFileDiffSnapshotAsync(dir, stop.Token);
        Assert.True(preview.IsAvailable);
        Assert.DoesNotContain(preview.Entries, row => row.Status == "R");
        var added = Assert.Single(preview.Entries, row => row.RelativePath == "renamed.txt");
        Assert.Equal("A", added.Status);
        if (kind == "link")
        {
            Assert.True(added.LineCountsUnavailable);
            Assert.Empty(added.Lines);
        }
        Assert.Equal(index, File.ReadAllBytes(fixture.FilePath(".git/index")));
    }

    private sealed class GitFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-diff-completion-");
        public string Path => _root.FullName;
        public GitFixture()
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", FilePath(".git/no-hooks"));
            Write("README.md", "# test\n");
            Git("add", "--", "README.md");
            Git("commit", "-qm", "base");
        }
        public string FilePath(string name) => System.IO.Path.Combine(Path, name);
        public void Write(string name, string text) => File.WriteAllText(FilePath(name), text);
        public string Git(params string[] args)
        {
            var launch = new ProcessStartInfo("git") { WorkingDirectory = Path, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var key in launch.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                launch.Environment.Remove(key);
            launch.Environment["GIT_ALLOW_PROTOCOL"] = "";
            launch.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            launch.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            foreach (var arg in args) launch.ArgumentList.Add(arg);
            using var process = Process.Start(launch)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("The disposable fixture Git command did not finish.");
            }
            Assert.True(process.ExitCode == 0, error.GetAwaiter().GetResult());
            return output.GetAwaiter().GetResult().TrimEnd('\r', '\n');
        }
        public void Dispose() => _root.Delete(recursive: true);
    }
}
