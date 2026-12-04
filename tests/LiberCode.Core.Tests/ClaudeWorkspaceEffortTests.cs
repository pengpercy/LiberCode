using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeWorkspaceEffortTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-claude-cap-");
    private static readonly ModelDescriptor Model = new("claude-opus-5-5", "Opus", ProviderDriverKind.Claude,
        ["low", "medium", "high", "xhigh", "max", "ultrathink"], "medium", ClaudeMachineEffortCap: "max");
    private static readonly ProviderInstanceInfo Provider = new("claude", ProviderDriverKind.Claude,
        "Claude", "", true, true, [Model]);
    private static string? Label(ModelDescriptor model, string id) => model.EffortOptions?.Single(option => option.Id == id).Label;

    [Fact]
    public async Task ReadsOnlyActiveProjectAndUsesLowestAcrossWorkspaceAndMachineSources()
    {
        var a = Directory.CreateDirectory(Path.Combine(_root.FullName, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_root.FullName, "b")).FullName;
        await SettingsAsync(a, "settings.json", """
            {"maxEffortLevel":"low","modelSettings":{"Opus[1M]":{"maxEffortLevel":"max"}},
             "hooks":{"SessionStart": [{"hooks":[{"type":"command","command":"touch cap-hook-executed"}]}]}}
            """);
        await SettingsAsync(a, "settings.local.json", """
            {"maxEffortLevel":"medium","modelSettings":{"us.anthropic.claude-opus-5-5-20260101-v1:0":{"maxEffortLevel":"high"},
             "claude-opus-5.5":{"maxEffortLevel":"low"}}}
            """);
        await SettingsAsync(b, "settings.json", """{"maxEffortLevel":"low"}""");
        var first = await ReadAsync(a, a);
        var second = await ReadAsync(b, b);
        Assert.Equal("Max (capped to High)", Label(first, "max"));
        Assert.Equal("Ultrathink", Label(first, "ultrathink"));
        Assert.Equal("Max (capped to Low)", Label(second, "max"));
        Assert.Equal("max", second.ClaudeMachineEffortCap);
        Assert.Equal(Model.EffortLevels, first.EffortLevels);
        Assert.Equal(Model.DefaultEffort, first.DefaultEffort);
        Assert.False(File.Exists(Path.Combine(a, "cap-hook-executed")));
        var baselineCap = Model with { ClaudeMachineEffortCap = "medium" };
        await SettingsAsync(a, "settings.json", """{"maxEffortLevel":"max"}""");
        await SettingsAsync(a, "settings.local.json", """{"maxEffortLevel":"low"}""");
        var capped = await ReadAsync(a, a, baselineCap);
        Assert.Equal("Max (capped to Low)", Label(capped, "max"));
        Assert.Equal("medium", capped.ClaudeMachineEffortCap);
        File.Delete(Path.Combine(a, ".claude", "settings.local.json"));
        Assert.Equal(baselineCap, await ReadAsync(a, a, baselineCap));
    }

    [Fact]
    public async Task WorktreeUsesItsSharedFileAndTheRegisteredMainCheckoutLocalFile()
    {
        if (OperatingSystem.IsWindows()) return;
        var main = Directory.CreateDirectory(Path.Combine(_root.FullName, "main")).FullName;
        var linked = Path.Combine(_root.FullName, "linked");
        if ((await GitAsync(main, "init")).ExitCode != 0) return;
        Assert.Equal(0, (await GitAsync(main, "-c", "user.name=Fixture", "-c", "user.email=test@example.test",
            "commit", "--allow-empty", "-m", "fixture")).ExitCode);
        Assert.Equal(0, (await GitAsync(main, "worktree", "add", "-b", "linked", linked)).ExitCode);
        await SettingsAsync(main, "settings.json", """{"maxEffortLevel":"low"}""");
        await SettingsAsync(main, "settings.local.json", """{"maxEffortLevel":"medium"}""");
        await SettingsAsync(linked, "settings.json", """{"maxEffortLevel":"high"}""");
        await SettingsAsync(linked, "settings.local.json", """{"maxEffortLevel":"low"}""");
        var checkout = await ReadAsync(main, linked);
        Assert.Equal("Max (capped to Medium)", Label(checkout, "max"));
        var starting = await ReadAsync(main, main);
        Assert.Equal("Max (capped to Low)", Label(starting, "max"));
    }

    [Fact]
    public async Task RejectsLinksCustomSettingsAndUnverifiedCliWithoutReadingCapabilitiesFromThem()
    {
        var path = _root.FullName;
        if (!OperatingSystem.IsWindows())
        {
            var outside = Path.Combine(path, "unrelated.json");
            await File.WriteAllTextAsync(outside, """{"maxEffortLevel":"low"}""");
            Directory.CreateDirectory(Path.Combine(path, ".claude"));
            File.CreateSymbolicLink(Path.Combine(path, ".claude", "settings.json"), outside);
            Assert.Same(Model, await ReadAsync(path, path));
            File.Delete(Path.Combine(path, ".claude", "settings.json"));
        }
        await SettingsAsync(path, "settings.json", """{"maxEffortLevel":"low"}""");
        var custom = Provider with { Configuration = new(LaunchArguments: "--setting-sources=user") };
        Assert.Same(Model, await ProviderSetup.ReadClaudeWorkspaceEffortAsync(custom, Model,
            ProjectMachine.Local, path, path, CancellationToken.None));
        var older = Model with { ClaudeMachineEffortCap = null };
        Assert.Same(older, await ReadAsync(path, path, older));
    }

    [Fact]
    public async Task VerifiedSshPathUsesOnlyFixedFileReadAndDoesNotLeakToAnotherHost()
    {
        List<(string Directory, string Executable, IReadOnlyList<string> Arguments)> called = [];
        var remote = new ProjectMachine("owner@fixture", (directory, executable, arguments, _, _, _) =>
        {
            called.Add((directory, executable, arguments));
            if (executable == "git") return Task.FromResult((1, "", ""));
            if (arguments.Count >= 7 && arguments[5].EndsWith("/settings.json", StringComparison.Ordinal))
                return Task.FromResult((0, "f\0{\"maxEffortLevel\":\"low\"}", ""));
            return Task.FromResult((0, "", ""));
        });
        var matching = Provider with { Configuration = new(RemoteHost: "owner@fixture") };
        var result = await ProviderSetup.ReadClaudeWorkspaceEffortAsync(matching, Model, remote,
            "/repo", "/repo", CancellationToken.None);
        Assert.Equal("Max (capped to Low)", Label(result, "max"));
        Assert.All(called, entry => Assert.Contains(entry.Executable, new[] { "/bin/sh", "git" }));
        Assert.Contains(called, entry => entry.Directory == "/repo" &&
            entry.Arguments.Contains("/repo/.claude/settings.json"));
        called.Clear();
        Assert.Same(Model, await ProviderSetup.ReadClaudeWorkspaceEffortAsync(Provider, Model, remote,
            "/repo", "/repo", CancellationToken.None));
        Assert.Empty(called);
    }

    [Fact]
    public async Task CancelledReadCannotReturnOlderWorkspaceLabels()
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remote = new ProjectMachine("fixture", async (_, _, _, _, _, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return (0, "", "");
        });
        var provider = Provider with { Configuration = new(RemoteHost: "fixture") };
        var task = ProviderSetup.ReadClaudeWorkspaceEffortAsync(provider, Model, remote, "/old", "/old", cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateNoncooperativeReadStopsBeforeAdditionalWorkspaceWork(bool transportFails)
    {
        using var cancelled = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returnOldResult = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int commands = 0;
        var remote = new ProjectMachine("fixture", async (_, _, arguments, _, _, _) =>
        {
            Interlocked.Increment(ref commands);
            if (arguments.Count < 7 || arguments[5] != "/old/.claude/settings.json") return (0, "", "");
            started.TrySetResult();
            // Intentionally ignore the token: already-completed remote replies
            // and teardown failures can arrive after a picker scope is closed.
            await returnOldResult.Task;
            if (transportFails) throw new IOException("fixture late failure");
            return (0, "f\0{\"maxEffortLevel\":\"low\"}", "");
        });
        var old = Provider with { InstanceId = "old", Configuration = new(RemoteHost: "fixture") };
        var pending = ProviderSetup.ReadClaudeWorkspaceEffortAsync(old, Model, remote, "/old", "/old", cancelled.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var active = Assert.IsType<ModelDescriptor>(await ProviderSetup.ReadClaudeWorkspaceEffortAsync(
            Provider with { InstanceId = "new" }, Model, remote, "/new", "/new", CancellationToken.None));
        Assert.Same(Model, active);
        var commandsBeforeRelease = Volatile.Read(ref commands);
        cancelled.Cancel();
        returnOldResult.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(commandsBeforeRelease, Volatile.Read(ref commands));
    }

    private Task<ModelDescriptor> ReadAsync(string project, string working, ModelDescriptor? model = null) =>
        ProviderSetup.ReadClaudeWorkspaceEffortAsync(Provider, model ?? Model, ProjectMachine.Local, project, working, CancellationToken.None);

    private static Task SettingsAsync(string root, string name, string value) =>
        File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(root, ".claude")).FullName, name), value);

    private static Task<(int ExitCode, string StdOut, string StdErr)> GitAsync(string path, params string[] args) =>
        ProjectMachine.Local.RunAsync(path, "git", args, CancellationToken.None);

    public void Dispose() => _root.Delete(recursive: true);
}
