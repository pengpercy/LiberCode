using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexStartupOutcomeTests
{
    [Theory]
    [InlineData("hang-initialize", "初始化阶段响应超时")]
    [InlineData("exit-thread", "创建会话阶段退出（退出码 23）")]
    public async Task InternalStartupFailureReturnsDiagnosticWithoutRawStderr(string mode, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-codex-outcome-");
        try
        {
            var request = await BuildRequestAsync(root.FullName, mode);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var driver = new CodexCliDriver(mode == "hang-initialize"
                ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromSeconds(8));

            var events = await ReadEventsAsync(driver, request, deadline.Token);
            Assert.Equal("starting", Assert.Single(events, item => item.Kind == ProviderStreamEventKind.StartupPhase).Text);
            var observed = Assert.Single(events, item => item.Kind != ProviderStreamEventKind.StartupPhase);
            Assert.Equal(ProviderStreamEventKind.Error, observed.Kind);
            Assert.Contains(expected, observed.Text);
            Assert.DoesNotContain("PRIVATE-FIXTURE", observed.Text);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task CallerCancellationDuringInitializeIsNotReportedAsAnErrorEvent()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-codex-outcome-");
        try
        {
            var request = await BuildRequestAsync(root.FullName, "hang-initialize");
            using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var observed = ReadEventsAsync(new CodexCliDriver(), request, caller.Token);
            while (!File.Exists(Path.Combine(root.FullName, "started")) && !observed.IsCompleted)
                await Task.Delay(25, caller.Token);
            Assert.False(observed.IsCompleted);
            caller.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await observed; });
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<ProviderTurnRequest> BuildRequestAsync(string directory, string mode)
    {
        var binary = Path.Combine(directory, "codex-fixture");
        await File.WriteAllTextAsync(binary, """
            #!/bin/sh
            while IFS= read -r line; do
              case "$line" in
                *'"method":"initialize"'*)
                  printf 'started\n' > started
                  if [ "$FIXTURE_MODE" = exit-thread ]; then
                    printf '%s\n' '{"id":1,"result":{}}'
                  fi ;;
                *'"method":"thread/start"'*)
                  printf 'PRIVATE-FIXTURE: stderr should stay private\n' >&2
                  exit 23 ;;
              esac
            done
            """ + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var launch = new ProviderLaunch(binary, [], new Dictionary<string, string> { ["FIXTURE_MODE"] = mode });
        return new(directory, "fixture", new("codex-fixture", ProviderDriverKind.Codex, "fixture-model", ""),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch);
    }

    private static async Task<List<ProviderStreamEvent>> ReadEventsAsync(CodexCliDriver driver, ProviderTurnRequest request, CancellationToken ct)
    {
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in driver.ExecuteTurnAsync(request, ct))
            events.Add(item);
        return events;
    }
}
