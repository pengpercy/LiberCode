using System.Collections.Concurrent;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitRemoteTrackingFetchTests
{
    [Fact]
    public async Task ExplicitFetchRefreshesSharedTrackingRefsWithoutChangingAnyCheckout()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-fetch-tracking-");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var root = fixture.CreateSubdirectory("primary").FullName;
        var bare = fixture.CreateSubdirectory("bare").FullName;
        var updater = fixture.CreateSubdirectory("updater").FullName;
        var linked = Path.Combine(fixture.FullName, "linked");
        var commands = new ConcurrentQueue<string[]>();
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null", ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_OPTIONAL_LOCKS"] = "0"
        };
        try
        {
            await Git(bare, "init", "--bare", "-qb", "main");
            await Git(root, "init", "-qb", "main");
            await File.WriteAllTextAsync(Path.Combine(root, "readme.txt"), "initial\n", stop.Token);
            await Git(root, "add", "--", "readme.txt");
            await Commit(root, "initial");
            await Git(root, "remote", "add", "origin", await Git(bare, "rev-parse", "--absolute-git-dir"));
            await Git(root, "push", "-qu", "origin", "main");
            await Git(root, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            await Git(root, "worktree", "add", "-qb", "feature", linked);
            await Git(updater, "clone", "-q", "--", bare, ".");
            await File.WriteAllTextAsync(Path.Combine(updater, "remote.txt"), "remote only\n", stop.Token);
            await Git(updater, "add", "--", "remote.txt");
            await Commit(updater, "update");
            await Git(updater, "push", "-q", "origin", "main", "main:review-target");

            var machine = new ProjectMachine(command: async (cwd, exe, args, input, scopedEnv, ct) =>
            {
                commands.Enqueue(args.ToArray());
                Assert.Equal("git", exe);
                if (args.Contains("fetch"))
                    Assert.True(scopedEnv?.TryGetValue("GIT_ALLOW_PROTOCOL", out var allowed) == true && allowed == "file");
                return await ProjectMachine.Local.RunAsync(cwd, exe, args, ct, input,
                    (scopedEnv ?? env).Concat(env).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.First().Value));
            });
            var service = new GitWorkspaceService(machine);
            var primaryHead = await Git(root, "rev-parse", "HEAD");
            var linkedHead = await Git(linked, "rev-parse", "HEAD");
            var primaryIndex = Path.Combine(root, ".git", "index");
            var linkedIndex = await Git(linked, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var originalPrimary = await File.ReadAllBytesAsync(primaryIndex, stop.Token);
            var originalLinked = await File.ReadAllBytesAsync(linkedIndex, stop.Token);
            var untouched = Path.Combine(root, ".git", "FETCH_HEAD");
            await File.WriteAllTextAsync(untouched, "fixture marker\n", stop.Token);
            var before = await Observe(linked);
            Assert.Equal(before, await Observe(linked));
            Assert.Equal(0, (await service.GetTrackingBranchStatusAsync(root, "main", stop.Token))?.Behind);
            Assert.DoesNotContain(await service.ListDiffBaseReferencesAsync(linked, stop.Token), refInfo => refInfo.Label == "origin/review-target");
            Assert.DoesNotContain(commands, args => args.Contains("fetch"));

            Assert.Equal("Updated", await Refresh());
            Assert.Equal(1, (await service.GetTrackingBranchStatusAsync(root, "main", stop.Token))?.Behind);
            Assert.Contains(await service.ListDiffBaseReferencesAsync(linked, stop.Token), refInfo => refInfo.Label == "origin/review-target");
            var after = await Observe(linked);
            Assert.NotEqual(Member(before, "InputStamp"), Member(after, "InputStamp"));
            Assert.NotEqual(Member(before, "RefsGeneration"), Member(after, "RefsGeneration"));
            Assert.Equal(after, await Observe(linked));
            var fetch = Assert.Single(commands, args => args.Contains("fetch"));
            Assert.Contains("--no-write-fetch-head", fetch);
            Assert.Contains("--refmap=", fetch);
            Assert.Contains("+refs/heads/*:refs/remotes/origin/*", fetch);
            Assert.DoesNotContain(commands, args => args.Contains("pull") || args.Contains("merge"));
            Assert.Equal(primaryHead, await Git(root, "rev-parse", "HEAD"));
            Assert.Equal(linkedHead, await Git(linked, "rev-parse", "HEAD"));
            Assert.Equal(originalPrimary, await File.ReadAllBytesAsync(primaryIndex, stop.Token));
            Assert.Equal(originalLinked, await File.ReadAllBytesAsync(linkedIndex, stop.Token));
            Assert.Equal("fixture marker\n", await File.ReadAllTextAsync(untouched, stop.Token));
            Assert.False(File.Exists(Path.Combine(root, "remote.txt")));
            Assert.False(File.Exists(Path.Combine(linked, "remote.txt")));
            Assert.Equal("refs/remotes/origin/main", await Git(root, "symbolic-ref", "refs/remotes/origin/HEAD"));

            await Git(root, "config", "remote.origin.fetch", "+refs/heads/*:refs/heads/*");
            Assert.Equal("UnsupportedTarget", await Refresh());
            Assert.Single(commands, args => args.Contains("fetch"));

            async Task<object> Observe(string cwd) => await Call("ReadRemoteTrackingObservationAsync", [cwd, "origin", stop.Token]);
            async Task<string> Refresh() => Member(await Call("RefreshRemoteTrackingAsync", [root, (Func<bool>)(() => true), stop.Token]), "Status");
            async Task<object> Call(string action, object[] args)
            {
                var method = typeof(GitWorkspaceService).GetMethod(action);
                Assert.NotNull(method);
                var work = Assert.IsAssignableFrom<Task>(method.Invoke(service, args));
                await work;
                return work.GetType().GetProperty("Result")?.GetValue(work) ?? throw new InvalidOperationException("An expected tracking snapshot was unavailable.");
            }
        }
        finally { fixture.Delete(recursive: true); }

        static string Member(object value, string property) =>
            value.GetType().GetProperty(property)?.GetValue(value)?.ToString() ?? throw new InvalidOperationException("Missing receipt field.");
        Task<string> Commit(string cwd, string subject) => Git(cwd, "-c", "user.name=Fixture", "-c",
            "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", subject);
        async Task<string> Git(string cwd, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(cwd, "git", args, stop.Token, environment: env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }
}
