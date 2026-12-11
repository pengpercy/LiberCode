using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PiNativeProcessExitTests
{
    [Theory]
    [InlineData("failed")]
    [InlineData("stdout-only")]
    [InlineData("settled")]
    public async Task ReportsOnlyAnObservedNonzeroExitBeforeAnOwnedPromptSettles(string mode)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-pi-exit-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "pi-fixture"), """
                #!/bin/sh
                IFS= read -r prompt || exit 11
                case "$prompt" in *'"type":"prompt"'*) ;; *) exit 12 ;; esac
                printf '%s\n' 'PRIVATE-STDERR-FIXTURE' >&2
                case "$FIXTURE_MODE" in
                  failed) exit 23 ;;
                  stdout-only)
                    exec 1>&-
                    IFS= read -r waiting
                    ;;
                  settled)
                    printf '%s\n' '{"type":"agent_end"}'
                    exit 23
                    ;;
                esac
                """);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var request = new ProviderTurnRequest(root.FullName, "Synthetic prompt.",
                new("fixture", ProviderDriverKind.Pi, "default", ""),
                RuntimeMode.FullAccess, InteractionMode.Default,
                new(executable, [], new Dictionary<string, string> { ["FIXTURE_MODE"] = mode }));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var output = new List<ProviderStreamEvent>();
                await foreach (var evt in ProviderSetup.ExecutePiTurnAsync(request, timeout.Token)) output.Add(evt);
                return output;
            });

            Assert.DoesNotContain(events, evt => evt.Text.Contains("PRIVATE-STDERR-FIXTURE", StringComparison.Ordinal));
            if (mode == "settled")
            {
                Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
                Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.Error);
                return;
            }
            var error = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Error);
            if (mode == "failed")
                Assert.True(error.Text.Contains("退出码 23", StringComparison.Ordinal),
                    "An observed nonzero Pi exit must not be reported as an unexplained disconnect.");
            else
            {
                Assert.Contains("断开", error.Text);
                Assert.DoesNotContain("退出码", error.Text);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
