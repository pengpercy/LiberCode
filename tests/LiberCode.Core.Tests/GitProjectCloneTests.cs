using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitProjectCloneTests
{
    [Fact]
    public void GitStderrReportsExactProgressAndSafeFatalDetails()
    {
        var output = new GitCloneOutput("/fixture/private");
        var progress = new[]
        {
            "Cloning into 't3code'...",
            "remote: Enumerating objects: 10, done.",
            "Receiving objects:  40% (4/10), 1.00 MiB | 2.00 MiB/s",
            "Receiving objects: 100% (10/10), 2.50 MiB | 2.00 MiB/s, done.",
            "fatal: early EOF",
            "fatal: unable to access 'https://fixture:demo@marker@github.com/octocat/t3code.git/': could not resolve host"
        }.Select(output.Accept).OfType<GitCloneProgress>().ToArray();

        Assert.Equal(new GitCloneProgress[]
        {
            new("counting", null, null),
            new("receiving", 40, "1.00 MiB | 2.00 MiB/s"),
            new("receiving", 100, "2.50 MiB | 2.00 MiB/s")
        }, progress);
        Assert.Equal("fatal: early EOF fatal: unable to access 'https://github.com/octocat/t3code.git/': could not resolve host", output.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAndExistingDestinationCannotPromoteOrRemoveAClone(bool missingParents)
    {
        var parent = Directory.CreateTempSubdirectory("libercode-clone-owner-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var source = parent.CreateSubdirectory("source").FullName;
            await Git("init", "-qb", "main");
            await Git("config", "user.name", "Fixture");
            await Git("config", "user.email", "fixture@example.invalid");
            await Git("config", "commit.gpgsign", "false");
            await Git("config", "core.hooksPath", Path.Combine(source, ".git", "no-hooks"));
            await File.WriteAllTextAsync(Path.Combine(source, "README.md"), "actual repository\n", deadline.Token);
            await Git("add", "--", ".");
            await Git("commit", "-qm", "actual repo");

            var occupied = parent.CreateSubdirectory("occupied").FullName;
            var ownedFile = Path.Combine(occupied, "keep.txt");
            await File.WriteAllTextAsync(ownedFile, "existing files are not ours", deadline.Token);
            var result = await GitProjectClone.RunAsync(source, occupied, new Observe(_ => { }), deadline.Token);
            Assert.Null(result.Directory);
            Assert.Equal("existing files are not ours", await File.ReadAllTextAsync(ownedFile, deadline.Token));

            string Target(string path) => missingParents ? Path.Combine(path, "nested", "checkout") : path;

            var concurrent = Path.Combine(parent.FullName, "concurrently created");
            var created = 0;
            var raced = await GitProjectClone.RunAsync(source, Target(concurrent), new Observe(_ =>
            {
                if (Interlocked.Exchange(ref created, 1) != 0) return;
                Assert.False(Directory.Exists(concurrent));
                Directory.CreateDirectory(concurrent);
                File.WriteAllText(Path.Combine(concurrent, "owner.txt"), "created while clone was running");
            }), deadline.Token);
            Assert.Equal(1, created);
            Assert.Null(raced.Directory);
            Assert.Equal("created while clone was running", File.ReadAllText(Path.Combine(concurrent, "owner.txt")));
            Assert.False(Directory.Exists(Path.Combine(concurrent, ".git")));
            Assert.False(Directory.Exists(Path.Combine(concurrent, "nested")));

            if (missingParents)
            {
                var blocked = await GitProjectClone.RunAsync(source, Target(ownedFile),
                    new Observe(_ => Assert.Fail("file ancestor")), deadline.Token);
                Assert.Null(blocked.Directory);
                var unsafePath = Path.Combine(parent.FullName, "ignored", "..", "escaped");
                var unsafeResult = await GitProjectClone.RunAsync(source, unsafePath,
                    new Observe(_ => Assert.Fail("path traversal")), deadline.Token);
                Assert.Null(unsafeResult.Directory);
                Assert.False(Directory.Exists(Path.Combine(parent.FullName, "escaped")));
                if (!OperatingSystem.IsWindows())
                {
                    var outside = parent.CreateSubdirectory("outside");
                    var link = Path.Combine(parent.FullName, "redirect");
                    Directory.CreateSymbolicLink(link, outside.FullName);
                    var linked = await GitProjectClone.RunAsync(source, Path.Combine(link, "checkout"),
                        new Observe(_ => Assert.Fail("linked ancestor")), deadline.Token);
                    Assert.Null(linked.Directory);
                    var lateLink = Path.Combine(parent.FullName, "late redirect");
                    var inserted = 0;
                    var late = await GitProjectClone.RunAsync(source, Target(lateLink), new Observe(_ =>
                    {
                        if (Interlocked.Exchange(ref inserted, 1) == 0)
                            Directory.CreateSymbolicLink(lateLink, outside.FullName);
                    }), deadline.Token);
                    Assert.Null(late.Directory);
                    Assert.Equal(outside.FullName, new DirectoryInfo(lateLink).LinkTarget);
                    Assert.Empty(outside.EnumerateFileSystemInfos());

                    // Point back at the same stage, so checking just the marker would still pass.
                    var original = parent.CreateSubdirectory("original").FullName;
                    var moved = Path.Combine(parent.FullName, "moved");
                    var redirected = 0;
                    var changed = await GitProjectClone.RunAsync(source, Target(Path.Combine(original, "requested")),
                        new Observe(_ =>
                        {
                            if (Interlocked.Exchange(ref redirected, 1) != 0) return;
                            Directory.Move(original, moved);
                            Directory.CreateSymbolicLink(original, moved);
                        }), deadline.Token);
                    Assert.Null(changed.Directory);
                    Assert.Equal(moved, new DirectoryInfo(original).LinkTarget);
                    Assert.False(Directory.Exists(Path.Combine(moved, "requested")));
                    Assert.Single(Directory.EnumerateDirectories(moved, ".libercode-clone-*"));
                }
            }

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var cancelled = Path.Combine(parent.FullName, "cancelled");
            var observed = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitProjectClone.RunAsync(source, Target(cancelled),
                new Observe(_ => { Interlocked.Increment(ref observed); cancel.Cancel(); }), cancel.Token));
            Assert.True(observed > 0);
            Assert.False(Directory.Exists(cancelled));
            Assert.Empty(parent.EnumerateDirectories(".libercode-clone-*"));
            Assert.Equal("existing files are not ours", await File.ReadAllTextAsync(ownedFile, deadline.Token));

            async Task Git(params string[] args)
            {
                var command = await ProjectMachine.Local.RunAsync(source, "git", args, deadline.Token, environment:
                    new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
                Assert.True(command.ExitCode == 0, command.StdErr);
            }
        }
        finally { parent.Delete(recursive: true); }
    }

    [Fact]
    public void PromotionNeverReplacesAnEmptyFolderOrSymbolicLink()
    {
        var parent = Directory.CreateTempSubdirectory("libercode-clone-promotion-");
        try
        {
            var checkout = Path.Combine(parent.FullName, "checkout");
            Assert.True(GitCloneDirectories.TryCreateStage(checkout));
            Assert.False(GitCloneDirectories.TryCreateStage(checkout));
            File.WriteAllText(Path.Combine(checkout, "clone.txt"), "clone data");
            var destination = parent.CreateSubdirectory("concurrent destination").FullName;
            Assert.False(GitCloneDirectories.TryPromoteNewCheckout(checkout, destination));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));

            if (!OperatingSystem.IsWindows())
            {
                var symlink = Path.Combine(parent.FullName, "destination link");
                Directory.CreateSymbolicLink(symlink, destination);
                Assert.False(GitCloneDirectories.TryPromoteNewCheckout(checkout, symlink));
                Assert.NotNull(new DirectoryInfo(symlink).LinkTarget);
                Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            }

            var newDestination = Path.Combine(parent.FullName, "new destination");
            Assert.True(GitCloneDirectories.TryPromoteNewCheckout(checkout, newDestination));
            Assert.Equal("clone data", File.ReadAllText(Path.Combine(newDestination, "clone.txt")));
        }
        finally { parent.Delete(recursive: true); }
    }

    private sealed class Observe(Action<GitCloneProgress> update) : IProgress<GitCloneProgress>
    {
        public void Report(GitCloneProgress value) => update(value);
    }
}
