using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkspaceTextCreateTests
{
    [Fact]
    public async Task AbsoluteWriteReturnsOutsideRootWithoutCreatingTheReport()
    {
        // WorkspaceFileSystem.test.ts:430: no existing destination on either side.
        var cwd = Directory.CreateTempSubdirectory("workspace-report-");
        var outside = Directory.CreateTempSubdirectory("outside-report-");
        try
        {
            var absolute = Path.Combine(outside.FullName, "cleanup-report.md");
            var result = await WorkspaceTextCreate.CreateAsync(cwd.FullName, absolute, "# Edited\n");
            Assert.Equal(WorkspaceTextCreateStatus.OutsideRoot, result.Status);
            Assert.Null(result.Path);
            Assert.Empty(cwd.EnumerateFileSystemInfos());
            Assert.Empty(outside.EnumerateFileSystemInfos());
        }
        finally
        {
            outside.Delete(recursive: true);
            cwd.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OnlyAbsoluteSpellingGetsTheSpecificCreationRefusal()
    {
        var root = Directory.CreateTempSubdirectory("workspace-relative-");
        try
        {
            var absolute = Path.Combine(root.FullName, "inside.md");
            Assert.Equal(WorkspaceTextCreateStatus.OutsideRoot,
                (await WorkspaceTextCreate.CreateAsync(root.FullName, absolute, "draft")).Status);
            foreach (var invalid in new[] { "../report.md", "notes//report.md", "C:report.md", ".git/report.md" })
                Assert.Equal(WorkspaceTextCreateStatus.Unavailable,
                    (await WorkspaceTextCreate.CreateAsync(root.FullName, invalid, "draft")).Status);
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task BareRootCanCreateTextOnlyThroughItsRegisteredCheckout()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/git")) return;
        var fixture = Directory.CreateTempSubdirectory("workspace-text-create-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var root = fixture.FullName;
        var seed = Path.Combine(root, "seed");
        var bare = Path.Combine(root, "repo.git");
        var checkout = Path.Combine(bare, "main");
        try
        {
            await Git(root, "init", "-qb", "main", seed);
            await Git(seed, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "fixture only");
            await Git(root, "clone", "--bare", "-q", seed, bare);
            await Git(bare, "worktree", "add", "-q", "--detach", checkout, "HEAD");

            var path = Path.Combine(checkout, "plan.md");
            var created = await WorkspaceTextCreate.CreateAsync(bare, "main/plan.md", "ok\n", deadline.Token);
            Assert.Equal(WorkspaceTextCreateStatus.Created, created.Status);
            Assert.Equal(path, created.Path);
            Assert.Equal("ok\n", await File.ReadAllTextAsync(path, deadline.Token));
            var exists = await WorkspaceTextCreate.CreateAsync(bare, "main/plan.md", "other", deadline.Token);
            Assert.Equal(WorkspaceTextCreateStatus.Exists, exists.Status);
            Assert.Equal("ok\n", await File.ReadAllTextAsync(path, deadline.Token));
        }
        finally { fixture.Delete(recursive: true); }

        async Task Git(string directory, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(directory, "/usr/bin/git",
                ["-c", "core.hooksPath=/dev/null", .. args], deadline.Token, environment: new Dictionary<string, string>
                {
                    ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_GLOBAL"] = "/dev/null",
                    ["GIT_CONFIG_NOSYSTEM"] = "1"
                });
            Assert.True(result.ExitCode == 0, result.StdErr);
        }
    }
}
