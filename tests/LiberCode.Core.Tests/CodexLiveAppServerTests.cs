using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexLiveAppServerTests
{
    [Fact]
    public async Task AuthorizedNativeResumeReusesPidButReloadsOnlyItsNewBridge()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var first = await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-one"));
        var second = await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-two", resume: "native-fixture"));

        Assert.All(new[] { first, second }, events =>
        {
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.Equal("current reply", Assert.Single(events, item => item.Kind == ProviderStreamEventKind.TextDelta).Text);
        });
        var pid = int.Parse(Assert.Single(fixture.Pids()));
        Assert.Equal(["app-server"], fixture.Arguments());
        var startup = fixture.Frames().Where(frame => Method(frame) is "thread/start" or "thread/resume").ToArray();
        Assert.Equal(["thread/start", "thread/resume"], startup.Select(Method));
        Assert.Equal(["pipe-one"], BridgeArgs(startup[0]));
        Assert.Equal(["pipe-two"], BridgeArgs(startup[1]));
        Assert.Equal("native-fixture", startup[1].GetProperty("params").GetProperty("threadId").GetString());
        Assert.True(startup[1].GetProperty("params").GetProperty("excludeTurns").GetBoolean());
        Assert.Single(fixture.Frames(), frame => Method(frame) == "initialize");
        Assert.Equal(2, fixture.Frames().Count(frame => Method(frame) == "thread/unsubscribe"));

        driver.Dispose();
        await AssertReapedAsync(pid);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-three", resume: "native-fixture")));
    }

    [Theory]
    [InlineData("owner-b", "native-fixture", RuntimeMode.ApprovalRequired)]
    [InlineData("owner-a", "another-native", RuntimeMode.ApprovalRequired)]
    [InlineData("owner-a", "native-fixture", RuntimeMode.FullAccess)]
    public async Task DifferentOwnerNativeIdentityOrPolicyNeverRentsPreviousProcess(string owner, string nativeId, RuntimeMode policy)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-one")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        if (nativeId != "native-fixture")
            await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), nativeId);
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request(owner, "pipe-two", nativeId, policy)),
            item => item.Kind == ProviderStreamEventKind.Completed);

        Assert.Equal(2, fixture.Pids().Distinct().Count());
        await AssertReapedAsync(int.Parse(fixture.Pids()[0]));
        Assert.Equal(2, fixture.Frames().Count(frame => Method(frame) == "initialize"));
    }

    [Theory]
    [InlineData("0.155.0")]
    [InlineData("0.172.0-alpha.2")]
    public async Task UnverifiedVersionFallsBackBeforeAnyThreadOrPromptAndKeepsLegacyBridge(string version)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync(version);
        using var driver = new CodexCliDriver();

        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "legacy-pipe")),
            item => item.Kind == ProviderStreamEventKind.Completed);

        Assert.Equal(2, fixture.Pids().Length);
        Assert.Equal(["initialize", "initialize", "initialized", "thread/start", "turn/start"], fixture.Frames().Select(Method));
        Assert.Contains(fixture.Arguments(), arg => arg.Contains("mcp_servers.libercode.args=[\"legacy-pipe\"]", StringComparison.Ordinal));
        Assert.False(fixture.Frames().First(frame => Method(frame) == "thread/start").GetProperty("params").TryGetProperty("config", out _));
    }

    [Fact]
    public async Task UnloadFailureRetiresProcessWithoutRepeatingPrompt()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "reject-unload"), "fixture");
        using var driver = new CodexCliDriver();
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-one")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        var pid = int.Parse(Assert.Single(fixture.Pids()));
        await AssertReapedAsync(pid);
        File.Delete(Path.Combine(fixture.Root, "reject-unload"));

        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-two", resume: "native-fixture")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        Assert.Equal(2, fixture.Pids().Length);
        Assert.Equal(2, fixture.Frames().Count(frame => Method(frame) == "turn/start"));
    }

    [Fact]
    public async Task MismatchedNativeResumeNeverSendsAPrompt()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-one", "another-native")));

        Assert.Single(fixture.Pids());
        Assert.Equal(["initialize", "initialized", "thread/resume"], fixture.Frames().Select(Method));
    }

    private static string? Method(JsonElement frame) => frame.GetProperty("method").GetString();
    private static string[] BridgeArgs(JsonElement frame) =>
        frame.GetProperty("params").GetProperty("config").GetProperty("mcp_servers.libercode").GetProperty("args")
            .EnumerateArray().Select(item => item.GetString() ?? "").ToArray();

    private static async Task AssertReapedAsync(int pid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var process = Process.GetProcessById(pid);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (ArgumentException) { } // Already reaped.
    }

    private sealed class Fixture(DirectoryInfo directory, string executable) : IDisposable
    {
        public string Root => directory.FullName;
        public string[] Pids() => File.ReadAllLines(Path.Combine(Root, "pids"));
        public string[] Arguments() => File.ReadAllLines(Path.Combine(Root, "argv"));
        public JsonElement[] Frames() => File.ReadAllLines(Path.Combine(Root, "frames")).Select(line =>
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }).ToArray();

        public ProviderTurnRequest Request(string owner, string bridge, string? resume = null,
            RuntimeMode policy = RuntimeMode.ApprovalRequired) =>
            new(Root, "synthetic fixture", new("fixture-codex", ProviderDriverKind.Codex, "fixture-model", ""),
                policy, InteractionMode.Default,
                new ProviderLaunch(executable, [], new Dictionary<string, string> { ["CODEX_HOME"] = Root }),
                new ProviderConfiguration(BinaryPath: executable, HomePath: Root), ResumeSessionId: resume,
                Orchestrator: new("/fixture/libercode", [bridge]), ConversationOwnerId: owner, CodexThreadReuseScope: "fixture-scope");

        public async Task<List<ProviderStreamEvent>> RunAsync(CodexCliDriver driver, ProviderTurnRequest request)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var events = new List<ProviderStreamEvent>();
            await foreach (var item in driver.ExecuteTurnAsync(request, deadline.Token))
                events.Add(item);
            return events;
        }

        public static async Task<Fixture> CreateAsync(string version = "0.156.1")
        {
            var root = Directory.CreateTempSubdirectory("libercode-live-codex-");
            try
            {
                var executable = Path.Combine(root.FullName, "codex-free-fixture");
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "version"), version);
                await File.WriteAllTextAsync(executable, """
                    #!/bin/sh
                    printf '%s\n' "$$" >> "$CODEX_HOME/pids"
                    printf '%s\n' "$@" >> "$CODEX_HOME/argv"
                    version=$(cat "$CODEX_HOME/version")
                    turn=0
                    while IFS= read -r line; do
                      printf '%s\n' "$line" >> "$CODEX_HOME/frames"
                      id=${line#*\"id\":}; id=${id%%,*}
                      case "$line" in
                        *'"method":"initialize"'*)
                          printf '{"id":%s,"result":{"userAgent":"fixture/%s"}}\n' "$id" "$version" ;;
                        *'"method":"initialized"'*) ;;
                        *'"method":"thread/start"'*|*'"method":"thread/resume"'*)
                          native=native-fixture
                          if [ -f "$CODEX_HOME/native-id" ]; then native=$(cat "$CODEX_HOME/native-id"); fi
                          printf '{"id":%s,"result":{"thread":{"id":"%s"}}}\n' "$id" "$native" ;;
                        *'"method":"turn/start"'*)
                          turn=$((turn + 1))
                          printf '{"id":%s,"result":{"turn":{"id":"turn-%s"}}}\n' "$id" "$turn"
                          printf '{"method":"item/agentMessage/delta","params":{"threadId":"foreign-thread","turnId":"turn-%s","itemId":"foreign","delta":"must not leak"}}\n' "$turn"
                          printf '{"method":"item/agentMessage/delta","params":{"threadId":"%s","turnId":"turn-%s","itemId":"reply","delta":"current reply"}}\n' "$native" "$turn"
                          printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"completed"}}}\n' "$native" "$turn" ;;
                        *'"method":"thread/unsubscribe"'*)
                          if [ -f "$CODEX_HOME/reject-unload" ]; then
                            printf '{"id":%s,"result":{"status":"notSubscribed"}}\n' "$id"
                          elif [ "$turn" = 1 ]; then
                            printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
                            printf '{"method":"thread/closed","params":{"threadId":"%s"}}\n' "$native"
                          else
                            printf '{"method":"thread/closed","params":{"threadId":"%s"}}\n' "$native"
                            printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
                          fi ;;
                        *) exit 18 ;;
                      esac
                    done
                    """ + "\n");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return new(root, executable);
            }
            catch
            {
                root.Delete(recursive: true);
                throw;
            }
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
