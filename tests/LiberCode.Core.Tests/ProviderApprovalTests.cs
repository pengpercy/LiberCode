using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderApprovalTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-approval-fixture-");

    [Theory]
    [InlineData(ProviderApprovalDecision.AllowOnce, "allow")]
    [InlineData(ProviderApprovalDecision.Deny, "deny")]
    public async Task ClaudeRespondsToTheOriginalToolRequestOnce(ProviderApprovalDecision choice, string behavior)
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await FakeProviderAsync("""
            #!/bin/sh
            printf '%s\n' "$@" > arguments
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            IFS= read -r prompt || exit 3
            printf '%s\n' "$prompt" > prompt
            request='{"type":"control_request","request_id":"web-1","request":{"subtype":"can_use_tool","tool_name":"WebSearch","input":{"query":"Shanghai weather"}}}'
            printf '%s\n' "$request" "$request"
            IFS= read -r answer || exit 4
            printf '%s\n' "$answer" > reply
            printf '%s\n' '{"type":"result","result":"WebSearch was not authorized in an earlier message."}'
            # Keep the transport open until the host handles result and closes stdin.
            # Exiting on write races the host's flush against stdout EOF.
            if IFS= read -r extra; then printf '%s\n' "$extra" > extra-reply; fi
            """);
        var request = Request(ProviderDriverKind.Claude, launch, RuntimeMode.FullAccess) with { ResumeSessionId = "previous-session" };
        var events = await CollectAsync(new ClaudeCliDriver(), request, choice);
        var approval = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired).Approval!;
        Assert.Equal("WebSearch", approval.Tool);
        Assert.Contains("Shanghai weather", approval.Action);
        using var response = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "reply")));
        var reply = response.RootElement.GetProperty("response");
        Assert.Equal("web-1", reply.GetProperty("request_id").GetString());
        Assert.Equal(behavior, reply.GetProperty("response").GetProperty("behavior").GetString());
        Assert.False(File.Exists(Path.Combine(_root.FullName, "extra-reply")));
        if (choice == ProviderApprovalDecision.AllowOnce)
            Assert.Equal("Shanghai weather", reply.GetProperty("response").GetProperty("updatedInput").GetProperty("query").GetString());
        var args = await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "arguments"));
        Assert.Contains("--permission-prompt-tool=stdio", args);
        Assert.Contains("previous-session", args);
        Assert.DoesNotContain("--dangerously-skip-permissions", args);
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
    }

    [Theory]
    [InlineData(ProviderApprovalDecision.AllowOnce, "once-id")]
    [InlineData(ProviderApprovalDecision.Deny, "reject-id")]
    public async Task AcpConservesProviderOptionIdsAndRejectsForeignSessions(ProviderApprovalDecision choice, string optionId)
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await FakeProviderAsync("""
            #!/bin/sh
            IFS= read -r line || exit 2
            printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
            IFS= read -r line || exit 3
            printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"own-session"}}'
            IFS= read -r line || exit 4
            printf '%s\n' '{"jsonrpc":"2.0","id":3,"method":"session/request_permission","params":{"sessionId":"other","toolCall":{"title":"Other"},"options":[{"kind":"allow_once","optionId":"other-id"}]}}'
            IFS= read -r line || exit 5
            printf '%s\n' "$line" > foreign
            printf '%s\n' '{"jsonrpc":"2.0","id":11,"method":"session/request_permission","params":{"sessionId":"own-session","toolCall":{"title":"Read project file","kind":"read","rawInput":{"path":"README.md"}},"options":[{"kind":"allow_always","optionId":"persist-id"},{"kind":"allow_once","optionId":"once-id"},{"kind":"reject_once","optionId":"reject-id"}]}}'
            IFS= read -r line || exit 6
            printf '%s\n' "$line" > reply
            printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
            """);
        var request = Request(ProviderDriverKind.AcpRegistry, launch, RuntimeMode.Auto);
        var events = await CollectAsync(new AcpClientDriver(ProviderDriverKind.AcpRegistry), request, choice);
        var approval = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired).Approval!;
        Assert.Equal("Read project file", approval.Tool);
        Assert.Contains("README.md", approval.Action);
        Assert.Contains("\"outcome\":\"cancelled\"", await File.ReadAllTextAsync(Path.Combine(_root.FullName, "foreign")));
        var reply = await File.ReadAllTextAsync(Path.Combine(_root.FullName, "reply"));
        Assert.Contains("\"id\":11", reply);
        Assert.Contains($"\"optionId\":\"{optionId}\"", reply);
        Assert.DoesNotContain("persist-id", reply);
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
    }

    [Fact]
    public async Task AcpAppliesAdvertisedReasoningAndSpeedBeforeSendingThePrompt()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await FakeProviderAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
            IFS= read -r begin || exit 3
            printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"own-session","configOptions":[{"id":"custom-thought","category":"thought_level","type":"select","currentValue":"low","options":[{"value":"high"}]},{"id":"custom-speed","category":"speed","type":"select","currentValue":"normal","options":[{"value":"priority"}]}]}}'
            IFS= read -r effort || exit 4
            printf '%s\n' "$effort" > effort
            printf '%s\n' '{"jsonrpc":"2.0","id":6,"result":{}}'
            IFS= read -r speed || exit 5
            printf '%s\n' "$speed" > speed
            printf '%s\n' '{"jsonrpc":"2.0","id":7,"result":{}}'
            IFS= read -r prompt || exit 6
            printf '%s\n' "$prompt" > prompt
            printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
            """);
        var request = Request(ProviderDriverKind.AcpRegistry, launch, RuntimeMode.Auto);
        request = request with { Selection = request.Selection with { Effort = "high", ServiceTier = "priority" } };

        var events = await CollectAsync(new AcpClientDriver(ProviderDriverKind.AcpRegistry), request, ProviderApprovalDecision.Deny);

        Assert.Contains("\"configId\":\"custom-thought\",\"value\":\"high\"", await File.ReadAllTextAsync(Path.Combine(_root.FullName, "effort")));
        Assert.Contains("\"configId\":\"custom-speed\",\"value\":\"priority\"", await File.ReadAllTextAsync(Path.Combine(_root.FullName, "speed")));
        Assert.Contains("\"method\":\"session/prompt\"", await File.ReadAllTextAsync(Path.Combine(_root.FullName, "prompt")));
        Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
    }

    [Fact]
    public async Task CodexIgnoresForeignAndUnscopedResolutionsButHonorsMatchingThread()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await FakeProviderAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"id":1,"result":{}}'
            IFS= read -r initialized || exit 3
            IFS= read -r thread || exit 4
            printf '%s\n' '{"id":2,"result":{"thread":{"id":"active-thread"}}}'
            IFS= read -r turn || exit 5
            # Queue the requests and resolution frames before acknowledging turn/start.
            # This makes the notification observer process all resolutions before the UI can reply.
            printf '%s\n' '{"id":8,"method":"item/commandExecution/requestApproval","params":{"threadId":"active-thread","turnId":"active-turn","itemId":"already-resolved","command":"printf resolved"}}'
            printf '%s\n' '{"method":"serverRequest/resolved","params":{"threadId":"active-thread","requestId":8}}'
            printf '%s\n' '{"id":"active","method":"item/commandExecution/requestApproval","params":{"threadId":"active-thread","turnId":"active-turn","itemId":"pending","command":"printf pending"}}'
            printf '%s\n' '{"method":"serverRequest/resolved","params":{"threadId":"other-thread","requestId":"active"}}'
            printf '%s\n' '{"method":"serverRequest/resolved","params":{"requestId":"active"}}'
            printf '%s\n' '{"id":3,"result":{"turn":{"id":"active-turn"}}}'
            IFS= read -r answer || exit 6
            printf '%s\n' "$answer" > reply
            printf '%s\n' '{"method":"turn/completed","params":{"threadId":"active-thread","turn":{"id":"active-turn","status":"completed"}}}'
            if IFS= read -r extra; then printf '%s\n' "$extra" > extra-reply; fi
            """);
        var request = Request(ProviderDriverKind.Codex, launch, RuntimeMode.ApprovalRequired);
        var events = await CollectAsync(new CodexCliDriver(), request, ProviderApprovalDecision.Deny);

        var shown = Assert.Single(events, item => item.Kind == ProviderStreamEventKind.ApprovalRequired);
        Assert.Contains("printf pending", shown.Approval!.Action);
        Assert.Same(shown.Approval, Assert.Single(events, item => item.Kind == ProviderStreamEventKind.ApprovalResolved).Approval);
        using var response = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_root.FullName, "reply")));
        Assert.Equal("active", response.RootElement.GetProperty("id").GetString());
        Assert.Equal("decline", response.RootElement.GetProperty("result").GetProperty("decision").GetString());
        Assert.False(File.Exists(Path.Combine(_root.FullName, "extra-reply")));
        Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
    }

    [Fact]
    public async Task ApprovalExpiresWithoutAChoiceAndCannotBeReused()
    {
        var requests = new ProviderApprovals(CancellationToken.None, TimeSpan.Zero);
        var approval = requests.Begin("shared-id", "Shell", "list files")!;
        // A delayed UI click fails even if the transport has not awaited the request yet.
        Assert.False(approval.TryDecide(ProviderApprovalDecision.AllowOnce));
        Assert.Equal(ProviderApprovalDecision.Cancelled, await approval.WaitAsync());
        Assert.False(approval.TryDecide(ProviderApprovalDecision.AllowOnce));
        Assert.Null(requests.Begin("shared-id", "Shell", "a second invocation"));
    }

    [Fact]
    public async Task TransportReplayCannotReopenDenialAndEofCancelsAChosenButUnsentGrant()
    {
        using var raw = new FixtureStream();
        using var reader = new StreamReader(raw);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var output = new ProviderLineReader(reader, deadline.Token);

        raw.Write("same-request\nsame-request\nunsent-grant\n");
        Assert.Equal("same-request", await output.ReadAsync(deadline.Token));
        var denial = Assert.IsType<ProviderApproval>(output.Approvals.Begin("same-request", "Fixture", "First frame"));
        Assert.True(denial.TryDecide(ProviderApprovalDecision.Deny));
        Assert.False(denial.TryDecide(ProviderApprovalDecision.AllowOnce));

        Assert.Equal("same-request", await output.ReadAsync(deadline.Token));
        Assert.Null(output.Approvals.Begin("same-request", "Fixture", "Replayed frame"));
        Assert.Equal(ProviderApprovalDecision.Deny, await denial.WaitAsync());
        Assert.False(denial.TryDecide(ProviderApprovalDecision.AllowOnce));

        Assert.Equal("unsent-grant", await output.ReadAsync(deadline.Token));
        var grant = Assert.IsType<ProviderApproval>(output.Approvals.Begin("unsent-grant", "Fixture", "Second request"));
        Assert.True(grant.TryDecide(ProviderApprovalDecision.AllowOnce));
        raw.End();
        Assert.Null(await output.ReadAsync(deadline.Token)); // Ensures the EOF path has invalidated the transport.
        Assert.Equal(ProviderApprovalDecision.Cancelled, await grant.WaitAsync());
        Assert.False(output.Approvals.CanReply("unsent-grant"));
        Assert.False(grant.TryDecide(ProviderApprovalDecision.AllowOnce));
        Assert.Null(output.Approvals.Begin("same-request", "Fixture", "Frames after disconnect"));
    }

    [Fact]
    public async Task ApprovalCancellationCannotAuthorizeAnotherTurnWithTheSameWireId()
    {
        using var stopped = new CancellationTokenSource();
        var one = new ProviderApprovals(stopped.Token);
        var two = new ProviderApprovals(CancellationToken.None);
        var first = one.Begin("shared-id", "Shell", "first")!;
        var second = two.Begin("shared-id", "Shell", "second")!;
        Assert.NotEqual(first.Id, second.Id);
        stopped.Cancel();
        Assert.Equal(ProviderApprovalDecision.Cancelled, await first.WaitAsync());
        Assert.False(first.TryDecide(ProviderApprovalDecision.AllowOnce));
        Assert.True(second.TryDecide(ProviderApprovalDecision.Deny));
        Assert.False(second.TryDecide(ProviderApprovalDecision.AllowOnce));
        Assert.Equal(ProviderApprovalDecision.Deny, await second.WaitAsync());
    }

    [Fact]
    public async Task RemoteCancellationAndEofInvalidateAnUnsentGrant()
    {
        using var raw = new FixtureStream();
        using var reader = new StreamReader(raw);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var output = new ProviderLineReader(reader, deadline.Token);
        var explicitCancel = output.Approvals.Begin("cancel", "Shell", "first")!;
        var disconnect = output.Approvals.Begin("eof", "Shell", "second")!;
        Assert.True(explicitCancel.TryDecide(ProviderApprovalDecision.AllowOnce));
        output.Approvals.Cancel("cancel");
        Assert.Equal(ProviderApprovalDecision.Cancelled, await explicitCancel.WaitAsync());
        Assert.False(output.Approvals.CanReply("cancel"));
        raw.End();
        Assert.Null(await output.ReadAsync(deadline.Token));
        Assert.Equal(ProviderApprovalDecision.Cancelled, await disconnect.WaitAsync());
        Assert.False(disconnect.TryDecide(ProviderApprovalDecision.AllowOnce));
        Assert.False(output.Approvals.CanReply("eof"));
    }

    [Theory]
    [InlineData(ProviderApprovalDecision.AllowOnce, "once")]
    [InlineData(ProviderApprovalDecision.Deny, "reject")]
    public async Task OpenCodeReturnsAOneTimeDecisionToTheServerThatRaisedIt(ProviderApprovalDecision choice, string reply)
    {
        using var server = new OpenCodeFixture();
        using var client = new HttpClient(server);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = Request(ProviderDriverKind.OpenCode, null, RuntimeMode.Auto) with
        {
            Configuration = new(ServerUrl: "https://offline.invalid"),
            Selection = new("opencode", ProviderDriverKind.OpenCode, "fixture/model", "")
        };
        var events = new List<ProviderStreamEvent>();
        await foreach (var evt in OpenCodeServerTurn.ExecuteAsync(request, deadline.Token, client))
        {
            events.Add(evt);
            if (evt.Kind == ProviderStreamEventKind.ApprovalRequired)
                Assert.True(evt.Approval!.TryDecide(choice));
        }
        Assert.Equal($"{{\"reply\":\"{reply}\"}}", server.Reply);
        Assert.Equal("bash", Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired).Approval!.Tool);
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
    }

    [Theory]
    [InlineData("multiple", "{\"answers\":[[\"B\",\"A\"],[\"A\"]]}")]
    [InlineData("none", "{\"answers\":[[],[\"A\"]]}")]
    [InlineData("cancel", "{}")]
    [InlineData("malformed", "{}")]
    [InlineData("settled", null)]
    public async Task OpenCodeQuestionsOnlyRespondToTheLiveNativeRequest(string scenario, string? expected)
    {
        using var server = new OpenCodeQuestionFixture(scenario);
        using var client = new HttpClient(server);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var request = Request(ProviderDriverKind.OpenCode, null, RuntimeMode.Auto) with
        {
            Configuration = new(ServerUrl: "https://offline.invalid"),
            Selection = new("opencode", ProviderDriverKind.OpenCode, "fixture/model", "")
        };
        var events = new List<ProviderStreamEvent>();
        ProviderUserQuestion? pending = null;
        await foreach (var evt in OpenCodeServerTurn.ExecuteAsync(request, deadline.Token, client))
        {
            events.Add(evt);
            if (evt.Kind == ProviderStreamEventKind.UserQuestionRequired)
            {
                pending = Assert.IsType<ProviderUserQuestion>(evt.UserQuestion);
                Assert.Equal("question-native", pending.WireId);
                Assert.False(pending.SupportsAttachments);
                await using var privateContent = new MemoryStream("must not be shared"u8.ToArray());
                Assert.Null(await pending.ImportAttachmentAsync("0", "private.txt", privateContent, deadline.Token));

                Assert.True(pending.Questions[0].Multiple);
                Assert.False(pending.Questions[0].AllowsOther);
                Assert.False(pending.Questions[1].Multiple);
                Assert.False(pending.TryAnswer(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["0"] = ["A", "A"], ["1"] = ["A"]
                }));
                Assert.False(pending.TryAnswer(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["0"] = ["B"], ["1"] = ["A", "B"]
                }));
                Assert.False(pending.TryAnswer(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["0"] = ["unoffered"], ["1"] = ["A"]
                }));
                if (scenario == "settled") server.ExternalSettlement();
                else if (scenario == "cancel") Assert.True(pending.TryCancel());
                else Assert.True(pending.TryAnswer(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["1"] = ["A"], ["0"] = scenario == "none" ? [] : ["B", "A"]
                }));
            }
            if (evt.Kind == ProviderStreamEventKind.UserQuestionResolved)
            {
                Assert.NotNull(pending);
                Assert.False(pending.IsPending);
                Assert.False(pending.TryAnswer(new Dictionary<string, string> { ["0"] = "A", ["1"] = "A" }));
                if (scenario == "settled") server.Complete();
            }
        }
        Assert.Equal(expected, server.Reply);
        Assert.Equal(scenario is "malformed" ? 0 : 1, events.Count(e => e.Kind == ProviderStreamEventKind.UserQuestionRequired));
        if (scenario == "malformed") Assert.Contains(events, e => e.Kind == ProviderStreamEventKind.UserQuestionUnavailable);
        Assert.Contains(events, e => e.Kind == ProviderStreamEventKind.Completed);
    }

    [Fact]
    public async Task PiCanDeclineAProtocolConfirmation()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await FakeProviderAsync("""
            #!/bin/sh
            case "$*" in *'--model fixture/sample --thinking xhigh') ;; *) exit 4 ;; esac
            IFS= read -r line || exit 2
            case "$line" in *'"id":"1","type":"get_available_models"'*) ;; *) exit 4 ;; esac
            printf '%s\n' '{"id":"1","type":"response","command":"get_available_models","success":true,"data":{"models":[{"provider":"fixture","id":"sample"}]}}'
            IFS= read -r line || exit 2
            case "$line" in *'"id":"2","type":"get_state"'*) ;; *) exit 4 ;; esac
            printf '%s\n' '{"id":"2","type":"response","command":"get_state","success":true,"data":{"model":{"provider":"fixture","id":"sample"},"thinkingLevel":"xhigh"}}'
            IFS= read -r line || exit 2
            case "$line" in *'"type":"prompt"'*) ;; *) exit 4 ;; esac
            printf '%s\n' '{"type":"extension_ui_request","method":"confirm","id":"native-confirmation","title":"Allow Read?","message":"README.md"}'
            IFS= read -r line || exit 3
            printf '%s\n' "$line" > reply
            printf '%s\n' '{"type":"agent_end"}'
            """);
        var request = Request(ProviderDriverKind.Pi, launch, RuntimeMode.FullAccess);
        request = request with { Selection = request.Selection with { ModelId = "fixture/sample", Effort = "xhigh" } };
        var events = await CollectAsync(new ProviderRouter().Resolve(ProviderDriverKind.Pi)!, request, ProviderApprovalDecision.Deny);
        Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired);
        var reply = await File.ReadAllTextAsync(Path.Combine(_root.FullName, "reply"));
        Assert.Contains("\"id\":\"native-confirmation\"", reply);
        Assert.Contains("\"confirmed\":false", reply);
    }

    [Fact]
    public async Task MuseUsesTheOriginalRequirementAndOnlyTheOnceChoice()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await FakeProviderAsync("""
            #!/bin/sh
            IFS= read -r line || exit 2
            printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{}}'
            IFS= read -r line || exit 3
            IFS= read -r line || exit 4
            session=${line#*'"sessionId":"'}
            session=${session%%'"'*}
            printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"session":{"sessionId":"'"$session"'"}}}'
            IFS= read -r line || exit 5
            case "$line" in *'"reasoningEffort":"ultra"'*) ;; *) exit 7 ;; esac
            turn=${line#*'"commandId":"'}
            turn=${turn%%'"'*}
            printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"turnId":"'"$turn"'"}}'
            printf '%s\n' '{"jsonrpc":"2.0","method":"approval/requested","params":{"sessionId":"'"$session"'","turnId":"'"$turn"'","approvalId":"native-id","currentRequirementId":{"approvalId":"native-id","sourceIndex":7},"toolName":"Shell","rawArgs":"printf ready","availableChoices":[{"choiceId":"session-grant","decision":"approvedForSession","scope":"session"},{"choiceId":"one-time","decision":"approved","scope":"once"},{"choiceId":"deny","decision":"denied","scope":"once"}]}}'
            IFS= read -r line || exit 6
            printf '%s\n' "$line" > reply
            printf '%s\n' '{"jsonrpc":"2.0","id":4,"result":{}}'
            printf '%s\n' '{"jsonrpc":"2.0","method":"turn/completed","params":{"sessionId":"'"$session"'","turnId":"'"$turn"'","terminal":"completed"}}'
            """);
        var request = Request(ProviderDriverKind.Muse, launch, RuntimeMode.Auto) with
        { Selection = new("fixture", ProviderDriverKind.Muse, "default", "ultra") };
        var events = await CollectAsync(new ProviderRouter().Resolve(ProviderDriverKind.Muse)!, request, ProviderApprovalDecision.AllowOnce);
        Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired);
        var reply = await File.ReadAllTextAsync(Path.Combine(_root.FullName, "reply"));
        Assert.Contains("\"method\":\"approval/decide\"", reply);
        Assert.Contains("\"sourceIndex\":7", reply);
        Assert.Contains("\"choiceId\":\"one-time\"", reply);
    }

    [Fact]
    public void PlanningAlwaysUsesTheRestrictedNativeMode()
    {
        var request = Request(ProviderDriverKind.Codex, null, RuntimeMode.FullAccess) with { InteractionMode = InteractionMode.Plan, IsDelegated = true };
        Assert.Equal("read-only", CodexCliDriver.ResolvePolicy(request).SandboxMode);
        Assert.Contains("never", CodexCliDriver.ResolvePolicy(request).ApprovalFields);
        Assert.Equal("plan", ClaudeCliDriver.PermissionMode(request));
    }

    private ProviderTurnRequest Request(ProviderDriverKind driver, ProviderLaunch? launch, RuntimeMode runtime) =>
        new(_root.FullName, "Continue", new("fixture", driver, "default", ""), runtime, InteractionMode.Default, launch);

    private async Task<ProviderLaunch> FakeProviderAsync(string script)
    {
        var executable = Path.Combine(_root.FullName, "fixture-cli");
        await ExecutableFixture.WriteAsync(executable, script + "\n");
        return new(executable, [], new Dictionary<string, string>());
    }

    private static async Task<IReadOnlyList<ProviderStreamEvent>> CollectAsync(IStreamingProviderDriver driver,
        ProviderTurnRequest request, ProviderApprovalDecision choice)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<ProviderStreamEvent>();
        await foreach (var evt in driver.ExecuteTurnAsync(request, deadline.Token))
        {
            events.Add(evt);
            if (evt.Kind != ProviderStreamEventKind.ApprovalRequired) continue;
            Assert.True(evt.Approval!.TryDecide(choice));
            Assert.False(evt.Approval.TryDecide(choice));
        }
        return events;
    }

    public void Dispose() => _root.Delete(recursive: true);

    private sealed class OpenCodeFixture : HttpMessageHandler
    {
        private readonly FixtureStream _events = new();
        private readonly TaskCompletionSource _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Reply { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("offline.invalid", request.RequestUri!.Host);
            switch (request.RequestUri.AbsolutePath)
            {
                case "/session": return Json("{\"id\":\"own-session\"}");
                case "/event":
                    var content = new StreamContent(_events);
                    content.Headers.ContentType = new("Text/Event-Stream");
                    return new(HttpStatusCode.OK) { Content = content };
                case "/session/own-session/message":
                    _events.Write(
                        "data: {\"type\":\"permission.asked\",\"properties\":{\"sessionID\":\"other-session\",\"id\":\"other\",\"permission\":\"bash\"}}\n\n" +
                        "data: {\"type\":\"permission.asked\",\r\n" +
                        "data: \"properties\":{\"sessionID\":\"own-session\",\"id\":\"permission-1\",\"permission\":\"bash\",\"patterns\":[\"printf ready\"]}}\r\n\r\n");
                    await _decision.Task.WaitAsync(ct);
                    return Json("{\"parts\":[{\"type\":\"text\",\"text\":\"Done\"}]}");
                case "/permission/permission-1/reply":
                    Reply = await request.Content!.ReadAsStringAsync(ct);
                    _decision.TrySetResult();
                    return Json("true");
                case "/session/own-session/abort": return Json("true");
                default: throw new InvalidOperationException("Unexpected OpenCode route.");
            }
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private sealed class OpenCodeQuestionFixture(string scenario) : HttpMessageHandler
    {
        private readonly FixtureStream _events = new();
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Reply { get; private set; }

        public void ExternalSettlement() => Event("question.rejected", """{"sessionID":"own-session","requestID":"question-native"}""");

        public void Complete() => _done.TrySetResult();

        private void Event(string type, string body) =>
            _events.Write("data: {\"type\":\"" + type + "\",\"properties\":" + body + "}\n\n");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("offline.invalid", request.RequestUri!.Host);
            Assert.StartsWith("?directory=", request.RequestUri.Query);
            switch (request.RequestUri.AbsolutePath)
            {
                case "/session": return Json("""{"id":"own-session"}""");
                case "/event":
                    var content = new StreamContent(_events);
                    content.Headers.ContentType = new("text/event-stream");
                    return new(HttpStatusCode.OK) { Content = content };
                case "/session/own-session/message":
                    var questions = """
                        [{"header":"Same","question":"First","multiple":true,"custom":false,
                          "options":[{"label":"A","description":"First"},{"label":"B","description":"Second"}]},
                         {"header":"Same","question":"Second",
                          "options":[{"label":"A","description":"First"},{"label":"B","description":"Second"}]}]
                        """.Replace("\n", "").Replace("\r", "");
                    Event("question.asked", """{"id":"foreign","sessionID":"other-session","questions":[]}""");
                    if (scenario == "malformed") questions = questions.Replace("\"multiple\":true", "\"multiple\":\"yes\"");
                    var body = """{"sessionID":"own-session","id":"question-native","questions":""" + questions + "}";
                    Event("question.asked", body);
                    Event("question.asked", body); // Duplicate SSE must never create another card.
                    Event("question.rejected", """{"sessionID":"other-session","requestID":"question-native"}""");
                    await _done.Task.WaitAsync(ct);
                    return Json("""{"parts":[{"type":"text","text":"Done"}]}""");
                case "/question/question-native/reply" when scenario is "multiple" or "none":
                case "/question/question-native/reject" when scenario is "cancel" or "malformed":
                    Assert.Null(Reply);
                    Reply = await request.Content!.ReadAsStringAsync(ct);
                    Complete();
                    return Json("true");
                case "/session/own-session/abort": return Json("true");
                default: throw new InvalidOperationException("Unexpected OpenCode question route.");
            }
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private sealed class FixtureStream : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        private ReadOnlyMemory<byte> _current;
        public void Write(string data) => _chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(data));
        public void End() => _chunks.Writer.TryComplete();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            while (_current.IsEmpty)
            {
                if (!await _chunks.Reader.WaitToReadAsync(ct)) return 0;
                if (_chunks.Reader.TryRead(out var chunk)) _current = chunk;
            }
            var count = Math.Min(buffer.Length, _current.Length);
            _current[..count].CopyTo(buffer);
            _current = _current[count..];
            return count;
        }

        protected override void Dispose(bool disposing) { if (disposing) End(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
