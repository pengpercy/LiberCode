using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public class AntigravityUsageLimitTests
{
    private const string NativeQuota = "RESOURCE_EXHAUSTED (code 429): Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 2m3s.";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 13, 8, 0, TimeSpan.Zero);

    [Fact]
    public void ExactNativeQuotaUsesRelativeDeadlineAndAbsoluteTimeTakesPriority()
    {
        Assert.Equal(Now.AddSeconds(123), AntigravityUsageLimit.ParseFailure(NativeQuota, false, Now)!.ResetAt);
        Assert.Equal(Now.AddMinutes(2), AntigravityUsageLimit.ParseFailure(
            """{"reason":"QUOTA_EXHAUSTED","quotaResetTimeStamp":"2026-12-06T21:10:00+08:00","quotaResetDelay":"7s"}""",
            false, Now)!.ResetAt);
        Assert.Equal(Now.AddSeconds(80.5), AntigravityUsageLimit.ParseFailure(
            """{"reason":"QUOTA_EXHAUSTED","quotaResetTimeStamp":"bad","quotaResetDelay":"1m20.5s","retryDelay":"7s"}""",
            false, Now)!.ResetAt);
        Assert.Null(AntigravityUsageLimit.ParseFailure("quotaResetDelay:60s", false, Now));
        Assert.Null(AntigravityUsageLimit.ParseFailure("RESOURCE_EXHAUSTED (code 429): temporary rate limit; retryDelay:2s", false, Now));
        Assert.Null(AntigravityUsageLimit.ParseFailure("reason:QUOTA_EXHAUSTED quotaResetDelay:4mBAD", false, Now)!.ResetAt);
        Assert.Null(AntigravityUsageLimit.ReadTerminal(ProviderDriverKind.AcpRegistry, "refusal", null, Now));
        Assert.Null(AntigravityUsageLimit.ReadTerminal(ProviderDriverKind.Antigravity, "refusal", null, Now)!.ResetAt);
        Assert.Null(AntigravityUsageLimit.ReadTerminal(ProviderDriverKind.Antigravity, "cancelled", null, Now));
    }

    [Theory]
    [InlineData("stale", false)]
    [InlineData("other-session", false)]
    [InlineData("last-step-success", false)]
    [InlineData("new-log", true)]
    [InlineData("appended", true)]
    public void OnlyNewestErrorFromCurrentSessionCanOverrideSuccess(string variant, bool blocked)
    {
        var dir = Directory.CreateTempSubdirectory("libercode-antigravity-step-");
        try
        {
            var launch = Launch(dir.FullName);
            var file = Database(dir.FullName);
            if (variant != "new-log") WriteStep(file, 17, NativeQuota);
            using var watcher = AntigravityUsageLimit.Watch(ProviderDriverKind.Antigravity, launch, "active");
            Assert.NotNull(watcher);
            switch (variant)
            {
                case "other-session": WriteStep(Database(dir.FullName, "another"), 17, NativeQuota); break;
                case "last-step-success":
                    WriteStep(file, 17, NativeQuota);
                    WriteStep(file, 15, "valid answer");
                    break;
                case "new-log" or "appended": WriteStep(file, 17, NativeQuota); break;
            }
            var result = AntigravityUsageLimit.ReadTerminal(ProviderDriverKind.Antigravity, "end_turn", watcher, Now);
            Assert.Equal(blocked, result is not null);
            if (blocked) Assert.Equal(Now.AddSeconds(123), result!.ResetAt);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void ForeignLinksAndTraversalAreNotRead()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("libercode-antigravity-link-");
        try
        {
            var file = Database(dir.FullName);
            var foreign = Path.Combine(dir.FullName, "other.db");
            WriteStep(foreign, 17, NativeQuota);
            using var watcher = AntigravityUsageLimit.Watch(ProviderDriverKind.Antigravity, Launch(dir.FullName), "active");
            File.CreateSymbolicLink(file, foreign);
            Assert.Null(AntigravityUsageLimit.ReadTerminal(ProviderDriverKind.Antigravity, "end_turn", watcher, Now));
            Assert.Null(AntigravityUsageLimit.Watch(ProviderDriverKind.Antigravity, Launch(dir.FullName), "../other"));
            Assert.Null(AntigravityUsageLimit.Watch(ProviderDriverKind.Antigravity, Launch(dir.FullName), "active"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("valid", true, true)]
    [InlineData("valid", true, false)]
    [InlineData("contradictory-id", false, false)]
    [InlineData("busy", false, false)]
    [InlineData("unsupported", false, false)]
    [InlineData("rpc-error", false, false)]
    public async Task ManagedAcpUsesExactResumeAndOnlyNativeEndTurnEvidence(string handshake, bool promptSent, bool nativeEvidence)
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("libercode-antigravity-turn-");
        try
        {
            var path = Path.Combine(dir.FullName, "acp");
            await File.WriteAllTextAsync(path, """
                IFS= read -r init || exit 1
                if [ __HANDSHAKE__ = unsupported ]; then
                    printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"agentCapabilities":{"loadSession":true}}}'
                else
                    printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"agentCapabilities":{"sessionCapabilities":{"resume":{}}}}}'
                fi
                IFS= read -r session || exit 2
                printf '%s\n' "$session" > session.json
                case __HANDSHAKE__ in
                    contradictory-id) printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"wrong"}}' ;;
                    busy) printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"active","update":{"sessionUpdate":"state_update","state":"running"}}}'
                        printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{}}' ;;
                    rpc-error) printf '%s\n' '{"jsonrpc":"2.0","id":2,"error":{"code":-32002,"message":"not found"}}' ;;
                    *) printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"foreign","update":{"sessionUpdate":"state_update","state":"running"}}}'
                        printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"modes":{"currentModeId":"default","availableModes":[{"id":"default"}]}}}' ;;
                esac
                IFS= read -r prompt || exit 3
                printf '%s\n' "$prompt" > prompt.json
                printf '%s\n' '{"jsonrpc":"2.0","id":99,"error":{"message":"foreign RPC error"}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"foreign","update":{"sessionUpdate":"agent_message_chunk","content":{"text":"foreign"}}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"active","update":{"sessionUpdate":"agent_message_chunk","content":{"text":"__QUOTA__"}}}}'
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """.Replace("__HANDSHAKE__", handshake, StringComparison.Ordinal)
                .Replace("__QUOTA__", NativeQuota, StringComparison.Ordinal) + "\n");
            var db = Database(dir.FullName);
            var request = new ProviderTurnRequest(dir.FullName, "Continue where you left off.",
                new("agy", ProviderDriverKind.Antigravity, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                Launch(dir.FullName), ResumeSessionId: "active");
            var events = new List<ProviderStreamEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await foreach (var evt in new AcpClientDriver().ExecuteTurnAsync(request, timeout.Token))
            {
                events.Add(evt);
                if (evt.Kind == ProviderStreamEventKind.TextDelta && nativeEvidence) WriteStep(db, 17, NativeQuota);
            }
            Assert.Equal(promptSent, File.Exists(Path.Combine(dir.FullName, "prompt.json")));
            Assert.Equal(handshake != "unsupported", File.Exists(Path.Combine(dir.FullName, "session.json")));
            if (handshake != "unsupported")
            {
                using var session = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir.FullName, "session.json")));
                Assert.Equal("session/resume", session.RootElement.GetProperty("method").GetString());
                Assert.Equal("active", session.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            }
            if (!promptSent)
            {
                Assert.Equal(ProviderStreamEventKind.Error, events[^1].Kind);
                Assert.DoesNotContain(events, e => e.Kind == ProviderStreamEventKind.SessionIdentity);
                return;
            }
            Assert.Equal("active", Assert.Single(events, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text);
            Assert.Equal(NativeQuota, Assert.Single(events, e => e.Kind == ProviderStreamEventKind.TextDelta).Text);
            Assert.Equal(nativeEvidence ? ProviderStreamEventKind.Error : ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.Equal(nativeEvidence, events[^1].UsageLimit?.ResetAt is not null);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static ProviderLaunch Launch(string root) => new("/bin/sh",
        ["acp", "--gemini-dir", root, "--app-data-dir", "antigravity-acp"],
        new Dictionary<string, string> { ["GEMINI_HOME"] = root, ["AGY_ACP_FORCE_FILE_STORAGE"] = "1" });

    private static string Database(string root, string sessionId = "active")
    {
        var dir = Path.Combine(root, "antigravity-acp", "conversations");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, sessionId + ".db");
    }

    private static void WriteStep(string file, int step, string raw)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS steps(idx INTEGER PRIMARY KEY, step_type INTEGER, step_payload BLOB);
            INSERT INTO steps(step_type, step_payload) VALUES ($type, $payload);
            """;
        command.Parameters.AddWithValue("$type", step);
        command.Parameters.AddWithValue("$payload", Encoding.UTF8.GetBytes(raw));
        command.ExecuteNonQuery();
    }
}
