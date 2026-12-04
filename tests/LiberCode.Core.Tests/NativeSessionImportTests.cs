using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativeSessionImportTests
{
    private static readonly DateTimeOffset Written = new(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CodexKeepsCanonicalUserEventAndOnlyDropsProvenResponseContextFromItsTurn()
    {
        var history = Parse(
            // The reused native turn ID on the far side of the assistant boundary
            // cannot prove this older prompt was only injected context.
            UserResponse("Keep the older question", new { turn_id = "shared-turn" }),
            Assistant("An older reply"),
            UserResponse("Generated context before the current prompt", new { turn_id = "shared-turn" }),
            Event("Keep the current question", "2026-08-24T10:05:00Z"),
            UserResponse("Keep the current question", new { turn_id = "shared-turn" }),
            UserResponse("Generated context after the current prompt", new { turn_id = "shared-turn" }),
            UserResponse("Keep a different manual question", new { turn_id = "different" }),
            Assistant("The current response"));

        Assert.Equal([
            ("user", "Keep the older question"), ("assistant", "An older reply"),
            ("user", "Keep the current question"), ("user", "Keep a different manual question"),
            ("assistant", "The current response")
        ], history.Messages.Select(message => (message.Role, message.Content)));
        Assert.Equal(DateTimeOffset.Parse("2026-08-24T10:05:00Z"), history.Messages[2].CreatedAt);
        Assert.Equal("Keep the older question", history.Candidate.Title);
    }

    [Fact]
    public void CodexCorruptMetadataAndNonvisualAssistantBoundaryDoNotDiscardRealPrompts()
    {
        var history = Parse(
            UserResponse("Keep an older prompt", new { turn_id = "shared-turn" }),
            Assistant(""),
            "{invalid JSON line",
            "[]",
            UserResponse("Keep a legacy prompt", new[] { "bad metadata" }),
            UserResponse("Keep a blank TURN ID prompt", new { turn_id = "  " }),
            UserResponse("Keep a non-string TURN ID prompt", new { turn_id = 8 }),
            UserResponse("Remove the matching text copy even without metadata", null),
            Event("Remove the matching text copy even without metadata", "2026-08-24T10:05:00Z"),
            UserResponse("Actual question", new { turn_id = "shared-turn" }),
            Event("Actual question", "2026-08-24T10:06:00Z"),
            Assistant("Reply"));

        Assert.Equal([
            "Keep an older prompt", "Keep a legacy prompt", "Keep a blank TURN ID prompt",
            "Keep a non-string TURN ID prompt", "Remove the matching text copy even without metadata",
            "Actual question", "Reply"
        ], history.Messages.Select(message => message.Content));
    }

    private static NativeSessionHistory Parse(params string[] contents)
    {
        var localFolder = Path.GetTempPath();
        var provider = new ProviderInstanceInfo("codex-fixture", ProviderDriverKind.Codex, "Codex", "", false, false, []);
        var first = JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = "sample-session", cwd = localFolder } });
        return Assert.IsType<NativeSessionHistory>(ProviderSetup.ParseNativeHistory(provider, "fixture.jsonl",
            string.Join('\n', [first, .. contents]), Written));
    }

    private static string Event(string text, string time) => JsonSerializer.Serialize(new
    {
        type = "event_msg", timestamp = time, payload = new { type = "user_message", message = text }
    });

    private static string UserResponse(string text, object? metadata) => JsonSerializer.Serialize(new
    {
        type = "response_item", payload = new
        {
            type = "message", role = "user", internal_chat_message_metadata_passthrough = metadata,
            content = new[] { new { type = "input_text", text } }
        }
    });

    private static string Assistant(string text) => JsonSerializer.Serialize(new
    {
        type = "response_item",
        payload = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } }
    });
}
