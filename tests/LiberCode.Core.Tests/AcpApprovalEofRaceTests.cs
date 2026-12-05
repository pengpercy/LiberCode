using System.Text.Json;
using System.Threading.Channels;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpApprovalEofRaceTests : IDisposable
{
    private const string Terminal = """{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}""";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-acp-approval-eof-");

    [Fact]
    public async Task PeerCanConsumeReplyAndQueueTerminalBeforeHostFlushIsCancelled()
    {
        var frames = Channel.CreateUnbounded<string>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var output = new ProviderLineReader(NextFrame, limit.Token);
        var sends = 0;

        var sent = await AcpClientDriver.SendApprovalReplyOnceAsync(async transportToken =>
        {
            // Peer has consumed the reply, accepted it, written the prompt
            // result and immediately closed stdout. Keep the host flush
            // pending until that actual reader observes the EOF.
            Assert.Equal(1, Interlocked.Increment(ref sends));
            Assert.True(frames.Writer.TryWrite(Terminal));
            frames.Writer.Complete();
            await Task.Delay(Timeout.InfiniteTimeSpan, transportToken);
        }, output.Disconnected, () => false, limit.Token);

        Assert.False(sent);
        var buffered = await output.ReadAsync(limit.Token);
        Assert.NotNull(buffered);
        Assert.True(AcpClientDriver.IsSuccessfulPromptTerminalAfterUncertainApproval(ProviderWire.Parse(buffered)));
        Assert.Null(await output.ReadAsync(limit.Token));
        Assert.Equal(1, sends);

        async ValueTask<string?> NextFrame(CancellationToken token)
        {
            while (await frames.Reader.WaitToReadAsync(token))
                if (frames.Reader.TryRead(out var next)) return next;
            return null;
        }
    }

    [Fact]
    public async Task ExplicitUserStopAndUnrelatedWriteFailuresAreNotSwallowed()
    {
        using var user = new CancellationTokenSource();
        using var disconnected = CancellationTokenSource.CreateLinkedTokenSource(user.Token);
        using var notDisconnected = new CancellationTokenSource();

        await Assert.ThrowsAsync<IOException>(() => AcpClientDriver.SendApprovalReplyOnceAsync(
            _ => throw new IOException("still connected"), notDisconnected.Token, () => false, CancellationToken.None));
        Assert.False(await AcpClientDriver.SendApprovalReplyOnceAsync(
            _ => throw new IOException("pipe closed after prompt result"), notDisconnected.Token, () => true, CancellationToken.None));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AcpClientDriver.SendApprovalReplyOnceAsync(token =>
        {
            user.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, disconnected.Token, () => true, user.Token));
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":4,"result":{"stopReason":"end_turn"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":"3","result":{"stopReason":"end_turn"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"session/update","result":{"stopReason":"end_turn"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":3,"result":{"stopReason":"cancelled"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":3,"error":{"code":-32603},"result":{"stopReason":"end_turn"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":3,"result":{}}""")]
    [InlineData("""{"id":3,"result":{"stopReason":"end_turn"}}""")]
    public void OnlyTheBufferedSuccessfulPromptResultIsRecoveryEvidence(string frame) =>
        Assert.False(AcpClientDriver.IsSuccessfulPromptTerminalAfterUncertainApproval(ProviderWire.Parse(frame)));

    [Theory]
    [InlineData("success", true)]
    [InlineData("other-id", false)]
    [InlineData("eof", false)]
    public async Task RealPipeDenyReplyKeepsExactIdAndOnlyCompletesOnThePromptResult(string outcome, bool successful)
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = Path.Combine(_root.FullName, "acp");
        await ExecutableFixture.WriteAsync(executable, """
            #!/bin/sh
            IFS= read -r line || exit 2
            printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
            IFS= read -r line || exit 3
            printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"owned"}}'
            IFS= read -r line || exit 4
            printf '%s\n' '{"jsonrpc":"2.0","id":"deny-id","method":"session/request_permission","params":{"sessionId":"owned","toolCall":{"title":"Fixture"},"options":[{"kind":"allow_once","optionId":"once-id"},{"kind":"reject_once","optionId":"reject-id"}]}}'
            IFS= read -r line || exit 5
            printf '%s\n' "$line" > actual-reply
            case "$1" in
                success) printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}' ;;
                other-id) printf '%s\n' '{"jsonrpc":"2.0","id":9,"result":{"stopReason":"end_turn"}}' ;;
            esac
            exec 1>&-
            exit 0
            """ + "\n");

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var launch = new ProviderLaunch(executable, [outcome], new Dictionary<string, string>());
        var request = new ProviderTurnRequest(_root.FullName, "continue",
            new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.Auto,
            InteractionMode.Default, launch);
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, limit.Token))
        {
            events.Add(item);
            if (item.Kind == ProviderStreamEventKind.ApprovalRequired)
                Assert.True(item.Approval!.TryDecide(ProviderApprovalDecision.Deny));
        }

        var reply = Assert.Single(await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "actual-reply"), limit.Token));
        using var document = JsonDocument.Parse(reply);
        Assert.Equal("deny-id", document.RootElement.GetProperty("id").GetString());
        Assert.Equal("reject-id", document.RootElement.GetProperty("result").GetProperty("outcome")
            .GetProperty("optionId").GetString());
        Assert.Single(events, item => item.Kind == ProviderStreamEventKind.ApprovalRequired);
        Assert.Single(events, item => item.Kind == ProviderStreamEventKind.ApprovalResolved);
        Assert.Single(events, item => item.Kind == (successful ? ProviderStreamEventKind.Completed : ProviderStreamEventKind.Error));
        Assert.DoesNotContain(events, item => item.Kind == (successful ? ProviderStreamEventKind.Error : ProviderStreamEventKind.Completed));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
