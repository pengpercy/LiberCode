using System.Diagnostics;
using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitIndexLockDiagnosticTests
{
    [Fact]
    public void RestoreWaitsForTheFixtureIndexLockWithoutDeletingIt()
    {
        var root = Directory.CreateTempSubdirectory("lc-git-index-lock-");
        try
        {
            var index = Path.Combine(root.FullName, ".git", "index");
            var held = index + ".lock";
            var file = Path.Combine(root.FullName, "README.md");
            var localConfig = Path.Combine(root.FullName, "empty-gitconfig");
            var hooks = root.CreateSubdirectory("no-test-hooks");
            File.WriteAllText(localConfig, "");
            var git = OperatingSystem.IsWindows() ? "git.exe" : "git";
            (int Code, string Output, string Error) Run(params string[] args)
            {
                var start = new ProcessStartInfo(git)
                {
                    WorkingDirectory = root.FullName,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                foreach (var env in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(env);
                start.Environment["HOME"] = root.FullName;
                start.Environment["LC_ALL"] = "C";
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = localConfig;
                start.Environment["GIT_TERMINAL_PROMPT"] = "0";
                start.Environment["GIT_ALLOW_PROTOCOL"] = "";
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start fixture Git.");
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(10000))
                {
                    process.Kill(entireProcessTree: true);
                    throw new TimeoutException("Timed out waiting for fixture Git.");
                }
                return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
            }
            Assert.Equal(0, Run("init", "-q").Code);
            Assert.Equal(0, Run("config", "core.autocrlf", "false").Code);
            File.WriteAllText(file, "before\n");
            Assert.Equal(0, Run("add", "--", "README.md").Code);
            Assert.Equal(0, Run("-c", "user.name=Test", "-c", "user.email=test@example.com",
                "-c", "commit.gpgsign=false", "-c", $"core.hooksPath={hooks.FullName}", "commit", "-qm", "initial").Code);
            var head = Run("rev-parse", "HEAD");
            Assert.Equal(0, head.Code);
            var indexBefore = File.ReadAllBytes(index);
            File.WriteAllText(file, "after\n");
            using (var writer = new StreamWriter(new FileStream(held, FileMode.CreateNew)))
                writer.Write("held by another process\n");

            string[] restore = ["restore", "--source=HEAD", "--worktree", "--staged", "--", "README.md"];
            var failed = Run(restore);
            Assert.Equal(128, failed.Code);
            var message = GitIndexLockDiagnostic.Describe(failed.Code, failed.Error, held);
            Assert.Equal("Git's index is locked. Wait for other Git operations to finish, then try again.", message);
            Assert.DoesNotContain("index.lock", message!);
            Assert.Equal("after\n", File.ReadAllText(file));
            Assert.Equal(indexBefore, File.ReadAllBytes(index));
            Assert.Equal("held by another process\n", File.ReadAllText(held));
            Assert.Equal(head.Output, Run("rev-parse", "HEAD").Output);

            File.Delete(held); // The fixture, never the product, owns this lock.
            var restored = Run(restore);
            Assert.Equal(0, restored.Code);
            Assert.Null(GitIndexLockDiagnostic.Describe(restored.Code, restored.Error, held));
            Assert.Equal("before\n", File.ReadAllText(file));
            Assert.Equal("before\n", Run("show", ":README.md").Output);
            Assert.Equal(head.Output, Run("rev-parse", "HEAD").Output);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void OnlyTheExactIndexCollisionIsDescribed()
    {
        var index = Path.Combine(Path.GetTempPath(), "lc-test", ".git", "index.lock");
        var wrong = Path.Combine(Path.GetTempPath(), "other-test", ".git", "index.lock");
        Assert.Null(GitIndexLockDiagnostic.Describe(128, $"fatal: Unable to create '{wrong}': File exists.", index));
        Assert.Null(GitIndexLockDiagnostic.Describe(128, $"fatal: Unable to create '{Path.ChangeExtension(index, "config.lock")}': File exists.", index));
        Assert.Null(GitIndexLockDiagnostic.Describe(128, $"fatal: Unable to create '{index}': Permission denied.", index));
        Assert.Null(GitIndexLockDiagnostic.Describe(1, $"fatal: Unable to create '{index}': File exists.", index));
        Assert.Null(GitIndexLockDiagnostic.Describe(128, $"wrapper output\nfatal: Unable to create '{index}': File exists.", index));
        Assert.Null(GitIndexLockDiagnostic.Describe(128, $"fatal: Unable to create '{index}': File exists.", "index.lock"));
        Assert.Equal(GitIndexLockDiagnostic.RetryHint,
            GitIndexLockDiagnostic.Describe(128, $"fatal: Unable to create '{index}': File exists.\r\n", index));
    }
}
