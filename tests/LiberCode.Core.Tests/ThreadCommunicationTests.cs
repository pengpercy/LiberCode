using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadCommunicationTests
{
    private readonly ModelSelection _model = new("codex", ProviderDriverKind.Codex, "test-model", "");

    [Fact]
    public async Task McpThreadListAcceptsPreparingAndStartingAsLiveStatusFilters()
    {
        var engine = new InMemoryOrchestrationEngine();
        var source = engine.CreateThread("project:a", "A", "Caller", _model);
        var queued = engine.CreateThread("project:a", "A", "Provider is preparing", _model) with
        {
            Status = ThreadStatus.Preparing
        };
        var running = engine.CreateThread("project:a", "A", "Provider already running", _model) with
        {
            Status = ThreadStatus.Running
        };
        using var coordinator = new DelegationCoordinator(engine, (_, _) =>
            throw new InvalidOperationException("Read-only fixture cannot start a provider."));
        var communication = new ThreadCommunicationTools(_ => Task.FromResult<IReadOnlyList<ThreadRecord>>([source, queued, running]),
            (_, _) => throw new InvalidOperationException("Read-only fixture cannot send."), new ThreadMailbox(engine));
        var server = new OrchestratorMcpServer(engine, coordinator, () => [], new(source, "fixture", Path.GetTempPath()), communication);
        foreach (var status in new[] { "preparing", "starting" })
        {
            using var page = await CallAsync(server, "t3_thread_list", new { statuses = new[] { status } });
            var rows = page.RootElement.GetProperty("threads").EnumerateArray().ToArray();
            Assert.True(rows.Length == 1, "The advertised preparing filter finds the native thread still starting.");
            var row = Assert.Single(rows);
            Assert.Equal(queued.ThreadId, row.GetProperty("threadId").GetString());
            Assert.Equal("starting", row.GetProperty("status").GetString());
        }
    }

    [Theory]
    [InlineData("""{"snoozed":"true"}""", "snoozed")]
    [InlineData("""{"statuses":[7]}""", "statuses")]
    [InlineData("""{"maxResponseBytes":"4096"}""", "maxResponseBytes")]
    public async Task McpThreadListRejectsWrongFilterTypesBeforeLoadingTheCatalog(string fields, string invalidField)
    {
        var engine = new InMemoryOrchestrationEngine();
        var source = engine.CreateThread("project:a", "A", "Caller", _model);
        var untouched = engine.CreateThread("project:a", "A", "Unfiltered row marker", _model);
        int reads = 0;
        using var coordinator = new DelegationCoordinator(engine, (_, _) =>
            throw new InvalidOperationException("Read-only fixture must not start a provider."));
        var communication = new ThreadCommunicationTools(_ =>
        {
            reads++;
            return Task.FromResult<IReadOnlyList<ThreadRecord>>([source, untouched]);
        }, (_, _) => throw new InvalidOperationException("Read-only fixture must not send."), new ThreadMailbox(engine));
        var server = new OrchestratorMcpServer(engine, coordinator, () => [], new(source, "fixture", Path.GetTempPath()), communication);
        var rpc = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"t3_thread_list","arguments":""" + fields + "}}";
        var reply = (await server.HandleJsonRpcLineAsync(rpc))!;
        using var envelope = JsonDocument.Parse(reply);
        var result = envelope.RootElement.GetProperty("result");
        Assert.True(result.TryGetProperty("isError", out var invalid) && invalid.GetBoolean(),
            "A mistyped thread filter returns an error instead of broadening the list.");
        Assert.Contains(invalidField, result.GetProperty("content")[0].GetProperty("text").GetString()!);
        Assert.DoesNotContain("Unfiltered row marker", reply, StringComparison.Ordinal);
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData(8_192, true)]
    [InlineData(4_096, false)]
    public async Task McpThreadListPagesRespectTheWireBudgetWithoutSkippingRows(int budget, bool fullTitleAllowance)
    {
        var engine = new InMemoryOrchestrationEngine();
        var source = engine.CreateThread("project:a", "A", "Caller", _model);
        var longLabel = new string('界', 1_023) + "😀" + new string('语', 800);
        var rows = Enumerable.Range(1, 4).Select(i =>
            engine.CreateThread("project:a", "A", "Thread " + i, _model) with { Title = longLabel }).ToArray();
        var other = engine.CreateThread("project:b", "B", "Excluded", _model);
        using var coordinator = new DelegationCoordinator(engine, (_, _) =>
            throw new InvalidOperationException("Read-only fixture must not start a provider."));
        var communication = new ThreadCommunicationTools(_ => Task.FromResult<IReadOnlyList<ThreadRecord>>([.. rows, other]),
            (_, _) => throw new InvalidOperationException("Read-only fixture must not send."), new ThreadMailbox(engine));
        var server = new OrchestratorMcpServer(engine, coordinator, () => [], new(source, "fixture", Path.GetTempPath()), communication);

        var cursor = 0;
        var read = new List<string>();
        do
        {
            using var page = await CallAsync(server, "t3_thread_list", new { limit = 4, cursor, maxResponseBytes = budget });
            Assert.True(Encoding.UTF8.GetByteCount(page.RootElement.GetRawText()) <= budget,
                "A native thread list page stays within its requested JSON byte budget.");
            Assert.Equal(4, page.RootElement.GetProperty("total").GetInt32());
            var row = Assert.Single(page.RootElement.GetProperty("threads").EnumerateArray());
            var title = row.GetProperty("title").GetString()!;
            Assert.EndsWith("…", title, StringComparison.Ordinal);
            Assert.DoesNotContain("�", title, StringComparison.Ordinal);
            if (fullTitleAllowance) Assert.Equal(new string('界', 1_023) + "…", title);
            else
            {
                Assert.InRange(title.Length, 2, 1_023);
                Assert.StartsWith(title[..^1], longLabel, StringComparison.Ordinal);
            }
            read.Add(row.GetProperty("threadId").GetString()!);
            var next = page.RootElement.GetProperty("nextCursor");
            if (read.Count == rows.Length)
            {
                Assert.Equal(JsonValueKind.Null, next.ValueKind);
                break;
            }
            Assert.Equal(read.Count, next.GetInt32());
            cursor = next.GetInt32();
        } while (read.Count < rows.Length);
        Assert.Equal(rows.Select(row => row.ThreadId), read);
    }

    [Fact]
    public async Task McpThreadListIncludesParentsWaitingForOwnedChildResults()
    {
        var engine = new InMemoryOrchestrationEngine();
        var source = engine.CreateThread("project:a", "A", "Source", _model);
        var waiting = engine.CreateThread("project:a", "A", "Wait for a result", _model) with { Status = ThreadStatus.Completed };
        var background = engine.CreateThread("project:a", "A", "Unawaited", _model) with { Status = ThreadStatus.Completed };
        var otherProject = engine.CreateThread("project:b", "B", "Other", _model) with { Status = ThreadStatus.Completed };
        var hold = new TaskCompletionSource<DelegationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var coordinator = new DelegationCoordinator(engine, (_, token) => hold.Task.WaitAsync(token));
        var owned = Start(waiting, wake: true);
        _ = Start(background, wake: false);
        _ = Start(otherProject, wake: true);
        var communication = new ThreadCommunicationTools(_ => Task.FromResult<IReadOnlyList<ThreadRecord>>(
            [source, waiting, background, otherProject]),
            (_, _) => throw new InvalidOperationException("The fixture cannot send a message."), new ThreadMailbox(engine));
        var server = new OrchestratorMcpServer(engine, coordinator, () => [], new(source, "fixture-read", Path.GetTempPath()), communication);
        try
        {
            string[] liveStates = ["preparing", "queued", "starting", "running", "waiting"];
            using var page = await CallAsync(server, "t3_thread_list", new { projectId = "project:a", statuses = liveStates });
            var results = page.RootElement.GetProperty("threads").EnumerateArray().ToArray();
            Assert.True(results.Length == 1, "The live filter includes a completed parent waiting for its owned child result.");
            var row = Assert.Single(results);
            Assert.Equal(waiting.ThreadId, row.GetProperty("threadId").GetString());
            Assert.Equal("waiting", row.GetProperty("status").GetString());
            Assert.Equal("completed", row.GetProperty("threadStatus").GetString());

            hold.TrySetResult(new DelegationResult(DelegatedTaskState.Completed, "fixture finished"));
            var (settled, timedOut) = await coordinator.WaitAsync(owned.TaskId, TimeSpan.FromSeconds(6), CancellationToken.None);
            Assert.False(timedOut);
            Assert.False(settled.IsActive);
            using var after = await CallAsync(server, "t3_thread_list", new { projectId = "project:a", statuses = liveStates });
            Assert.Empty(after.RootElement.GetProperty("threads").EnumerateArray());
        }
        finally { hold.TrySetResult(new DelegationResult(DelegatedTaskState.Completed, null)); }

        DelegatedTaskRecord Start(ThreadRecord parent, bool wake) => coordinator.Start(new(parent, "fixture-run",
            Path.GetTempPath(), _model, "deterministic in-memory completion", "Fixture task", DelegationIsolation.Shared,
            parent.RuntimeMode, parent.InteractionMode, WakeParent: wake));
    }

    [Fact]
    public async Task McpThreadListIncludesTheStatusIdOfAnOwnedActiveChildOnly()
    {
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("project:a", "A", "Owner", _model);
        var other = engine.CreateThread("project:a", "A", "Other owner", _model);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = new TaskCompletionSource<DelegationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var coordinator = new DelegationCoordinator(engine, (_, token) =>
        {
            if (Interlocked.Increment(ref calls) == 2) running.TrySetResult();
            return hold.Task.WaitAsync(token);
        });
        try
        {
            var own = Start(owner);
            var foreign = Start(other);
            await running.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var communication = new ThreadCommunicationTools(_ => Task.FromResult<IReadOnlyList<ThreadRecord>>(
                [owner, other, engine.GetThread(own.ChildThreadId!)!, engine.GetThread(foreign.ChildThreadId!)!]),
                (_, _) => throw new InvalidOperationException("The fixture does not send anything."), new ThreadMailbox(engine));
            var server = new OrchestratorMcpServer(engine, coordinator, () => [],
                new(owner, "fixture-read", Path.GetTempPath()), communication);
            using var page = await CallAsync(server, "t3_thread_list", new { includeSubagents = true });
            var rows = page.RootElement.GetProperty("threads").EnumerateArray().ToArray();
            var ownRow = Assert.Single(rows, row => row.GetProperty("threadId").GetString() == own.ChildThreadId);
            Assert.True(ownRow.TryGetProperty("taskId", out var field),
                "A listing row for an owned active child includes the accepted task status ID.");
            var fromList = field.GetString();
            Assert.Equal(own.TaskId, fromList);
            using var status = await CallAsync(server, "task_status", new { taskId = fromList });
            Assert.Equal(own.ChildThreadId, status.RootElement.GetProperty("childThreadId").GetString());
            var foreignRow = Assert.Single(rows, row => row.GetProperty("threadId").GetString() == foreign.ChildThreadId);
            Assert.False(foreignRow.TryGetProperty("taskId", out _));
            Assert.False(Assert.Single(rows, row => row.GetProperty("threadId").GetString() == owner.ThreadId)
                .TryGetProperty("taskId", out _));
        }
        finally { hold.TrySetResult(new DelegationResult(DelegatedTaskState.Completed, null)); }

        DelegatedTaskRecord Start(ThreadRecord thread) => coordinator.Start(new(thread, "fixture-run",
            Path.GetTempPath(), _model, "inert deterministic item", "Fixture task", DelegationIsolation.Shared,
            thread.RuntimeMode, thread.InteractionMode, WakeParent: false));
    }

    [Fact]
    public async Task McpThreadListFiltersUnexpiredSnoozesAcrossProjects()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-mcp-snoozed-");
        try
        {
            using var engine = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "state.db"));
            var source = engine.CreateThread("project:a", "A", "Source", _model);
            var snoozedA = engine.CreateThread("project:a", "A", "Snoozed A", _model);
            var snoozedB = engine.CreateThread("project:b", "B", "Snoozed B", _model) with { IsPinned = true };
            var expired = engine.CreateThread("project:b", "B", "Expired", _model);
            var archived = engine.CreateThread("project:a", "A", "Archived", _model);
            var now = DateTimeOffset.UtcNow;
            engine.WriteThreadUiStates([
                new(snoozedA.ThreadId, State(now.AddHours(1))),
                new(snoozedB.ThreadId, State(now.AddHours(2), pinned: true)),
                new(expired.ThreadId, State(now.AddHours(-1))),
                new(archived.ThreadId, State(now.AddHours(1), archived: true))
            ]);
            using var coordinator = new DelegationCoordinator(engine, (_, _) =>
                throw new InvalidOperationException("The read-only fixture cannot start a provider."));
            var tools = new ThreadCommunicationTools(_ => Task.FromResult<IReadOnlyList<ThreadRecord>>(
                [snoozedA, snoozedB, source, expired]),
                (_, _) => throw new InvalidOperationException("The read-only fixture cannot send."), new ThreadMailbox(engine));
            var server = new OrchestratorMcpServer(engine, coordinator, () => [], new(source, "read-only", directory.FullName), tools);

            using var cross = await CallAsync(server, "t3_thread_list",
                new { allProjects = true, projectId = "project:a", snoozed = true });
            Assert.Equal(JsonValueKind.Null, cross.RootElement.GetProperty("projectId").ValueKind);
            var rows = cross.RootElement.GetProperty("threads").EnumerateArray().ToArray();
            Assert.True(rows.Length == 2, "An all-project thread list honors the active snooze filter.");
            Assert.Collection(rows,
                row => CheckRow(row, snoozedA, false),
                row => CheckRow(row, snoozedB, true));

            using var local = await CallAsync(server, "t3_thread_list", new { snoozed = true });
            CheckRow(Assert.Single(local.RootElement.GetProperty("threads").EnumerateArray()), snoozedA, false);
            using var ordinary = await CallAsync(server, "t3_thread_list", new { projectId = "project:b", snoozed = false });
            var expiredRow = Assert.Single(ordinary.RootElement.GetProperty("threads").EnumerateArray());
            Assert.Equal(expired.ThreadId, expiredRow.GetProperty("threadId").GetString());
            Assert.False(expiredRow.GetProperty("snoozed").GetBoolean());
        }
        finally { directory.Delete(recursive: true); }

        static ThreadUiState State(DateTimeOffset until, bool pinned = false, bool archived = false) =>
            new(pinned, false, archived, until, true, null, null, null);

        static void CheckRow(JsonElement row, ThreadRecord expecting, bool pinned)
        {
            Assert.Equal(expecting.ThreadId, row.GetProperty("threadId").GetString());
            Assert.Equal(expecting.ProjectId, row.GetProperty("projectId").GetString());
            Assert.Equal(pinned, row.GetProperty("pinned").GetBoolean());
            Assert.True(row.GetProperty("snoozed").GetBoolean());
        }
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(4, 4)]
    public async Task McpThreadReadEmptyBackwardPageDoesNotAdvertiseMore(int beforePosition, int afterPosition)
    {
        var (server, threadId, scope) = CreateOutputBudgetReader(6, "message", "Empty range");
        using var coordinator = scope;
        using var page = await CallAsync(server, "t3_thread_read",
            new { threadId, beforePosition, afterPosition, limit = 4 });
        var result = page.RootElement;
        Assert.Empty(result.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("nextPosition").ValueKind);
        Assert.False(result.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task McpThreadReadFiniteBackwardPageCanStillAdvertiseNewerItems()
    {
        var (server, threadId, scope) = CreateOutputBudgetReader(4, "message", "More after this page");
        using var coordinator = scope;
        using var page = await CallAsync(server, "t3_thread_read",
            new { threadId, beforePosition = 4, limit = 2 });
        Assert.Equal(new[] { 2, 3 }, Positions(page.RootElement));
        Assert.Equal(3, page.RootElement.GetProperty("nextPosition").GetInt32());
        Assert.True(page.RootElement.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task McpThreadReadEndOfItemReturnsAnEmptyTerminalChunk()
    {
        var (server, threadId, scope) = CreateOutputBudgetReader(1, "a😀", "End of text");
        using var coordinator = scope;
        using var first = await CallAsync(server, "t3_thread_read", new { threadId, limit = 1 });
        var itemId = Assert.Single(first.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("itemId").GetString();
        using var page = await CallAsync(server, "t3_thread_read",
            new { threadId, itemId, textOffset = 30, maxCharsPerItem = 1 });
        var item = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("", item.GetProperty("text").GetString());
        Assert.False(item.GetProperty("textTruncated").GetBoolean());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("nextTextOffset").ValueKind);
        Assert.False(page.RootElement.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task McpThreadReadRejectsMetadataThatCannotFitEvenOnAnEmptyPage()
    {
        var selection = new ModelSelection(new string('界', 7_000), ProviderDriverKind.Codex, "fixture", "");
        var (server, threadId, scope) = CreateOutputBudgetReader(1, "", "Large metadata", selection);
        using var coordinator = scope;
        var request = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call",
            @params = new { name = "t3_thread_read", arguments = new { threadId, beforePosition = 0 } }
        });
        using var response = JsonDocument.Parse((await server.HandleJsonRpcLineAsync(request))!);
        var result = response.RootElement.GetProperty("result");
        Assert.True(result.TryGetProperty("isError", out var error) && error.GetBoolean());
        var content = Assert.Single(result.GetProperty("content").EnumerateArray());
        Assert.Equal("Thread metadata is too large for a page.", content.GetProperty("text").GetString());
    }

    [Fact]
    public async Task McpThreadReadBeforePositionPagesBackwardWithoutRepeatingMessages()
    {
        var (server, threadId, scope) = CreateOutputBudgetReader(6, "ข้อความ😀", "Earlier messages");
        using var coordinator = scope;
        using var newest = await CallAsync(server, "t3_thread_read", new { threadId, limit = 4 });
        Assert.Equal(new[] { 8, 9, 10, 11 }, Positions(newest.RootElement));

        var cursor = newest.RootElement.GetProperty("earlierPosition").GetInt32();
        using var middle = await CallAsync(server, "t3_thread_read", new { threadId, beforePosition = cursor, limit = 4 });
        Assert.Equal(new[] { 4, 5, 6, 7 }, Positions(middle.RootElement));
        cursor = middle.RootElement.GetProperty("earlierPosition").GetInt32();
        using var oldest = await CallAsync(server, "t3_thread_read", new { threadId, beforePosition = cursor, limit = 4 });
        Assert.Equal(new[] { 0, 1, 2, 3 }, Positions(oldest.RootElement));
        Assert.Equal(JsonValueKind.Null, oldest.RootElement.GetProperty("earlierPosition").ValueKind);
    }

    [Fact]
    public async Task McpThreadReadUsesBothExclusivePositionsAndTakesTheNewestWithinThem()
    {
        var (server, threadId, scope) = CreateOutputBudgetReader(6, "message", "Bounded range");
        using var coordinator = scope;
        using var inside = await CallAsync(server, "t3_thread_read",
            new { threadId, beforePosition = 9, afterPosition = 2, limit = 3 });
        Assert.Equal(new[] { 6, 7, 8 }, Positions(inside.RootElement));
        using var narrow = await CallAsync(server, "t3_thread_read",
            new { threadId, beforePosition = 9, afterPosition = 7, limit = 3 });
        Assert.Equal(new[] { 8 }, Positions(narrow.RootElement));
    }

    private static int[] Positions(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("position").GetInt32()).ToArray();

    [Fact]
    public async Task McpThreadReadOnlyVisitsTheRequestedWindowOfLargeLocalHistory()
    {
        var engine = new InMemoryOrchestrationEngine();
        var seed = engine.CreateThread("p", "Project", "Large local history", _model);
        var history = new CountedHistory(4_096);
        var thread = seed with { Turns = history };
        using var coordinator = new DelegationCoordinator(engine, (_, _) => throw new InvalidOperationException());
        var server = new OrchestratorMcpServer(engine, coordinator, () => [],
            new(thread, "source-run", Path.GetTempPath()), new(
                _ => Task.FromResult<IReadOnlyList<ThreadRecord>>(new[] { thread }),
                (_, _) => throw new InvalidOperationException(), new ThreadMailbox(engine)));

        using var latest = await CallAsync(server, "t3_thread_read", new { threadId = thread.ThreadId, limit = 3 });
        Assert.Equal(new[] { 8_189, 8_190, 8_191 }, Positions(latest.RootElement));
        using var forward = await CallAsync(server, "t3_thread_read",
            new { threadId = thread.ThreadId, afterPosition = 99, limit = 2 });
        Assert.Equal(new[] { 100, 101 }, Positions(forward.RootElement));
        Assert.Equal(8_192, forward.RootElement.GetProperty("thread").GetProperty("itemCount").GetInt32());
        Assert.True(history.Reads is > 0 and <= 5,
            "A bounded thread page does not materialize the rest of the conversation.");
    }

    private sealed class CountedHistory(int count) : IReadOnlyList<ChatTurnRecord>
    {
        public int Reads { get; private set; }
        public int Count => count;
        public ChatTurnRecord this[int index]
        {
            get
            {
                if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
                Reads++;
                return new("turn-" + index, "user", "assistant", "fixture", "model", "", "", [], []);
            }
        }

        public IEnumerator<ChatTurnRecord> GetEnumerator() => Enumerable.Range(0, Count).Select(index => this[index]).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task McpThreadReadLatestPageKeepsNewestItemsWithinTheOutputBudget()
    {
        var content = new string('港', 1500);
        var (server, threadId, scope) = CreateOutputBudgetReader(40, content, "Busy thread");
        using var coordinator = scope;
        using var page = await CallAsync(server, "t3_thread_read",
            new { threadId, limit = 100, maxCharsPerItem = 1500 });
        var result = page.RootElement;
        Assert.InRange(Encoding.UTF8.GetByteCount(result.GetRawText()), 1, 30_000);
        var items = result.GetProperty("items").EnumerateArray().ToArray();
        Assert.InRange(items.Length, 1, 79);
        Assert.Equal(79, items[^1].GetProperty("position").GetInt32());
        Assert.Equal(items[0].GetProperty("position").GetInt32(), result.GetProperty("earlierPosition").GetInt32());
        Assert.False(result.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task McpThreadReadForwardPagesPreservePositionsWithinTheOutputBudget()
    {
        var content = new string('航', 1500);
        var (server, threadId, scope) = CreateOutputBudgetReader(14, content, "Forward pages");
        using var coordinator = scope;
        var positions = new List<int>();
        var afterPosition = -1;
        for (var i = 0; i < 28; i++)
        {
            using var page = await CallAsync(server, "t3_thread_read",
                new { threadId, afterPosition, limit = 100, maxCharsPerItem = 1500 });
            var result = page.RootElement;
            Assert.InRange(Encoding.UTF8.GetByteCount(result.GetRawText()), 1, 30_000);
            positions.AddRange(result.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("position").GetInt32()));
            if (!result.GetProperty("hasMore").GetBoolean()) break;
            var next = result.GetProperty("nextPosition").GetInt32();
            Assert.True(next > afterPosition);
            afterPosition = next;
        }
        Assert.Equal(Enumerable.Range(0, 28), positions);
    }

    [Fact]
    public async Task McpThreadReadCanContinueAnOversizedUnicodeItemWithinTheOutputBudget()
    {
        var content = string.Concat(Enumerable.Repeat("港😀航", 4_800));
        var (server, threadId, scope) = CreateOutputBudgetReader(1, content, "A long message");
        using var coordinator = scope;

        using var latest = await CallAsync(server, "t3_thread_read",
            new { threadId, limit = 1, maxCharsPerItem = 12000 });
        var itemId = Assert.Single(latest.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("itemId").GetString();
        var restored = new StringBuilder();
        var textOffset = 0;
        for (var i = 0; i < 100; i++)
        {
            using var page = await CallAsync(server, "t3_thread_read",
                new { threadId, itemId, textOffset, maxCharsPerItem = 12000 });
            var result = page.RootElement;
            Assert.InRange(Encoding.UTF8.GetByteCount(result.GetRawText()), 1, 30_000);
            var item = Assert.Single(result.GetProperty("items").EnumerateArray());
            restored.Append(item.GetProperty("text").GetString());
            var next = item.GetProperty("nextTextOffset");
            if (next.ValueKind == JsonValueKind.Null) break;
            Assert.True(next.GetInt32() > textOffset);
            textOffset = next.GetInt32();
        }
        Assert.Equal(content, restored.ToString());
    }

    private (OrchestratorMcpServer Server, string ThreadId, DelegationCoordinator Scope)
        CreateOutputBudgetReader(int turns, string content, string title, ModelSelection? selection = null)
    {
        var engine = new InMemoryOrchestrationEngine();
        var model = selection ?? _model;
        var thread = engine.CreateThread("p", "Project", title, model);
        for (var i = 0; i < turns; i++)
            engine.AppendTurn(thread.ThreadId, content, content, model);
        var owner = new DelegationCoordinator(engine, (_, _) => throw new InvalidOperationException());
        var server = new OrchestratorMcpServer(engine, owner, () => [],
            new(thread, "source-run", Path.GetTempPath()), new(
                _ => Task.FromResult(engine.ListThreads()),
                (_, _) => throw new InvalidOperationException(), new ThreadMailbox(engine)));
        return (server, thread.ThreadId, owner);
    }

    [Fact]
    public async Task McpUnexpectedHandlerFailureReturnsOnlyPublicError()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("p", "Project", "Failure fixture", _model);
        using var coordinator = new DelegationCoordinator(engine, (_, _) => throw new InvalidOperationException());
        var server = new OrchestratorMcpServer(engine, coordinator, () => [],
            new(thread, "source-run", Path.GetTempPath()), new(
                _ => Task.FromException<IReadOnlyList<ThreadRecord>>(new IOException("fixture internal detail")),
                (_, _) => throw new InvalidOperationException(), new ThreadMailbox(engine)));

        using var response = JsonDocument.Parse((await server.HandleJsonRpcLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"t3_thread_list","arguments":{}}}"""))!);
        Assert.True(response.RootElement.TryGetProperty("result", out var result));
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.False(result.TryGetProperty("structuredContent", out _));
        var item = Assert.Single(result.GetProperty("content").EnumerateArray());
        Assert.Equal("text", item.GetProperty("type").GetString());
        Assert.Equal("Tool execution failed due to an internal server error.", item.GetProperty("text").GetString());
        Assert.DoesNotContain("fixture internal detail", response.RootElement.GetRawText());
    }

    [Fact]
    public async Task McpCallerCancellationIsStillCancellation()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("p", "Project", "Cancellation fixture", _model);
        using var coordinator = new DelegationCoordinator(engine, (_, _) => throw new InvalidOperationException());
        using var cancellation = new CancellationTokenSource();
        var server = new OrchestratorMcpServer(engine, coordinator, () => [],
            new(thread, "source-run", Path.GetTempPath()), new(
                ct =>
                {
                    cancellation.Cancel();
                    return Task.FromCanceled<IReadOnlyList<ThreadRecord>>(ct);
                },
                (_, _) => throw new InvalidOperationException(), new ThreadMailbox(engine)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.HandleJsonRpcLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"t3_thread_list","arguments":{}}}""",
            cancellation.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task McpListsOtherConversationsAndReturnsTheTargetReplyByRunId(bool longUnicodeReply)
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
        var reply = longUnicodeReply ? new string('x', 11_999) + "😀next" : "Checks passed.";
        engine.AppendTurn(target.ThreadId, request.message, reply, _model,
            execution: new(_model, null, null, DeliveryRunId: runId, SenderThreadId: source.ThreadId, SenderTitle: source.Title));
        mailbox.SetStatus(runId, ThreadStatus.Completed);
        using var waited = await completion;
        Assert.False(waited.RootElement.GetProperty("timedOut").GetBoolean());
        var preview = waited.RootElement.GetProperty("reply").GetString();
        Assert.True(preview == (longUnicodeReply ? new string('x', 11_999) + "…" : reply),
            "A clipped thread wait reply must not split a Unicode character.");
        if (longUnicodeReply)
        {
            using var transcript = await CallAsync(server, "t3_thread_read",
                new { threadId = target.ThreadId, itemId = runId + ":assistant", textOffset = 11_999 });
            Assert.Equal("😀next", Assert.Single(transcript.RootElement.GetProperty("items").EnumerateArray())
                .GetProperty("text").GetString());
        }
        using var read = await CallAsync(server, "t3_thread_read", new { threadId = target.ThreadId, itemId = messageId });
        var item = Assert.Single(read.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(source.ThreadId, item.GetProperty("senderThreadId").GetString());
        Assert.Equal(request.message, item.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(1, "a|😀|b|c")]
    [InlineData(2, "a|😀|bc")]
    public async Task McpThreadReadDoesNotSplitASurrogatePairBetweenPages(int budget, string expected)
    {
        var (server, threadId, itemId, scope) = await CreateUnicodeReaderAsync();
        using var coordinator = scope;
        var pages = expected.Split('|');
        var offset = 0;
        for (var index = 0; index < pages.Length; index++)
        {
            using var page = await CallAsync(server, "t3_thread_read", new
            {
                threadId, itemId, textOffset = offset, maxCharsPerItem = budget
            });
            var item = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(pages[index], item.GetProperty("text").GetString());
            offset += pages[index].Length;
            var truncated = index < pages.Length - 1;
            Assert.Equal(truncated, item.GetProperty("textTruncated").GetBoolean());
            var next = item.GetProperty("nextTextOffset");
            if (truncated) Assert.Equal(offset, next.GetInt32());
            else Assert.Equal(JsonValueKind.Null, next.ValueKind);
        }
    }

    [Theory]
    [InlineData(1, "😀", 3)]
    [InlineData(5, "😀bc", null)]
    public async Task McpThreadReadNormalizesAnOffsetInsideASurrogatePair(int budget, string expected, int? nextOffset)
    {
        var (server, threadId, itemId, scope) = await CreateUnicodeReaderAsync();
        using var coordinator = scope;
        using var page = await CallAsync(server, "t3_thread_read", new
        {
            threadId, itemId, textOffset = 2, maxCharsPerItem = budget
        });
        var item = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(expected, item.GetProperty("text").GetString());
        Assert.Equal(nextOffset.HasValue, item.GetProperty("textTruncated").GetBoolean());
        var next = item.GetProperty("nextTextOffset");
        if (nextOffset is int end) Assert.Equal(end, next.GetInt32());
        else Assert.Equal(JsonValueKind.Null, next.ValueKind);
    }

    private async Task<(OrchestratorMcpServer Server, string ThreadId, string ItemId, DelegationCoordinator Scope)> CreateUnicodeReaderAsync()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("p", "Project", "Unicode", _model);
        engine.AppendTurn(thread.ThreadId, "Question", "a😀bc", _model);
        var coordinator = new DelegationCoordinator(engine, (_, _) => throw new InvalidOperationException());
        var server = new OrchestratorMcpServer(engine, coordinator, () => [],
            new(thread, "source-run", Path.GetTempPath()), new(
                _ => Task.FromResult(engine.ListThreads()),
                (_, _) => throw new InvalidOperationException(), new ThreadMailbox(engine)));
        using var read = await CallAsync(server, "t3_thread_read", new { threadId = thread.ThreadId });
        var assistant = Assert.Single(read.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("type").GetString() == "assistant_message");
        return (server, thread.ThreadId, assistant.GetProperty("itemId").GetString()!, coordinator);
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

    [Fact]
    public async Task CompetingMailboxesAcceptAndClaimAReceiptOnlyOnce()
    {
        using var folder = new TestDirectory();
        using var first = new SqliteOrchestrationEngine(folder.Database);
        using var second = new SqliteOrchestrationEngine(folder.Database);
        var source = first.CreateThread("p", "Project", "Source", _model);
        var target = first.CreateThread("p", "Project", "Target", _model);
        var one = new ThreadMailbox(first);
        var two = new ThreadMailbox(second);
        var delivery = CreateDelivery(source, target, "delivery:race", "Original", 1);
        var duplicate = delivery with { Message = "Different content" };
        using var accepting = new Barrier(2);
        var accepts = await Task.WhenAll(
            Task.Run(() => { accepting.SignalAndWait(); return (one.TryAccept(delivery, out var receipt), receipt); }),
            Task.Run(() => { accepting.SignalAndWait(); return (two.TryAccept(duplicate, out var receipt), receipt); }));
        Assert.Single(accepts, result => result.Item1);
        Assert.Equal(accepts[0].receipt, accepts[1].receipt);

        using var claiming = new Barrier(2);
        var claims = await Task.WhenAll(
            Task.Run(() => { claiming.SignalAndWait(); return one.TryStart(delivery.RunId); }),
            Task.Run(() => { claiming.SignalAndWait(); return two.TryStart(delivery.RunId); }));
        Assert.Single(claims, claimed => claimed);
        two.CancelIfQueued(delivery.RunId);
        Assert.Equal(ThreadStatus.Starting, one.Get(delivery.RunId)!.Status);
        Assert.Empty(one.Queued());
    }

    [Fact]
    public void InterruptedAndCancelledReceiptsAreNeverMadeRunnableAgain()
    {
        using var folder = new TestDirectory();
        using var engine = new SqliteOrchestrationEngine(folder.Database);
        var source = engine.CreateThread("p", "Project", "Source", _model);
        var target = engine.CreateThread("p", "Project", "Target", _model);
        var original = new ThreadMailbox(engine);
        original.Accept(CreateDelivery(source, target, "delivery:claimed", "Claimed", 1));
        original.Accept(CreateDelivery(source, target, "delivery:cancelled", "Cancelled", 2));
        Assert.True(original.TryStart("delivery:claimed"));
        original.CancelIfQueued("delivery:cancelled");

        using var reopened = new SqliteOrchestrationEngine(folder.Database);
        var recovered = new ThreadMailbox(reopened);
        Assert.Empty(recovered.Queued());
        Assert.Equal(ThreadStatus.Interrupted, recovered.Get("delivery:claimed")!.Status);
        Assert.Equal(ThreadStatus.Cancelled, recovered.Get("delivery:cancelled")!.Status);
        Assert.False(recovered.TryStart("delivery:claimed"));
        Assert.False(recovered.TryStart("delivery:cancelled"));
    }

    [Fact]
    public async Task FinishingATurnCommitsItsReceiptAndWakesWaiters()
    {
        using var folder = new TestDirectory();
        using var engine = new SqliteOrchestrationEngine(folder.Database);
        var source = engine.CreateThread("p", "Project", "Source", _model);
        var target = engine.CreateThread("p", "Project", "Target", _model);
        var mailbox = new ThreadMailbox(engine);
        var delivery = CreateDelivery(source, target, "delivery:done", "Request", 1);
        mailbox.Accept(delivery);
        Assert.True(mailbox.TryStart(delivery.RunId));
        var waiter = mailbox.WaitAsync(target.ThreadId, delivery.RunId, TimeSpan.FromSeconds(3), CancellationToken.None);

        var saved = engine.AppendTurn(target.ThreadId, delivery.Message, "Reply", _model,
            execution: new(_model, null, null, DeliveryRunId: delivery.RunId));
        // The receipt is already committed without a later UI acknowledgment.
        Assert.Equal(ThreadStatus.Completed, mailbox.Get(delivery.RunId)!.Status);
        Assert.Equal(saved.TurnId, engine.GetThread(target.ThreadId)!.Turns.Single().TurnId);
        mailbox.SetStatus(delivery.RunId, ThreadStatus.Completed);
        var observed = await waiter;
        Assert.False(observed.TimedOut);
        Assert.Equal(ThreadStatus.Completed, observed.Delivery.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaiterObservesCancellationOrCompletionCommittedByAnotherMailbox(bool complete)
    {
        using var folder = new TestDirectory();
        using var first = new SqliteOrchestrationEngine(folder.Database);
        using var second = new SqliteOrchestrationEngine(folder.Database);
        var source = first.CreateThread("p", "Project", "Source", _model);
        var target = first.CreateThread("p", "Project", "Target", _model);
        var observer = new ThreadMailbox(first);
        var writer = new ThreadMailbox(second);
        var delivery = CreateDelivery(source, target, "delivery:another-mailbox", "Recorded request", 1);
        writer.Accept(delivery);
        if (complete) Assert.True(writer.TryStart(delivery.RunId));
        using var stop = new CancellationTokenSource();
        var wait = observer.WaitAsync(target.ThreadId, delivery.RunId, TimeSpan.FromSeconds(30), stop.Token);
        try
        {
            Assert.False(wait.IsCompleted);
            if (complete)
                second.AppendTurn(target.ThreadId, delivery.Message, "Recorded reply", _model,
                    execution: new(_model, null, null, DeliveryRunId: delivery.RunId));
            else
                writer.CancelIfQueued(delivery.RunId);

            var expected = complete ? ThreadStatus.Completed : ThreadStatus.Cancelled;
            Assert.Equal(expected, writer.Get(delivery.RunId)!.Status);
            // Only the independent store changed. The original waiter must
            // observe that commit without waiting out its configured deadline.
            var observed = await wait.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(expected, observed.Delivery.Status);
            Assert.False(observed.TimedOut);
            Assert.Equal(complete ? 1 : 0, first.GetThread(target.ThreadId)!.Turns.Count);
        }
        finally
        {
            stop.Cancel();
            try { await wait; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Fact]
    public void ReceiptWriteFailureRollsBackTurnAndEvent()
    {
        using var folder = new TestDirectory();
        using var engine = new SqliteOrchestrationEngine(folder.Database);
        var source = engine.CreateThread("p", "Project", "Source", _model);
        var target = engine.CreateThread("p", "Project", "Target", _model);
        var mailbox = new ThreadMailbox(engine);
        var delivery = CreateDelivery(source, target, "delivery:rollback", "Should not appear", 1);
        mailbox.Accept(delivery);
        Assert.True(mailbox.TryStart(delivery.RunId));

        using (var conn = new SqliteConnection($"Data Source={folder.Database}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TRIGGER reject_receipt BEFORE UPDATE ON thread_deliveries BEGIN
                    SELECT RAISE(ABORT, 'injected receipt failure');
                END;
                """;
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(() => engine.AppendTurn(target.ThreadId, delivery.Message, "Reply", _model,
            execution: new(_model, null, null, DeliveryRunId: delivery.RunId)));
        Assert.Empty(engine.GetThread(target.ThreadId)!.Turns);
        Assert.DoesNotContain(engine.GetEvents(target.ThreadId), row => row.EventType == "turn.completed");
        Assert.Equal(ThreadStatus.Starting, mailbox.Get(delivery.RunId)!.Status);
    }

    [Fact]
    public async Task RemovingAProjectWhileWaitingReturnsNotFoundInsteadOfADereferenceFailure()
    {
        using var folder = new TestDirectory();
        using var engine = new SqliteOrchestrationEngine(folder.Database);
        var source = engine.CreateThread("source", "Project", "Source", _model);
        var target = engine.CreateThread("target", "Project", "Target", _model);
        var mailbox = new ThreadMailbox(engine);
        var delivery = CreateDelivery(source, target, "delivery:removed", "Request", 1);
        mailbox.Accept(delivery);
        var wait = mailbox.WaitAsync(target.ThreadId, delivery.RunId, TimeSpan.FromMilliseconds(100), CancellationToken.None);
        engine.DeleteProject(target.ProjectId);

        await Assert.ThrowsAsync<KeyNotFoundException>(async () => await wait);
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-mailbox-");
        public string Database => Path.Combine(_root.FullName, "test.db");
        public void Dispose() => _root.Delete(recursive: true);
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
