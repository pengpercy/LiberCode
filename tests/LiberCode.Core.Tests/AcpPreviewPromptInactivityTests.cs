using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpPreviewPromptInactivityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OnlyOwnedProgressExtendsTheDeadlineAndNextExplicitTurnCanResume(bool tryConcurrentPrompt, bool hostSleep)
    {
        if (OperatingSystem.IsWindows()) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-acp-inactivity-fixture-");
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        Task<List<ProviderStreamEvent>>? first = null;
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(fixture.FullName, "fixture"), """
                #!/bin/sh
                printf '%s\n' launched >> runtime.launches
                IFS= read -r initialize || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                IFS= read -r session || exit 3
                update() { printf '%s\n' "{\"jsonrpc\":\"2.0\",\"method\":\"session/update\",\"params\":{\"sessionId\":\"$1\",\"update\":$2}}"; }
                if [ -f first.prompt ]; then
                    update 'fixture-session' '{"sessionUpdate":"state_update","state":"idle"}'
                    printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{}}'
                    printf '%s\n' "$session" > second.session
                    IFS= read -r prompt || exit 4
                    printf '%s\n' "$prompt" > second.prompt
                    printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"second"}}'
                    update 'fixture-session' '{"sessionUpdate":"user_message","messageId":"second"}'
                    update 'fixture-session' '{"sessionUpdate":"state_update","state":"running"}'
                    update 'fixture-session' '{"sessionUpdate":"agent_message_chunk","messageId":"answer","content":{"type":"text","text":"resumed"}}'
                    update 'fixture-session' '{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}'
                    exit 0
                fi
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                printf '%s\n' "$session" > first.session
                IFS= read -r prompt || exit 4
                printf '%s\n' "$prompt" > first.prompt
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"first"}}'
                update 'fixture-session' '{"sessionUpdate":"user_message","messageId":"first"}'
                update 'fixture-session' '{"sessionUpdate":"state_update","state":"running"}'
                while [ ! -f progress ]; do sleep 0.01; done
                update 'fixture-session' '{"sessionUpdate":"agent_thought_chunk","messageId":"thinking","content":{"type":"text","text":"still working"}}'
                printf '%s\n' '{"jsonrpc":"2.0","id":70,"method":"fixture/barrier"}'
                IFS= read -r barrier || exit 5
                printf '%s\n' "$barrier" > progress.read
                while [ ! -f unrelated ]; do sleep 0.01; done
                update 'foreign-session' '{"sessionUpdate":"agent_thought_chunk","messageId":"foreign","content":{"type":"text","text":"not our progress"}}'
                update 'fixture-session' '{"sessionUpdate":"available_commands_update","availableCommands":[]}'
                printf '%s\n' '{"jsonrpc":"2.0","id":71,"method":"fixture/barrier"}'
                IFS= read -r barrier || exit 6
                printf '%s\n' "$barrier" > unrelated.read
                if IFS= read -r extra; then printf '%s\n' "$extra" > first.extra; fi
                """);
            var driver = new AcpClientDriver(ProviderDriverKind.AcpRegistry);
            var clock = new PromptClock();
            // Test-only changes must compile against the old driver. The old transport
            // still runs the same fixture; its real absence of the timer is observed.
            typeof(AcpClientDriver).GetProperty("PreviewPromptTimeProvider", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(driver, clock);
            if (hostSleep)
                typeof(AcpClientDriver).GetProperty("PreviewPromptAwakeNow", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.SetValue(driver, (Func<TimeSpan>)(() => clock.AwakeElapsed));

            first = CollectAsync("first input", null);
            await WaitForFileAsync("first.prompt");
            // If there is no watchdog at all, exercise both barrier paths before
            // failing the explicit deadline assertion instead of hanging the suite.
            if (clock.HasTimer) Assert.Equal(TimeSpan.FromMinutes(15), await clock.NextArmAsync(safety.Token));
            clock.Advance(TimeSpan.FromMinutes(10));
            Touch("progress");
            await WaitForFileAsync("progress.read");
            if (hostSleep)
            {
                Assert.Equal(TimeSpan.FromMinutes(15), await clock.NextArmAsync(safety.Token));
                while (clock.TryReadArm(out _)) { } // Discard arms issued before the wire barrier.
                clock.Advance(TimeSpan.FromHours(2), hostSleep: true);
                Assert.True(clock.DeadlineFired, "the host timer called back on wake");
                Assert.True(clock.TryReadArm(out var remaining) && remaining == TimeSpan.FromMinutes(15),
                    "waking the scheduler must re-arm the full owned awake budget instead of ending the live ACP prompt");
                Assert.False(first.IsCompleted);
                clock.ClearFiredObservation();
            }
            clock.Advance(TimeSpan.FromMinutes(5));
            Assert.False(first.IsCompleted);
            Assert.False(clock.DeadlineFired);
            Touch("unrelated");
            await WaitForFileAsync("unrelated.read");
            clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1));
            Assert.False(first.IsCompleted);
            Assert.False(clock.DeadlineFired);
            if (tryConcurrentPrompt)
            {
                var overlap = await CollectAsync("must not send", "fixture-session");
                var refusal = Assert.Single(overlap);
                Assert.Equal(ProviderStreamEventKind.Error, refusal.Kind);
                Assert.Contains("仍在处理", refusal.Text);
                Assert.False(File.Exists(Path.Combine(fixture.FullName, "second.prompt")));
            }
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.True(clock.DeadlineFired, "The scoped ACP prompt must stop at the inactivity deadline.");
            var timeoutEvents = await first.WaitAsync(safety.Token);
            Assert.DoesNotContain(timeoutEvents, item => item.Kind == ProviderStreamEventKind.Completed);
            var timeout = Assert.Single(timeoutEvents, item => item.Kind == ProviderStreamEventKind.Error);
            Assert.Contains("15 分钟", timeout.Text);
            Assert.Contains("不会自动重发", timeout.Text);
            Assert.DoesNotContain(timeoutEvents, item => item.Text == "not our progress");
            Assert.False(File.Exists(Path.Combine(fixture.FullName, "first.extra")));

            var next = await CollectAsync("explicit follow-up", "fixture-session");
            var completed = Assert.Single(next, item => item.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            Assert.Equal(ProviderStreamEventKind.Completed, completed.Kind);
            Assert.Contains(next, item => item.Kind == ProviderStreamEventKind.TextDelta && item.Text == "resumed");
            using var session = Read("second.session");
            Assert.Equal("session/resume", session.RootElement.GetProperty("method").GetString());
            Assert.Equal("fixture-session", session.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            using var firstPrompt = Read("first.prompt");
            using var secondPrompt = Read("second.prompt");
            Assert.Equal("first input", Prompt(firstPrompt));
            Assert.Equal("explicit follow-up", Prompt(secondPrompt));
            Assert.Equal(new[] { "launched", "launched" },
                await File.ReadAllLinesAsync(Path.Combine(fixture.FullName, "runtime.launches"), safety.Token));

            static string? Prompt(JsonDocument wire) => wire.RootElement.GetProperty("params").GetProperty("prompt")[0].GetProperty("text").GetString();
            JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.FullName, name)));
            void Touch(string name) => File.WriteAllText(Path.Combine(fixture.FullName, name), "");
            async Task WaitForFileAsync(string name)
            {
                while (!File.Exists(Path.Combine(fixture.FullName, name))) await Task.Delay(10, safety.Token);
            }

            async Task<List<ProviderStreamEvent>> CollectAsync(string prompt, string? resume)
            {
                var request = new ProviderTurnRequest(fixture.FullName, prompt,
                    new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                    new(executable, [], new Dictionary<string, string>()), new(AcpV2Preview: true), ResumeSessionId: resume,
                    ConversationOwnerId: "fixture-owner");
                var items = new List<ProviderStreamEvent>();
                await foreach (var item in driver.ExecuteTurnAsync(request, safety.Token)) items.Add(item);
                return items;
            }
        }
        finally
        {
            await safety.CancelAsync();
            if (first is not null)
            {
                try { await first; }
                catch (OperationCanceledException) when (safety.IsCancellationRequested) { }
            }
            fixture.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("exact", true, true)]
    [InlineData("wrong-code", false, false)]
    [InlineData("already-acked", false, false)]
    [InlineData("revoked", true, false)]
    public async Task ExplicitResumedAcpFollowUpRetriesOnlyOneConfirmedBusyRefusal(string mode, bool expectsTimer, bool expectsRetry)
    {
        if (OperatingSystem.IsWindows()) return;
        const string native = "fixture-session", firstText = "complete the first fixture turn",
            followUpText = "the original explicit follow-up, unchanged";
        var root = Directory.CreateTempSubdirectory("libercode-acp-busy-retry-");
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<List<ProviderStreamEvent>>? followUp = null;

        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture"), """
                #!/bin/sh
                IFS= read -r initialize || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                IFS= read -r session || exit 12
                update() {
                  printf '%s\n' "{\"jsonrpc\":\"2.0\",\"method\":\"session/update\",\"params\":{\"sessionId\":\"fixture-session\",\"update\":$1}}"
                }
                complete() {
                  printf '{"jsonrpc":"2.0","id":%s,"result":{"messageId":"%s"}}\n' "$1" "$2"
                  update "{\"sessionUpdate\":\"user_message\",\"messageId\":\"$2\"}"
                  update '{"sessionUpdate":"state_update","state":"running"}'
                  update '{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}'
                }
                if [ ! -f first.prompt ]; then
                  printf '%s\n' "$session" > first.session
                  printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                  IFS= read -r first || exit 13
                  printf '%s\n' "$first" > first.prompt
                  complete 3 first-message
                  exit 0
                fi
                printf '%s\n' "$session" > followup.session
                update '{"sessionUpdate":"state_update","state":"idle"}'
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                IFS= read -r followup || exit 14
                printf '%s\n' "$followup" > followup.pending
                mv followup.pending followup.prompt
                if [ "$FIXTURE_BUSY_MODE" = already-acked ]; then
                  printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"already-accepted"}}'
                fi
                code=-32603
                if [ "$FIXTURE_BUSY_MODE" = wrong-code ]; then code=-32000; fi
                printf '{"jsonrpc":"2.0","id":3,"error":{"code":%s,"message":"Agent is already processing. Use steer() or followUp() to queue messages, or wait for completion."}}\n' "$code"
                if IFS= read -r retried; then
                  case "$retried" in
                    *'"method":"session/prompt"'*)
                      printf '%s\n' "$retried" > retried.prompt
                      complete 7 followup-message ;;
                    *) printf '%s\n' "$retried" > non-prompt.after-refusal ;;
                  esac
                fi
                """);

            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var driver = new AcpClientDriver(ProviderDriverKind.AcpRegistry);
            var retryClock = new PromptClock();
            typeof(AcpClientDriver).GetProperty("PreviewBusyRetryTimeProvider", hidden)?.SetValue(driver, retryClock);
            var ownerStillAuthorized = 1;
            Func<bool> authorize = () => Volatile.Read(ref ownerStillAuthorized) == 1;

            var first = await CollectAsync(firstText, null);
            Assert.Single(first, evt => evt.Kind == ProviderStreamEventKind.Completed);
            Assert.DoesNotContain(first, evt => evt.Kind == ProviderStreamEventKind.Error);
            using var firstSession = Read("first.session");
            Assert.Equal("session/new", firstSession.RootElement.GetProperty("method").GetString());
            using var firstPrompt = Read("first.prompt");
            var firstSent = AssertPrompt(firstPrompt.RootElement, 3, firstText);

            followUp = CollectAsync(followUpText, native);
            while (!File.Exists(Path.Combine(root.FullName, "followup.prompt")))
            {
                if (followUp.IsCompleted)
                    Assert.True(File.Exists(Path.Combine(root.FullName, "followup.prompt")),
                        "the original second prompt must reach the exact resumed native session");
                await Task.Delay(10, safety.Token);
            }
            using var resumed = Read("followup.session");
            Assert.Equal("session/resume", resumed.RootElement.GetProperty("method").GetString());
            Assert.Equal(native, resumed.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            using var originalFollowUp = Read("followup.prompt");
            var retainedKey = AssertPrompt(originalFollowUp.RootElement, 3, followUpText);
            Assert.NotEqual(firstSent, retainedKey);

            if (expectsTimer)
            {
                var armed = retryClock.NextArmAsync(safety.Token).AsTask();
                var observed = await Task.WhenAny(armed, followUp);
                Assert.True(ReferenceEquals(armed, observed),
                    "the exact native busy refusal must arm the one-minute follow-up retry instead of settling as an error");
                Assert.Equal(TimeSpan.FromMinutes(1), await armed);
                if (mode == "revoked") Volatile.Write(ref ownerStillAuthorized, 0);
                retryClock.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromMilliseconds(1));
                Assert.False(retryClock.DeadlineFired);
                Assert.False(followUp.IsCompleted);
                Assert.False(File.Exists(Path.Combine(root.FullName, "retried.prompt")));
                retryClock.Advance(TimeSpan.FromMilliseconds(1));
                Assert.True(retryClock.DeadlineFired);
            }

            var terminal = await followUp;
            if (expectsRetry)
            {
                Assert.Single(terminal, evt => evt.Kind == ProviderStreamEventKind.Completed);
                Assert.DoesNotContain(terminal, evt => evt.Kind == ProviderStreamEventKind.Error);
                using var secondWrite = Read("retried.prompt");
                Assert.Equal(retainedKey, AssertPrompt(secondWrite.RootElement, 7, followUpText));
            }
            else
            {
                Assert.Single(terminal, evt => evt.Kind == ProviderStreamEventKind.Error);
                Assert.DoesNotContain(terminal, evt => evt.Kind == ProviderStreamEventKind.Completed);
                Assert.False(File.Exists(Path.Combine(root.FullName, "retried.prompt")));
            }
            Assert.False(retryClock.TryReadArm(out _));

            async Task<List<ProviderStreamEvent>> CollectAsync(string text, string? resume)
            {
                var request = new ProviderTurnRequest(root.FullName, text,
                    new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                    new(executable, [], new Dictionary<string, string> { ["FIXTURE_BUSY_MODE"] = mode }),
                    new(AcpV2Preview: true), ResumeSessionId: resume, ConversationOwnerId: "fixture-owner")
                    { RequireExactResume = resume is not null };
                if (resume is not null) typeof(ProviderTurnRequest).GetProperty("ConfirmManualAcpBusyRetry")?.SetValue(request, authorize);
                var events = new List<ProviderStreamEvent>();
                await foreach (var evt in driver.ExecuteTurnAsync(request, safety.Token)) events.Add(evt);
                return events;
            }
            JsonDocument Read(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, file)));
            static string AssertPrompt(JsonElement frame, int expectedId, string text)
            {
                Assert.Equal(expectedId, frame.GetProperty("id").GetInt32());
                Assert.Equal("session/prompt", frame.GetProperty("method").GetString());
                var args = frame.GetProperty("params");
                Assert.Equal("fixture-session", args.GetProperty("sessionId").GetString());
                var item = Assert.Single(args.GetProperty("prompt").EnumerateArray());
                Assert.Equal("text", item.GetProperty("type").GetString());
                Assert.Equal(text, item.GetProperty("text").GetString());
                var key = args.GetProperty("idempotencyKey").GetString();
                Assert.True(Guid.TryParse(key, out _));
                return key!;
            }
        }
        finally
        {
            await safety.CancelAsync();
            if (followUp is not null)
            {
                try { await followUp; }
                catch (OperationCanceledException) when (safety.IsCancellationRequested) { }
            }
            root.Delete(recursive: true);
        }
    }

    private sealed class PromptClock : TimeProvider
    {
        private readonly object _gate = new();
        private readonly Channel<TimeSpan> _arms = Channel.CreateUnbounded<TimeSpan>();
        private TimeSpan _elapsed;
        private TimeSpan _awakeElapsed;
        public TimeSpan AwakeElapsed { get { lock (_gate) return _awakeElapsed; } }
        public bool TryReadArm(out TimeSpan due) => _arms.Reader.TryRead(out due);
        public void ClearFiredObservation() => DeadlineFired = false;
        private ManualTimer? _timer;
        public bool HasTimer { get { lock (_gate) return _timer is not null; } }
        public bool DeadlineFired { get; private set; }
        public ValueTask<TimeSpan> NextArmAsync(CancellationToken ct) => _arms.Reader.ReadAsync(ct);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (_gate) return _elapsed.Ticks; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_gate)
            {
                Assert.Null(_timer);
                _timer = new(this, callback, state);
                _timer.Change(dueTime, period);
                return _timer;
            }
        }

        public void Advance(TimeSpan amount, bool hostSleep = false)
        {
            ManualTimer? fired = null;
            lock (_gate)
            {
                _elapsed += amount;
                if (!hostSleep) _awakeElapsed += amount;
                if (_timer?.Due is { } due && due <= _elapsed)
                {
                    fired = _timer;
                    fired.Due = null;
                    DeadlineFired = true;
                }
            }
            fired?.Fire();
        }

        private sealed class ManualTimer(PromptClock clock, TimerCallback callback, object? state) : ITimer
        {
            public TimeSpan? Due { get; set; }
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                lock (clock._gate)
                {
                    if (clock._timer != this) return false;
                    Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._elapsed + dueTime;
                    if (Due.HasValue) clock._arms.Writer.TryWrite(dueTime);
                    return true;
                }
            }
            public void Dispose()
            {
                lock (clock._gate)
                    if (clock._timer == this) clock._timer = null;
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
