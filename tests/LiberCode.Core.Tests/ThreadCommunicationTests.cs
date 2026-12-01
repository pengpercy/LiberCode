using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadCommunicationTests
{
    private readonly ModelSelection _model = new("codex", ProviderDriverKind.Codex, "test-model", "");

    [Fact]
    public async Task McpListsOtherConversationsAndReturnsTheTargetReplyByRunId()
    {
        var engine = new InMemoryOrchestrationEngine();
        var source = engine.CreateThread("p", "Project", "Source", _model);
        var target = engine.CreateThread("p", "Project", "Target", _model);
        var otherProject = engine.CreateThread("q", "Other", "Other thread", _model);
        var mailbox = new ThreadMailbox(engine);
        using var coordinator = new DelegationCoordinator(engine, (_, _) => throw new InvalidOperationException());
        var server = new OrchestratorMcpServer(engine, coordinator, () => [],
            new(source, "source-run", Path.GetTempPath()), new(
                _ => Task.FromResult(engine.ListThreads()),
                (request, _) =>
                {
                    var id = ThreadMailbox.RunIdFor(source.ThreadId, request.ClientRequestId);
                    var previous = mailbox.Get(id);
                    if (previous is not null) return Task.FromResult(previous);
                    var delivery = CreateDelivery(source, target, id, request.Message, 1) with { FreshContext = request.FreshContext };
                    mailbox.Accept(delivery);
                    return Task.FromResult(delivery);
                }, mailbox));

        using var tools = JsonDocument.Parse((await server.HandleJsonRpcLineAsync("""{"jsonrpc":"2.0","id":0,"method":"tools/list"}"""))!);
        Assert.Contains(tools.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray(),
            tool => tool.GetProperty("name").GetString() == "t3_thread_send");

        using var listed = await CallAsync(server, "t3_thread_list", new { });
        Assert.Equal(2, listed.RootElement.GetProperty("total").GetInt32());
        Assert.Contains(target.ThreadId, listed.RootElement.GetRawText());
        Assert.DoesNotContain(otherProject.ThreadId, listed.RootElement.GetRawText());
        using var all = await CallAsync(server, "t3_thread_list", new { allProjects = true });
        Assert.Equal(3, all.RootElement.GetProperty("total").GetInt32());

        var request = new { threadId = target.ThreadId, message = "Check the current status.", mode = "queue", clientRequestId = "status-1", freshContext = true };
        using var sent = await CallAsync(server, "t3_thread_send", request);
        var runId = sent.RootElement.GetProperty("runId").GetString()!;
        var messageId = sent.RootElement.GetProperty("messageId").GetString()!;
        Assert.Equal("queued", sent.RootElement.GetProperty("delivery").GetString());
        using var retry = await CallAsync(server, "t3_thread_send", request);
        Assert.Equal(runId, retry.RootElement.GetProperty("runId").GetString());
        Assert.True(Assert.Single(mailbox.Queued()).FreshContext);

        using var firstWait = await CallAsync(server, "t3_thread_wait", new { threadId = target.ThreadId, runId, timeoutMs = 1 });
        Assert.True(firstWait.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.Equal(ThreadStatus.Queued, mailbox.Get(runId)!.Status);

        mailbox.SetStatus(runId, ThreadStatus.Running);
        var completion = CallAsync(server, "t3_thread_wait", new { threadId = target.ThreadId, runId, timeoutMs = 5000 });
        engine.AppendTurn(target.ThreadId, request.message, "Checks passed.", _model,
            execution: new(_model, null, null, DeliveryRunId: runId, SenderThreadId: source.ThreadId, SenderTitle: source.Title));
        mailbox.SetStatus(runId, ThreadStatus.Completed);
        using var waited = await completion;
        Assert.False(waited.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.Equal("Checks passed.", waited.RootElement.GetProperty("reply").GetString());
        using var read = await CallAsync(server, "t3_thread_read", new { threadId = target.ThreadId, itemId = messageId });
        var item = Assert.Single(read.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(source.ThreadId, item.GetProperty("senderThreadId").GetString());
        Assert.Equal(request.message, item.GetProperty("text").GetString());
    }

    [Fact]
    public void QueuedDeliveriesSurviveRestartWhileInFlightWorkIsNeverReplayed()
    {
        var directory = Path.Combine(Path.GetTempPath(), "libercode-mailbox-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "test.db");
        try
        {
            string sourceId;
            using (var engine = new SqliteOrchestrationEngine(path))
            {
                var source = engine.CreateThread("p", "Project", "Source", _model);
                var target = engine.CreateThread("p", "Project", "Target", _model);
                sourceId = source.ThreadId;
                var mailbox = new ThreadMailbox(engine);
                mailbox.Accept(CreateDelivery(source, target, "delivery:queued", "Queued", 1));
                mailbox.Accept(CreateDelivery(source, target, "delivery:promoted", "Promoted", 2));
                mailbox.Promote("delivery:promoted");
                mailbox.Accept(CreateDelivery(source, target, "delivery:running", "Running", 3));
                mailbox.SetStatus("delivery:running", ThreadStatus.Running);
                mailbox.Accept(CreateDelivery(source, target, "delivery:committed", "Committed", 4));
                mailbox.SetStatus("delivery:committed", ThreadStatus.Running);
                engine.AppendTurn(target.ThreadId, "Committed", "Reply", _model,
                    execution: new(_model, null, null, DeliveryRunId: "delivery:committed", SenderThreadId: sourceId));
            }
            using (var engine = new SqliteOrchestrationEngine(path))
            {
                var mailbox = new ThreadMailbox(engine);
                Assert.Equal(new[] { "delivery:promoted", "delivery:queued" }, mailbox.Queued().Select(row => row.RunId));
                Assert.Equal(ThreadStatus.Interrupted, mailbox.Get("delivery:running")!.Status);
                Assert.Equal(ThreadStatus.Completed, mailbox.Get("delivery:committed")!.Status);
                Assert.Equal(sourceId, mailbox.Get("delivery:committed")!.SenderThreadId);
            }
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private ThreadDelivery CreateDelivery(ThreadRecord source, ThreadRecord target, string id, string text, long order) =>
        new(id, "message:" + id["delivery:".Length..], source.ThreadId, source.Title, target.ThreadId, text,
            _model, target.RuntimeMode, target.InteractionMode, false, "queued", ThreadStatus.Queued, order);

    private static async Task<JsonDocument> CallAsync(OrchestratorMcpServer server, string name, object args)
    {
        var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments = args } });
        using var response = JsonDocument.Parse((await server.HandleJsonRpcLineAsync(request))!);
        var result = response.RootElement.GetProperty("result");
        Assert.False(result.TryGetProperty("isError", out _), result.GetRawText());
        return JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }
}
