using System.Collections.Concurrent;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitTrackedWorkspaceDiffTests
{
    [Fact]
    public async Task MetadataPreservesRawRenameSourceUnicodeAndBinaryWithoutPatch()
    {
        var repo = Directory.CreateTempSubdirectory("libercode-tracked-raw-diff-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        const string oldName = "源 old name.txt";
        const string newName = "新 new name.txt";
        const string binary = "data.bin";
        try
        {
            await Git("init", "-qb", "local");
            await File.WriteAllTextAsync(Path.Combine(repo.FullName, oldName), "content\n", timeout.Token);
            await File.WriteAllBytesAsync(Path.Combine(repo.FullName, binary), [0, 1, 2], timeout.Token);
            await Git("add", "--", oldName, binary);
            await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "-qm", "base");
            await Git("mv", "--", oldName, newName);
            await File.WriteAllBytesAsync(Path.Combine(repo.FullName, binary), [0, 2, 3], timeout.Token);
            var service = new GitWorkspaceService();
            var entry = typeof(GitWorkspaceService).GetMethod("GetTrackedWorkingTreeDiffAsync",
                [typeof(string), typeof(string), typeof(bool), typeof(CancellationToken)]);
            Assert.NotNull(entry);
            var view = await (Task<GitWorkspaceFileDiffSnapshot>)entry.Invoke(service,
                [repo.FullName, null, true, timeout.Token])!;
            Assert.True(view.IsAvailable);
            var renamed = Assert.Single(view.Entries, row => row.Status == "R");
            Assert.Equal((newName, oldName, 0, 0), (renamed.RelativePath, renamed.PreviousPath, renamed.AddedLines, renamed.RemovedLines));
            var changed = Assert.Single(view.Entries, row => row.RelativePath == binary);
            Assert.True(changed.IsBinary);
            Assert.All(view.Entries, row => Assert.Empty(row.Lines));
        }
        finally { repo.Delete(recursive: true); }

        async Task Git(params string[] args)
        {
            var call = await ProjectMachine.Local.RunAsync(repo.FullName, "git", args, timeout.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_CONFIG_NOSYSTEM"] = "1" });
            Assert.True(call.ExitCode == 0, call.StdErr);
        }
    }

    [Fact]
    public async Task TrackedPatchAndDeferredMetadataReturnWhileActualUntrackedScanWaits()
    {
        var repo = Directory.CreateTempSubdirectory("libercode-tracked-workspace-diff-");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var argv = new ConcurrentQueue<string[]>();
        var readme = Path.Combine(repo.FullName, "README.md");
        var index = Path.Combine(repo.FullName, ".git", "index");
        Task<GitWorkspaceFileDiffSnapshot>? full = null;
        try
        {
            await Git("init", "-qb", "local");
            await File.WriteAllTextAsync(readme, "base\n", stop.Token);
            await Git("add", "--", "README.md");
            await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "-qm", "base");
            await File.WriteAllTextAsync(readme, "changed\n", stop.Token);
            await File.WriteAllTextAsync(Path.Combine(repo.FullName, "new.txt"), "untracked\n", stop.Token);
            var before = await File.ReadAllBytesAsync(index, stop.Token);
            var head = await Git("rev-parse", "HEAD");
            var service = new GitWorkspaceService(new ProjectMachine(command: async (cwd, exe, args, input, env, ct) =>
            {
                argv.Enqueue(args.ToArray());
                if (args.SequenceEqual(["ls-files", "--others", "--exclude-standard", "-z"]))
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(ct);
                }
                return await ProjectMachine.Local.RunAsync(cwd, exe, args, ct, input, env);
            }));
            full = service.GetWorkspaceFileDiffSnapshotAsync(repo.FullName, stop.Token);
            await entered.Task.WaitAsync(stop.Token);
            try
            {
                var patch = await ReadTracked(service, null, false);
                var file = Assert.Single(patch.Entries);
                Assert.True(Bool(patch, "IsIncomplete"));
                Assert.False(Bool(patch, "PatchesDeferred"));
                Assert.Equal("README.md", file.RelativePath);
                Assert.Contains(file.Lines, line => line is { Marker: "+", Content: "changed" });
                Assert.False(full.IsCompleted);
                var count = argv.Count;
                var metadata = await ReadTracked(service, null, true);
                var record = Assert.Single(metadata.Entries);
                Assert.True(Bool(metadata, "IsIncomplete"));
                Assert.True(Bool(metadata, "PatchesDeferred"));
                Assert.Equal((file.Status, file.RelativePath, file.PreviousPath, file.AddedLines, file.RemovedLines,
                    file.IsBinary, file.IsNowExecutable), (record.Status, record.RelativePath, record.PreviousPath,
                    record.AddedLines, record.RemovedLines, record.IsBinary, record.IsNowExecutable));
                Assert.Empty(record.Lines);
                var commands = argv.Skip(count).ToArray();
                Assert.Contains(commands, cmd => cmd.Contains("--numstat") && cmd.Contains("--raw") && cmd.Contains("-z"));
                Assert.DoesNotContain(commands, cmd => cmd.Contains("--src-prefix=a/"));
                Assert.Single(argv, args => args.Contains("--others"));
            }
            finally { release.TrySetResult(); }
            var complete = await full.WaitAsync(stop.Token);
            Assert.False(Bool(complete, "IsIncomplete"));
            Assert.Contains(complete.Entries, row => row.RelativePath == "new.txt" &&
                row.Lines.Any(line => line is { Marker: "+", Content: "untracked" }));
            await File.WriteAllTextAsync(readme, "edited again\n", stop.Token);
            var refreshed = await ReadTracked(service, "missing-base", false);
            Assert.Contains(Assert.Single(refreshed.Entries).Lines, line => line is { Marker: "+", Content: "edited again" });
            Assert.Single(argv, args => args.Contains("--others"));
            Assert.False((await service.GetWorkspaceFileDiffSnapshotAsync(repo.FullName, "refs/heads/missing-base", stop.Token)).IsAvailable);
            Assert.Equal(head, await Git("rev-parse", "HEAD"));
            Assert.Equal(before, await File.ReadAllBytesAsync(index, stop.Token));
        }
        finally
        {
            release.TrySetResult();
            if (full is not null)
                try { await full; } catch (OperationCanceledException) { }
            repo.Delete(recursive: true);
        }

        Task<GitWorkspaceFileDiffSnapshot> ReadTracked(GitWorkspaceService service, string? hint, bool metadata)
        {
            var entry = typeof(GitWorkspaceService).GetMethod("GetTrackedWorkingTreeDiffAsync",
                [typeof(string), typeof(string), typeof(bool), typeof(CancellationToken)]);
            Assert.NotNull(entry);
            return (Task<GitWorkspaceFileDiffSnapshot>)entry.Invoke(service, [repo.FullName, hint, metadata, stop.Token])!;
        }
        static bool Bool(GitWorkspaceFileDiffSnapshot snapshot, string property) =>
            Assert.IsType<bool>(snapshot.GetType().GetProperty(property)?.GetValue(snapshot));
        async Task<string> Git(params string[] args)
        {
            var call = await ProjectMachine.Local.RunAsync(repo.FullName, "git", args, stop.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_CONFIG_NOSYSTEM"] = "1" });
            Assert.True(call.ExitCode == 0, call.StdErr);
            return call.StdOut.TrimEnd('\r', '\n');
        }
    }
}
