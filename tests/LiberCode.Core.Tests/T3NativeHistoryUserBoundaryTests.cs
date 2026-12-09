using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeHistoryUserBoundaryTests
{
    [Fact]
    public void ScansPastStoredWakeAndChildRowsWithoutCountingThemAsUserPrompts()
    {
        var selection = new ModelSelection("synthetic-agent", ProviderDriverKind.Codex, "test-model", "");
        ChatTurnRecord[] history =
        [
            Turn("user-older", "earlier"),
            Turn("wake", "wake payload") with { Execution = new(selection, null, null, IsAgentWake: true) },
            Turn("child-message", "child payload") with { Execution = new(selection, null, null, SenderThreadId: "synthetic-child") },
            Turn("user-newer", "latest")
        ];
        var latest = TimelineHistoryPaging.PageStart(history, history.Length, 1);
        var older = TimelineHistoryPaging.PageStart(history, latest, 1);

        Assert.Equal(3, latest);
        Assert.Equal(0, older);
        Assert.Equal(new[] { "user-older", "wake", "child-message" },
            history[older..latest].Select(turn => turn.TurnId));
    }

    private static ChatTurnRecord Turn(string id, string prompt) =>
        new(id, prompt, "", "synthetic-agent", "test-model", "", "00:00", [], []);
}
