using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitWorkspaceChangeSummaryTests
{
    [Fact]
    public async Task CountsTrackedAndUntrackedFilesWithoutRequestingAUnifiedPatchOrWritingTheCheckout()
    {
        using var fixture = new LocalGitSummaryFixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await fixture.Git(token, "init", "-qb", "fixture", "--template=");
        await fixture.Text("tracked.txt", "alpha\nobsolete\nkept\n", token);
        await fixture.Bytes("tracked.bin", [0, 1, 0, 2], token);
        await fixture.Text(".gitignore", "ignored.txt\n", token);
        await fixture.Git(token, "add", "--", "tracked.txt", "tracked.bin", ".gitignore");
        await fixture.Git(token, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "-qm", "baseline");
        // Two insertions / one deletion, one tracked binary change, two
        // untracked text lines, and one untracked binary file.
        await fixture.Text("tracked.txt", "alpha\nreplacement\nkept\nextra\n", token);
        await fixture.Bytes("tracked.bin", [0, 3, 0, 4], token);
        await fixture.Text("draft.txt", "one\ntwo\n", token);
        await fixture.Bytes("draft.bin", [0, 5, 0, 6], token);
        await fixture.Text("ignored.txt", "excluded\nexcluded\nexcluded\n", token);

        var index = Path.Combine(fixture.Root, ".git", "index");
        var originalIndex = await File.ReadAllBytesAsync(index, token);
        var head = await fixture.Git(token, "rev-parse", "HEAD");
        string[] files = ["tracked.txt", "tracked.bin", "draft.txt", "draft.bin", "ignored.txt"];
        var originals = await Task.WhenAll(files.Select(name => File.ReadAllBytesAsync(Path.Combine(fixture.Root, name), token)));
        var observed = new ConcurrentQueue<string[]>();
        var git = new GitWorkspaceService(new ProjectMachine(command: (cwd, executable, args, input, environment, ct) =>
        {
            Assert.Equal("git", executable);
            Assert.True(ProjectMachine.Local.SamePath(cwd, fixture.Root));
            observed.Enqueue(args.ToArray());
            return fixture.Run(cwd, args, input, environment, ct);
        }));

        var summary = await git.ReadWorkspaceChangeSummaryAsync(fixture.Root, token);
        Assert.True(summary.IsAvailable);
        Assert.True(summary.HasChanges);
        Assert.False(summary.CountsIncomplete);
        Assert.Equal((4, 4L, 1L), (summary.FileCount!.Value, summary.AddedLines, summary.RemovedLines));

        var diff = Assert.Single(observed, args => args.Contains("diff", StringComparer.Ordinal));
        Assert.Contains("--raw", diff);
        Assert.Contains("--numstat", diff);
        Assert.Contains("-z", diff);
        Assert.DoesNotContain("--patch", diff);
        Assert.DoesNotContain("-p", diff);
        Assert.DoesNotContain("--src-prefix=a/", diff);
        Assert.Contains(observed, args => args.Contains("ls-files", StringComparer.Ordinal) &&
            args.Contains("--others", StringComparer.Ordinal) && args.Contains("--exclude-standard", StringComparer.Ordinal));

        Assert.Equal(originalIndex, await File.ReadAllBytesAsync(index, token));
        Assert.Equal(head, await fixture.Git(token, "rev-parse", "HEAD"));
        for (var i = 0; i < files.Length; i++)
            Assert.Equal(originals[i], await File.ReadAllBytesAsync(Path.Combine(fixture.Root, files[i]), token));
    }

    [Fact]
    public async Task MissingRepositoryIsNotAnAvailableCleanWorkingTree()
    {
        using var fixture = new LocalGitSummaryFixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var git = new GitWorkspaceService(new ProjectMachine(command: (cwd, executable, args, input, environment, ct) =>
        {
            Assert.Equal("git", executable);
            Assert.True(ProjectMachine.Local.SamePath(cwd, fixture.Root));
            return fixture.Run(cwd, args, input, environment, ct);
        }));
        var result = await git.ReadWorkspaceChangeSummaryAsync(fixture.Root, token);
        Assert.False(result.IsAvailable);
        Assert.Null(result.FileCount);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".git")));
    }

    [Fact]
    public async Task UntrackedFileBeyondTheTextBudgetStillCountsAsDirtyWithoutInventedLines()
    {
        using var fixture = new LocalGitSummaryFixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        await fixture.Git(token, "init", "-qb", "fixture", "--template=");
        await fixture.Git(token, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "baseline");
        await fixture.Text("short.txt", "one\ntwo\n", token);
        await fixture.Text("over-budget.txt", new string('x', 256 * 1024) + "\n", token);
        Assert.Equal(256L * 1024 + 1, new FileInfo(Path.Combine(fixture.Root, "over-budget.txt")).Length);

        var git = new GitWorkspaceService(new ProjectMachine(command: (cwd, executable, args, input, environment, ct) =>
        {
            Assert.Equal("git", executable);
            Assert.True(ProjectMachine.Local.SamePath(cwd, fixture.Root));
            return fixture.Run(cwd, args, input, environment, ct);
        }));
        var result = await git.ReadWorkspaceChangeSummaryAsync(fixture.Root, token);
        Assert.True(result.IsAvailable);
        Assert.True(result.HasChanges);
        Assert.True(result.CountsIncomplete);
        Assert.Equal((2, 2L, 0L), (result.FileCount!.Value, result.AddedLines, result.RemovedLines));
    }

    private sealed class LocalGitSummaryFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lc-git-change-summary-");
        public string Root { get; }

        public LocalGitSummaryFixture() => Root = _directory.CreateSubdirectory("checkout").FullName;
        public Task Text(string name, string text, CancellationToken token) =>
            File.WriteAllTextAsync(Path.Combine(Root, name), text, token);
        public Task Bytes(string name, byte[] bytes, CancellationToken token) =>
            File.WriteAllBytesAsync(Path.Combine(Root, name), bytes, token);

        public async Task<string> Git(CancellationToken token, params string[] args)
        {
            var (exit, output, error) = await Run(Root, args, null, null, token);
            Assert.True(exit == 0, error);
            return output.TrimEnd();
        }

        public async Task<(int ExitCode, string StdOut, string StdErr)> Run(string cwd, IReadOnlyList<string> args,
            string? input, IReadOnlyDictionary<string, string>? environment, CancellationToken token)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, RedirectStandardInput = input is not null,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in args) start.ArgumentList.Add(argument);
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            if (environment is not null)
                foreach (var (key, value) in environment)
                    start.Environment[key] = value;
            start.Environment["HOME"] = _directory.FullName;
            start.Environment["XDG_CONFIG_HOME"] = _directory.FullName;
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_directory.FullName, "no-global-git-config");
            start.Environment["GIT_CEILING_DIRECTORIES"] = _directory.FullName;
            start.Environment["GIT_ALLOW_PROTOCOL"] = "";
            start.Environment["GIT_NO_LAZY_FETCH"] = "1";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["LC_ALL"] = "C";

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Git fixture did not start.");
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(token);
                var stderr = process.StandardError.ReadToEndAsync(token);
                if (input is not null)
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), token);
                    process.StandardInput.Close();
                }
                await process.WaitForExitAsync(token);
                return (process.ExitCode, await stdout, await stderr);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
