using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexAutoReviewActivityTests
{
    [Fact]
    public async Task CompletedDeniedCommandShowsOnlyItsOwnReviewReason()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-codex-auto-review-");
        try
        {
            var path = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "codex-fixture"), """
                #!/bin/sh
                while IFS= read -r line; do
                  id=${line#*\"id\":}; id=${id%%,*}
                  case "$line" in
                    *'"method":"initialize"'*) printf '{"id":%s,"result":{"userAgent":"fixture/0.156.1"}}\n' "$id" ;;
                    *'"method":"thread/start"'*) printf '{"id":%s,"result":{"thread":{"id":"review-fixture"}}}\n' "$id" ;;
                    *'"method":"turn/start"'*)
                      printf '{"id":%s,"result":{"turn":{"id":"turn-fixture"}}}\n' "$id"
                      cat <<'NDJSON'
                {"method":"item/started","params":{"threadId":"review-fixture","turnId":"turn-fixture","item":{"type":"commandExecution","id":"declined","command":"display-only fixture","status":"inProgress"}}}
                {"method":"item/started","params":{"threadId":"review-fixture","turnId":"turn-fixture","item":{"type":"commandExecution","id":"ok","command":"second display-only fixture","status":"inProgress"}}}
                {"method":"item/autoApprovalReview/completed","params":{"threadId":"review-fixture","turnId":"previous-turn","reviewId":"stale","targetItemId":"declined","review":{"status":"denied","rationale":"Wrong turn."}}}
                {"method":"item/autoApprovalReview/completed","params":{"threadId":"wrong-thread","turnId":"turn-fixture","reviewId":"foreign","targetItemId":"declined","review":{"status":"denied","rationale":"Wrong thread."}}}
                {"method":"item/autoApprovalReview/completed","params":{"threadId":"review-fixture","turnId":"turn-fixture","reviewId":"review","targetItemId":"declined","review":{"status":"denied","rationale":"The fixture was not approved."}}}
                {"method":"item/autoApprovalReview/completed","params":{"threadId":"review-fixture","turnId":"turn-fixture","reviewId":"review","targetItemId":"declined","review":{"status":"denied","rationale":"Conflicting replay."}}}
                {"method":"item/completed","params":{"threadId":"review-fixture","turnId":"turn-fixture","item":{"type":"commandExecution","id":"ok","command":"second display-only fixture","status":"completed"}}}
                {"method":"item/completed","params":{"threadId":"review-fixture","turnId":"turn-fixture","item":{"type":"commandExecution","id":"declined","command":"display-only fixture","status":"declined"}}}
                {"method":"turn/completed","params":{"threadId":"review-fixture","turn":{"id":"turn-fixture","status":"completed"}}}
                NDJSON
                      ;;
                  esac
                done
                """);
            using var driver = new CodexCliDriver();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var request = new ProviderTurnRequest(root.FullName, "Display a fixture result.",
                new("fixture", ProviderDriverKind.Codex, "fixture-model", ""),
                RuntimeMode.ApprovalRequired, InteractionMode.Default,
                new(path, [], new Dictionary<string, string> { ["CODEX_HOME"] = root.FullName }),
                new(BinaryPath: path, HomePath: root.FullName));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var received = new List<ProviderStreamEvent>();
                await foreach (var evt in driver.ExecuteTurnAsync(request, timeout.Token)) received.Add(evt);
                return received;
            });
            Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
            Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired);
            var items = events.Where(evt => evt.Kind == ProviderStreamEventKind.ToolCallCompleted).ToArray();
            Assert.Equal(2, items.Length);
            var ok = Assert.Single(items, evt => evt.ActivityId == "ok");
            Assert.Null(ok.Detail);
            Assert.False(ok.ToolFailed);
            var declined = Assert.Single(items, evt => evt.ActivityId == "declined");
            Assert.True(declined.ToolFailed && declined.Detail?.Contains("The fixture was not approved.", StringComparison.Ordinal) == true,
                "A declined Codex command must carry its own Auto-review reason.");
            Assert.Equal(ActivityKind.Command, declined.Activity);
        }
        finally { root.Delete(recursive: true); }
    }
}
