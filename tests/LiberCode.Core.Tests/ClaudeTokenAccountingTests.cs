using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeTokenAccountingTests
{
    private const string Session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
    private const string Foreign = "70cd36ea-804c-4d12-aaa1-cee2312067e9";
    private const string Counters = ""","usage":{"input_tokens":100,"cache_read_input_tokens":40,"cache_creation_input_tokens":10,"output_tokens":20,"output_tokens_details":{"thinking_tokens":25},"private":"METER-SENTINEL"},"modelUsage":{"secret":"LEDGER-SENTINEL"}""";

    // T3 TurnTokenUsage.test.ts:65-91,117-124; additional native transport boundaries.
    [Theory]
    [InlineData("measured", ClaudeUsageStatus.Complete)]
    [InlineData("unknown", ClaudeUsageStatus.Unavailable)]
    [InlineData("failed", ClaudeUsageStatus.Partial)]
    [InlineData("other-session", null)]
    [InlineData("unconfirmed", null)]
    [InlineData("unattributed", null)]
    public async Task OnlyAnOwnedRootTerminalProducesTypedUsageThatSurvivesSqliteReopen(
        string scenario, ClaudeUsageStatus? status)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-token-");
        try
        {
            var own = scenario == "unconfirmed"
                ? ":"
                : $$"""printf '%s\n' '{"type":"system","subtype":"init","session_id":"{{Session}}"}'""";
            var terminalSession = scenario switch
            {
                "other-session" => ",\"session_id\":\"" + Foreign + "\"",
                "unattributed" => "",
                _ => ",\"session_id\":\"" + Session + "\""
            };
            var error = scenario == "failed" ? "true" : "false";
            var charges = scenario == "unknown" ? "" : Counters;
            var fixture = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), $$$$"""
                #!/bin/sh
                IFS= read -r init || exit 2
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r prompt || exit 3
                {{{{own}}}}
                printf '%s\n' '{"type":"assistant","parent_tool_use_id":"child","session_id":"{{{{Session}}}}","message":{"content":[]}}'
                printf '%s\n' '{"type":"result","parent_tool_use_id":"child","session_id":"{{{{Session}}}}","subtype":"success","result":"child","usage":{"input_tokens":9999,"output_tokens":9999}}'
                printf '%s\n' '{"type":"result"{{{{terminalSession}}}},"subtype":"success","is_error":{{{{error}}}},"result":"root"{{{{charges}}}}}'
                """);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "test", "default");
            using var driver = new ClaudeCliDriver();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var received = new List<ProviderStreamEvent>();
                var request = new ProviderTurnRequest(root.FullName, "fixture prompt", selection,
                    RuntimeMode.ApprovalRequired, InteractionMode.Default, new(fixture, [], new Dictionary<string, string>()));
                await foreach (var item in driver.ExecuteTurnAsync(request, timeout.Token)) received.Add(item);
                return received;
            });

            var terminal = Assert.Single(events, entry => entry.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            Assert.Equal(status, terminal.ClaudeUsage?.Status);
            Assert.All(events, entry =>
            {
                Assert.DoesNotContain("METER-SENTINEL", entry.Text);
                Assert.DoesNotContain("LEDGER-SENTINEL", entry.Text);
                if (!ReferenceEquals(terminal, entry)) Assert.Null(entry.ClaudeUsage);
            });
            if (status is ClaudeUsageStatus.Partial or ClaudeUsageStatus.Complete)
                Assert.Equal(new ClaudeTurnUsage(status.Value, true, 150, 40, 10, 20, 20), terminal.ClaudeUsage);
            if (status == ClaudeUsageStatus.Unavailable)
                Assert.Equal(new ClaudeTurnUsage(ClaudeUsageStatus.Unavailable, true), terminal.ClaudeUsage);

            var path = Path.Combine(root.FullName, "test.sqlite");
            string threadId;
            using (var db = new SqliteOrchestrationEngine(path))
            {
                threadId = db.CreateThread("project", root.FullName, "fixture", selection).ThreadId;
                db.AppendTurn(threadId, "fixture prompt", "saved", selection,
                    execution: new(selection, null, null, ClaudeUsage: terminal.ClaudeUsage));
            }
            using var reopened = new SqliteOrchestrationEngine(path);
            var saved = Assert.Single(reopened.GetThread(threadId)!.Turns).Execution;
            Assert.Equal(terminal.ClaudeUsage, saved!.ClaudeUsage);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(300, 200, 60)]
    [InlineData(0, 200, 5)]
    [InlineData(0, 0, null)]
    public async Task NativeMainAssistantWindowIsDistinctFromTerminalBilling(int hour, int five, int? ttlMinutes)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-context-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), $$$$"""
                #!/bin/sh
                IFS= read -r init || exit 2
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r prompt || exit 3
                printf '%s\n' '{"type":"system","subtype":"init","session_id":"{{{{Session}}}}"}'
                printf '%s\n' '{"type":"assistant","session_id":"{{{{Session}}}}","message":{"content":[],"usage":{"input_tokens":1000000,"output_tokens":999,"cache_creation":{"ephemeral_1h_input_tokens":{{{{hour}}}},"ephemeral_5m_input_tokens":{{{{five}}}}},"iterations":[{"type":"message","input_tokens":4,"output_tokens":3},{"type":"message","input_tokens":10,"cache_creation_input_tokens":100000,"cache_read_input_tokens":193000,"output_tokens":601},{"type":"advisor","input_tokens":800000,"output_tokens":800000}]}}}'
                printf '%s\n' '{"type":"assistant","session_id":"{{{{Foreign}}}}","message":{"content":[],"usage":{"input_tokens":800000,"output_tokens":120}}}'
                printf '%s\n' '{"type":"assistant","session_id":"{{{{Session}}}}","parent_tool_use_id":"child","message":{"content":[],"usage":{"input_tokens":700000,"output_tokens":75}}}'
                printf '%s\n' '{"type":"assistant","session_id":"{{{{Session}}}}","message":{"content":[],"usage":{"input_tokens":0,"output_tokens":100}}}'
                printf '%s\n' '{"type":"result","session_id":"{{{{Session}}}}","parent_tool_use_id":"child","subtype":"success","result":"child","usage":{"input_tokens":8000,"output_tokens":9000}}'
                printf '%s\n' '{"type":"result","session_id":"{{{{Session}}}}","subtype":"success","is_error":false,"result":"root"{{{{Counters}}}}}'
                """);
            using var driver = new ClaudeCliDriver();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var observedAfter = DateTimeOffset.UtcNow;
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var received = new List<ProviderStreamEvent>();
                var request = new ProviderTurnRequest(root.FullName, "inert fixture prompt",
                    new("fixture", ProviderDriverKind.Claude, "test", "default"), RuntimeMode.ApprovalRequired,
                    InteractionMode.Default, new(executable, [], new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = root.FullName }));
                await foreach (var evt in driver.ExecuteTurnAsync(request, deadline.Token)) received.Add(evt);
                return received;
            });
            var terminal = Assert.Single(events, evt => evt.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            Assert.Equal(ProviderStreamEventKind.Completed, terminal.Kind);
            Assert.Equal(new ClaudeTurnUsage(ClaudeUsageStatus.Complete, true, 150, 40, 10, 20, 20), terminal.ClaudeUsage);
            Assert.All(events.Where(evt => !ReferenceEquals(evt, terminal)), evt => Assert.Null(evt.ClaudeContext));
            var snapshot = Assert.IsType<ClaudeContextSnapshot>(terminal.ClaudeContext);
            Assert.Equal(Session, snapshot.NativeSessionId);
            Assert.Equal(293_611L, snapshot.UsedTokens);
            Assert.Equal(ttlMinutes is { } ttl ? TimeSpan.FromMinutes(ttl) : (TimeSpan?)null, snapshot.PromptCacheTtl);
            Assert.InRange(snapshot.ObservedAt, observedAfter, DateTimeOffset.UtcNow);

            var dbPath = Path.Combine(root.FullName, "context-fixture.sqlite");
            var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "test", "default");
            string threadId;
            using (var database = new SqliteOrchestrationEngine(dbPath))
            {
                threadId = database.CreateThread("project", "Fixture", "Context", selection).ThreadId;
                database.AppendTurn(threadId, "synthetic prompt", "synthetic reply", selection,
                    execution: new TurnExecutionInfo(selection, null, null, SessionScope: "exact-fixture-scope",
                        SessionId: Session, NativeSessionConfirmed: true) { ClaudeContext = snapshot });
            }
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(dbPath);
            var saved = Assert.Single(reopened.GetThread(threadId)!.Turns).Execution;
            Assert.Equal(snapshot, saved!.ClaudeContext);
            Assert.Equal(Session, saved.SessionId);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("exact-no-count", true)]
    [InlineData("missing", false)]
    [InlineData("foreign", false)]
    [InlineData("child", false)]
    [InlineData("failed", false)]
    [InlineData("authorization-lost", false)]
    public async Task ExplicitClaudeCompactionRequiresTheExactNativeBoundary(string scenario, bool confirmed)
    {
        if (OperatingSystem.IsWindows()) return;
        const string boundaryId = "70cd36ea-804c-4d12-aaa1-cee2312067ea";
        var root = Directory.CreateTempSubdirectory("libercode-claude-compact-");
        try
        {
            var scope = scenario == "foreign" ? Foreign : Session;
            var childField = scenario == "child" ? ",\"parent_tool_use_id\":\"child\"" : "";
            var metadata = scenario == "exact-no-count" ? "\"trigger\":\"manual\"" : "\"trigger\":\"manual\",\"post_tokens\":12345";
            var boundary = scenario == "missing" ? ":" : $$$$"""printf '%s\n' '{"type":"system","subtype":"compact_boundary","uuid":"{{{{boundaryId}}}}","session_id":"{{{{scope}}}}"{{{{childField}}}},"compact_metadata":{ {{{{metadata}}}} }}'""";
            var outcome = scenario == "failed" ? "true" : "false";
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), $$$$"""
                #!/bin/sh
                [ "$CLAUDE_CONFIG_DIR" = "$PWD" ] || exit 12
                resume=
                previous=
                for arg in "$@"; do
                  if [ "$previous" = "--resume" ]; then resume="$arg"; fi
                  previous="$arg"
                done
                [ "$resume" = '{{{{Session}}}}' ] || exit 13
                IFS= read -r init || exit 2
                printf '%s\n' '{"type":"system","subtype":"init","session_id":"{{{{Session}}}}"}'
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r prompt || exit 3
                printf '%s\n' "$prompt" > "$CLAUDE_CONFIG_DIR/compact-wire.ndjson"
                printf '%s\n' '{"type":"system","subtype":"status","status":"compacting","session_id":"{{{{Session}}}}"}'
                {{{{boundary}}}}
                printf '%s\n' '{"type":"result","subtype":"success","is_error":{{{{outcome}}}},"session_id":"{{{{Session}}}}","result":"Compact-looking success","usage":{"input_tokens":1,"output_tokens":1}}'
                """);
            using var driver = new ClaudeCliDriver();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var grants = 0;
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var received = new List<ProviderStreamEvent>();
                var request = new ProviderTurnRequest(root.FullName, "/compact",
                    new("fixture", ProviderDriverKind.Claude, "test", "ultrathink"), RuntimeMode.ApprovalRequired,
                    InteractionMode.Default, new(binary, [], new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = root.FullName }),
                    Command: "compact", ResumeSessionId: Session, ConversationOwnerId: "compact-owner", RequireExactResume: true)
                {
                    ExplicitClaudeCompaction = true,
                    ConfirmExplicitClaudeCompaction = () =>
                        ++grants == 1 || scenario != "authorization-lost"
                };
                await foreach (var evt in driver.ExecuteTurnAsync(request, deadline.Token)) received.Add(evt);
                return received;
            });
            if (scenario == "authorization-lost")
            {
                Assert.Equal(2, grants);
                Assert.False(File.Exists(Path.Combine(root.FullName, "compact-wire.ndjson")));
                Assert.All(events, evt => Assert.Null(evt.ClaudeCompaction));
                Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Error);
                return;
            }
            Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.SessionIdentity && evt.Text == Session);
            using var wire = JsonDocument.Parse(Assert.Single(File.ReadAllLines(Path.Combine(root.FullName, "compact-wire.ndjson"))));
            var block = Assert.Single(wire.RootElement.GetProperty("message").GetProperty("content").EnumerateArray());
            Assert.Equal("text", block.GetProperty("type").GetString());
            Assert.Equal("/compact", block.GetProperty("text").GetString());
            var terminal = Assert.Single(events, evt => evt.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            Assert.All(events.Where(evt => !ReferenceEquals(evt, terminal)), evt => Assert.Null(evt.ClaudeCompaction));
            if (!confirmed) Assert.Null(terminal.ClaudeCompaction);
            else Assert.Equal(new ClaudeCompactionReceipt(Session, boundaryId, scenario == "exact-no-count" ? null : 12345L), terminal.ClaudeCompaction);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("""{"input_tokens":9007199254740991,"cache_read_input_tokens":1,"output_tokens":0}""", null)]
    [InlineData("""{"input_tokens":5,"cache_creation_input_tokens":"2","output_tokens":3}""", null)]
    [InlineData("""{"input_tokens":5,"output_tokens":-1}""", 5L)]
    public void InvalidTotalsRemainUnknownRatherThanZero(string usage, long? input)
    {
        var report = ClaudeTokenAccounting.Report(ProviderWire.Parse("""{"subtype":"success","usage":""" + usage + "}"),
            hasSubagents: false, completed: true, crossedSteer: false);
        Assert.Equal(ClaudeUsageStatus.Partial, report.Status);
        Assert.Equal(input, report.InputTokens);
    }

    // T3 TurnTokenUsage.test.ts:93-114: exact measured segments with no final measurement.
    [Theory]
    [InlineData("failed")]
    [InlineData("interrupted")]
    [InlineData("completed")]
    public void RetainsOnlyMeasuredSteeringSegmentsWhenTerminalUsageIsMissing(string outcome)
    {
        var state = new ClaudeSteerTokenAccounting();
        state.Observe("first", new(ClaudeUsageStatus.Partial, true, 140, 40, OutputTokens: 20));
        state.Observe("second", new(ClaudeUsageStatus.Partial, true, 7, 2, OutputTokens: 3));
        state.Observe("second", new(ClaudeUsageStatus.Partial, true, 7, 2, OutputTokens: 3));
        var total = outcome == "interrupted"
            ? state.Partial(hasSubagents: true)
            : state.Finish(new(ClaudeUsageStatus.Unavailable, true), exactFinal: true, hasSubagents: true);
        Assert.Equal(new ClaudeTurnUsage(ClaudeUsageStatus.Partial, true, 147, 42, OutputTokens: 23), total);
    }

    [Fact]
    public void AVerifiedSteeredFinalSegmentCannotMasqueradeAsWholeTurnBilling()
    {
        var report = ClaudeTokenAccounting.Report(ProviderWire.Parse("""{"subtype":"success","usage":{"input_tokens":5,"output_tokens":3}}"""),
            hasSubagents: false, completed: true, crossedSteer: true);
        Assert.Equal(new ClaudeTurnUsage(ClaudeUsageStatus.Partial, false, 5, OutputTokens: 3), report);
    }
}
