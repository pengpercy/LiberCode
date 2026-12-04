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

    [Theory]
    [InlineData(ProviderDriverKind.Claude, "projects")]
    [InlineData(ProviderDriverKind.Pi, "sessions")]
    public async Task NativeScanAndReadUseFilenameOnlyWhenTranscriptIdIsMissing(
        ProviderDriverKind driver, string root)
    {
        var home = Directory.CreateTempSubdirectory("libercode-native-fixture-");
        try
        {
            var logs = home.CreateSubdirectory(root).CreateSubdirectory("project");
            var provider = new ProviderInstanceInfo("fixture", driver, "Test", "", false, false, [],
                new ProviderConfiguration(HomePath: home.FullName));
            string Header(string id) => driver == ProviderDriverKind.Claude
                ? JsonSerializer.Serialize(new
                {
                    type = "user", sessionId = id, cwd = home.FullName,
                    message = new { role = "user", content = "Question" }
                })
                : JsonSerializer.Serialize(new { type = "session", id, cwd = home.FullName });
            var prompt = driver == ProviderDriverKind.Claude ? "{corrupt"
                : """{"type":"message","id":"question","message":{"role":"user","content":"Question"}}""";
            await File.WriteAllLinesAsync(Path.Combine(logs.FullName, "filename-id.jsonl"), [Header(" "), prompt]);
            await File.WriteAllLinesAsync(Path.Combine(logs.FullName, "not-the-native-id.jsonl"), [Header("  native-id  "), prompt]);
            await File.WriteAllLinesAsync(Path.Combine(logs.FullName, "no-conversation.jsonl"),
                [JsonSerializer.Serialize(new { type = "session", cwd = home.FullName }), "{corrupt"]);

            var setup = new ProviderSetup(home.FullName);
            var candidates = await setup.ScanNativeSessionsAsync(provider, CancellationToken.None);
            Assert.Equal(new[] { "filename-id", "native-id" },
                candidates.Select(candidate => candidate.Id).OrderBy(id => id, StringComparer.Ordinal));
            foreach (var candidate in candidates)
            {
                var history = await setup.ReadNativeSessionAsync(candidate, CancellationToken.None);
                Assert.Equal(candidate.Id, history.Candidate.Id);
                Assert.Equal(home.FullName, history.Candidate.Folder);
                Assert.Equal("Question", Assert.Single(history.Messages).Content);
            }
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    [Fact]
    public void CodexDoesNotTreatRolloutFilenameAsTheSessionId()
    {
        var provider = new ProviderInstanceInfo("codex-fixture", ProviderDriverKind.Codex, "Codex", "", false, false, []);
        var metadata = JsonSerializer.Serialize(new { type = "session_meta", payload = new { cwd = Path.GetTempPath() } });
        Assert.Null(ProviderSetup.ParseNativeHistory(provider, "rollout-2026-08-24-id.jsonl",
            string.Join('\n', metadata, Event("Question", "2026-08-24T10:00:00Z")), Written));
    }

    [Fact]
    public async Task CodexDuplicateIdPrefersNewestReadableTranscriptNotJustNewestMetadata()
    {
        var home = Directory.CreateTempSubdirectory("libercode-native-duplicates-");
        try
        {
            var logs = home.CreateSubdirectory("sessions");
            var provider = new ProviderInstanceInfo("codex-fixture", ProviderDriverKind.Codex, "Codex", "", false, false, [],
                new ProviderConfiguration(HomePath: home.FullName));
            var header = JsonSerializer.Serialize(new
            {
                type = "session_meta",
                payload = new { id = "duplicate-session", cwd = home.FullName }
            });
            var older = Path.Combine(logs.FullName, "older-readable.jsonl");
            var newer = Path.Combine(logs.FullName, "newer-copy.jsonl");
            await File.WriteAllLinesAsync(older, [header, Event("The older prompt", "2026-08-24T10:00:00Z")]);
            await File.WriteAllLinesAsync(newer, [header, "{corrupt"]);
            File.SetLastWriteTimeUtc(older, Written.UtcDateTime);
            File.SetLastWriteTimeUtc(newer, Written.AddMinutes(1).UtcDateTime);

            var setup = new ProviderSetup(home.FullName);
            var candidate = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None));
            Assert.Equal("older-readable.jsonl", candidate.File);
            Assert.Equal("The older prompt", Assert.Single((await setup.ReadNativeSessionAsync(candidate, CancellationToken.None)).Messages).Content);

            // A large, valid early record pushes the conversation outside the scan
            // preview. Full validation of duplicate copies must still prefer it.
            var longRecord = JsonSerializer.Serialize(new { type = "other", data = new string('x', 70_000) });
            await File.WriteAllLinesAsync(newer, [header, longRecord, Event("The current prompt", "2026-08-24T10:05:00Z")]);
            File.SetLastWriteTimeUtc(newer, Written.AddMinutes(2).UtcDateTime);
            candidate = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None));
            Assert.Equal("newer-copy.jsonl", candidate.File);
            Assert.Equal("The current prompt", Assert.Single((await setup.ReadNativeSessionAsync(candidate, CancellationToken.None)).Messages).Content);
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(ProviderDriverKind.Codex, "sessions")]
    [InlineData(ProviderDriverKind.Claude, "projects")]
    [InlineData(ProviderDriverKind.Pi, "sessions")]
    public async Task ProductionScanAndReadSalvageCompleteRowsAroundCorruption(
        ProviderDriverKind driver, string root)
    {
        var home = Directory.CreateTempSubdirectory("libercode-native-recovery-");
        try
        {
            var logs = home.CreateSubdirectory(root).CreateSubdirectory("project");
            const string id = "original-session-id";
            const string question = "Original question";
            const string reply = "Complete response after corrupt row";
            const string followUp = "Last complete follow-up";
            const string promptTime = "2026-08-24T10:00:00Z";
            var provider = new ProviderInstanceInfo("fixture", driver, "Test", "", false, false, [],
                new ProviderConfiguration(HomePath: home.FullName));
            string PiMessage(string rowId, string parentId, string role, string content) =>
                JsonSerializer.Serialize(new
                {
                    type = "message", id = rowId, parentId, timestamp = promptTime,
                    message = new { role, content }
                });
            string ClaudeMessage(string role, string content) =>
                JsonSerializer.Serialize(new
                {
                    type = role, sessionId = id, cwd = home.FullName, timestamp = promptTime,
                    message = new { role, content }
                });

            var initial = driver switch
            {
                ProviderDriverKind.Codex => new[]
                {
                    JsonSerializer.Serialize(new { type = "session_meta", payload = new { id, cwd = home.FullName } }),
                    Event(question, promptTime)
                },
                ProviderDriverKind.Claude => [ClaudeMessage("user", question)],
                _ =>
                [
                    JsonSerializer.Serialize(new { type = "session", id, cwd = home.FullName }),
                    PiMessage("q", "", "user", question)
                ]
            };
            var afterCorruption = driver switch
            {
                ProviderDriverKind.Codex => new[] { Assistant(reply), Event(followUp, promptTime) },
                ProviderDriverKind.Claude => [ClaudeMessage("assistant", reply), ClaudeMessage("user", followUp)],
                _ => [PiMessage("a", "q", "assistant", reply), PiMessage("q2", "a", "user", followUp)]
            };
            var truncated = driver switch
            {
                ProviderDriverKind.Codex => Event("not a complete JSONL record", promptTime)[..^1],
                ProviderDriverKind.Claude => ClaudeMessage("user", "not a complete JSONL record")[..^1],
                _ => PiMessage("q3", "q2", "user", "not a complete JSONL record")[..^1]
            };

            // No terminating newline: this is a realistically interrupted append.
            await File.WriteAllTextAsync(Path.Combine(logs.FullName, "damaged-but-readable.jsonl"),
                string.Join('\n', [.. initial, "{malformed interior", "[]", .. afterCorruption, truncated]));
            await File.WriteAllTextAsync(Path.Combine(logs.FullName, "unrecoverable.jsonl"),
                string.Join('\n', "{malformed only", "[]", truncated));

            var setup = new ProviderSetup(home.FullName);
            var candidate = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None));
            Assert.Equal("project/damaged-but-readable.jsonl", candidate.File);
            Assert.Equal(id, candidate.Id);
            Assert.Equal(home.FullName, candidate.Folder);
            Assert.Equal(question, candidate.Title);
            var history = await setup.ReadNativeSessionAsync(candidate, CancellationToken.None);
            Assert.Equal(id, history.Candidate.Id);
            Assert.Equal([
                ("user", question), ("assistant", reply), ("user", followUp)
            ], history.Messages.Select(message => (message.Role, message.Content)));
            Assert.Equal(DateTimeOffset.Parse(promptTime), history.Messages[0].CreatedAt);
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task NativeDiscoveryRefusesTheSameIdFromDistinctLocalProjectFolders()
    {
        var home = Directory.CreateTempSubdirectory("libercode-native-folder-collision-");
        try
        {
            var logs = home.CreateSubdirectory("sessions");
            var projectA = home.CreateSubdirectory("repo-a").FullName;
            var projectB = home.CreateSubdirectory("repo-b").FullName;
            var provider = new ProviderInstanceInfo("fixture", ProviderDriverKind.Codex, "Fixture", "", false, false, [],
                new ProviderConfiguration(HomePath: home.FullName));
            const string duplicated = "same-reported-id";
            const string unaffected = "unambiguous-id";
            var older = Path.Combine(logs.FullName, "older-a.jsonl");
            var newer = Path.Combine(logs.FullName, "newer-b.jsonl");
            var isolated = Path.Combine(logs.FullName, "independent.jsonl");
            string Metadata(string id, string folder) =>
                JsonSerializer.Serialize(new { type = "session_meta", payload = new { id, cwd = folder } });

            await File.WriteAllLinesAsync(older, [Metadata(duplicated, projectA), Event("Only in repository A", "2026-08-24T10:00:00Z")]);
            await File.WriteAllLinesAsync(isolated, [Metadata(unaffected, projectB), Event("Other session remains visible", "2026-08-24T10:00:00Z")]);
            File.SetLastWriteTimeUtc(older, Written.UtcDateTime);
            var setup = new ProviderSetup(home.FullName);
            var prior = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None), item => item.Id == duplicated);

            await File.WriteAllLinesAsync(newer, [Metadata(duplicated, projectB), Event("Only in repository B", "2026-08-24T10:00:00Z")]);
            File.SetLastWriteTimeUtc(newer, Written.AddMinutes(1).UtcDateTime);

            var selected = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None));
            Assert.Equal(unaffected, selected.Id);
            Assert.Equal(projectB, selected.Folder);
            Assert.Equal("Other session remains visible",
                Assert.Single((await setup.ReadNativeSessionAsync(selected, CancellationToken.None)).Messages).Content);
            await Assert.ThrowsAsync<IOException>(() => setup.ReadNativeSessionAsync(prior with { File = "newer-b.jsonl" }, CancellationToken.None));

            // Same-folder copies are still legitimate (e.g. local metadata may
            // include a textual /./ alias). The normal newest-readable rule applies.
            await File.WriteAllLinesAsync(newer, [Metadata(duplicated, Path.Combine(projectA, ".")),
                Event("Newest same-repository copy", "2026-08-24T10:00:00Z")]);
            File.SetLastWriteTimeUtc(newer, Written.AddMinutes(2).UtcDateTime);
            selected = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None), item => item.Id == duplicated);
            Assert.Equal("newer-b.jsonl", selected.File);
            Assert.Equal("Newest same-repository copy",
                Assert.Single((await setup.ReadNativeSessionAsync(selected, CancellationToken.None)).Messages).Content);
        }
        finally { home.Delete(recursive: true); }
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
