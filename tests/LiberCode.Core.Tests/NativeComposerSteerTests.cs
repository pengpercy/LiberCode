using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativeComposerSteerTests
{
    private static readonly ComposerRunningTurn Running = new(
        new("local-codex", ProviderDriverKind.Codex, "fixture-model", "medium"),
        RuntimeMode.ApprovalRequired, InteractionMode.Default);
    private static readonly NativeSteerTurnIdentity Turn = new(Guid.NewGuid(), "active-thread", "active-turn");
    private static readonly NativeSteerAdmission Ready = new(Turn, Running, true, false, false, false);

    [Fact]
    public async Task CorrelatedReceiptStillBelongsToItsTurnWhenTerminalArrivesImmediatelyAfterIt()
    {
        var result = new TaskCompletionSource<NativeSteerReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        NativeSteerAdmission? admission = Ready;
        var lease = new NativeSteerLease(Turn, Running, true, (_, _) => new(result.Task),
            retainCorrelatedReceiptOnTerminal: true);
        var send = lease.TrySendAsync("same active turn", true, () => admission).AsTask();
        lease.Retire();
        admission = null;
        result.SetResult(new(Turn.NativeTurnId));
        Assert.Equal(NativeSteerOutcome.Acknowledged, await send);
        Assert.Equal(NativeSteerOutcome.Unavailable, await lease.TrySendAsync("no second write", true, () => Ready));
    }

    [Theory]
    [InlineData("""{"id":14,"result":{"turnId":"active-turn"}}""", NativeSteerOutcome.Acknowledged)]
    [InlineData("""{"id":14,"error":{"code":-32602,"message":"current turn not steerable"}}""", NativeSteerOutcome.Rejected)]
    [InlineData("""{"id":14,"result":{"turnId":"old-turn"}}""", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("""{"id":13,"result":{"turnId":"active-turn"}}""", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("""{"id":14,"method":"unexpected","result":{"turnId":"active-turn"}}""", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("""{"id":14,"result":{"turnId":"active-turn"},"error":null}""", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("""{"id":14,"result":null}""", NativeSteerOutcome.OutcomeUnknown)]
    public async Task CorrelatedFixtureSendsPlainTextToExpectedTurnOnce(string line, NativeSteerOutcome expected)
    {
        const string draft = "  quoted \"text\"\r\n中文  ";
        string? wire = null;
        int count = 0;
        var lease = new NativeSteerLease(Turn, Running, true, (request, _) =>
        {
            count++;
            wire = CodexNativeSteerFrame.Request(14, request);
            return ValueTask.FromResult(CodexNativeSteerFrame.ReadReply(14, line));
        });

        Assert.Equal(expected, await lease.TrySendAsync(draft, true, () => Ready));
        Assert.Equal(1, count);
        using var json = JsonDocument.Parse(wire!);
        Assert.Equal("turn/steer", json.RootElement.GetProperty("method").GetString());
        Assert.Equal(14, json.RootElement.GetProperty("id").GetInt32());
        var body = json.RootElement.GetProperty("params");
        Assert.Equal("active-thread", body.GetProperty("threadId").GetString());
        Assert.Equal("active-turn", body.GetProperty("expectedTurnId").GetString());
        Assert.Equal(3, body.EnumerateObject().Count());
        var input = Assert.Single(body.GetProperty("input").EnumerateArray());
        Assert.Equal("text", input.GetProperty("type").GetString());
        Assert.Equal(draft, input.GetProperty("text").GetString());
    }

    [Fact]
    public async Task AdmissionRequiresAdvertisedCurrentPlainTextRouteWithMatchingSettings()
    {
        var calls = 0;
        ValueTask<NativeSteerReceipt> Send(NativeSteerRequest _, CancellationToken __)
        {
            calls++;
            return ValueTask.FromResult(new NativeSteerReceipt("active-turn"));
        }
        var disabled = new NativeSteerLease(Turn, Running, false, Send);
        var enabled = new NativeSteerLease(Turn, Running, true, Send);
        Assert.Equal(NativeSteerOutcome.Unavailable, await disabled.TrySendAsync("draft", true, () => Ready));
        Assert.Equal(NativeSteerOutcome.Unavailable, await enabled.TrySendAsync("draft", false, () => Ready));
        Assert.Equal(NativeSteerOutcome.Unavailable, await enabled.TrySendAsync("   ", true, () => Ready));
        foreach (var blocked in new NativeSteerAdmission?[]
        {
            null,
            Ready with { Turn = Turn with { RunId = Guid.NewGuid() } },
            Ready with { Turn = Turn with { ThreadId = "other-thread" } },
            Ready with { Turn = Turn with { NativeTurnId = "other-turn" } },
            Ready with { IsLocal = false },
            Ready with { HasPendingApproval = true },
            Ready with { HasActiveChildren = true },
            Ready with { IsMultiModel = true },
            Ready with { RunningTurn = Running with { RuntimeMode = RuntimeMode.FullAccess } },
            Ready with { RunningTurn = Running with { InteractionMode = InteractionMode.Plan } },
            Ready with { RunningTurn = Running with { Selection = Running.Selection with { InstanceId = "other" } } }
        })
        {
            Assert.Equal(NativeSteerOutcome.Unavailable, await enabled.TrySendAsync("draft", true, () => blocked));
        }
        Assert.Equal(NativeSteerOutcome.CancelledBeforeDispatch,
            await enabled.TrySendAsync("draft", true, () => Ready, new CancellationToken(true)));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("retired")]
    [InlineData("cancel")]
    [InlineData("timeout")]
    [InlineData("disconnect")]
    public async Task InFlightFailureCannotAcknowledgeOrTriggerASecondSend(string failure)
    {
        int calls = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        NativeSteerAdmission? current = Ready;
        var lease = new NativeSteerLease(Turn, Running, true, async (_, ct) =>
        {
            calls++;
            await gate.Task;
            ct.ThrowIfCancellationRequested();
            if (failure == "timeout") throw new TimeoutException();
            if (failure == "disconnect") throw new IOException();
            return new NativeSteerReceipt("active-turn");
        });

        var pending = lease.TrySendAsync("draft", true, () => current, stop.Token).AsTask();
        Assert.Equal(NativeSteerOutcome.Unavailable, await lease.TrySendAsync("parallel draft", true, () => current));
        if (failure == "retired") current = Ready with { Turn = Turn with { RunId = Guid.NewGuid() } };
        if (failure == "cancel") stop.Cancel();
        gate.SetResult();

        Assert.Equal(NativeSteerOutcome.OutcomeUnknown, await pending);
        Assert.Equal(NativeSteerOutcome.Unavailable, await lease.TrySendAsync("same draft", true, () => Ready));
        Assert.Equal(1, calls);
    }
}
