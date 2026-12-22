using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class ClaudeLargeInitialImageImportTests(ITestOutputHelper output)
{
    [Fact]
    public async Task DiscoversOwnedClaudeHistoryWithImageOverOneMiBInFirstPrompt()
    {
        var home = Directory.CreateTempSubdirectory("libercode-claude-large-image-");
        try
        {
            // Frozen AgentSessionScanner.test.ts:1492. The base64 field is inert
            // synthetic text, not a picture and never passed to an image decoder.
            var logs = home.CreateSubdirectory("projects").CreateSubdirectory("-large-image");
            var workspace = home.CreateSubdirectory("workspace").FullName;
            const string id = "large-image-session";
            const string relative = "-large-image/large-image-session.jsonl";
            var file = Path.Combine(logs.FullName, id + ".jsonl");
            var provider = new ProviderInstanceInfo("claude-fixture", ProviderDriverKind.Claude, "Fixture", "",
                false, false, [], new ProviderConfiguration(HomePath: home.FullName));
            var data = string.Join('\n',
                JsonSerializer.Serialize(new { type = "queue-operation", operation = "enqueue", sessionId = id }),
                JsonSerializer.Serialize(new { type = "queue-operation", operation = "dequeue", sessionId = id }),
                JsonSerializer.Serialize(new
                {
                    type = "user", cwd = workspace, sessionId = id, timestamp = "2026-08-24T10:00:00.000Z",
                    message = new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = "Look at this screenshot" },
                            new { type = "image", source = new { type = "base64", media_type = "image/png", data = new string('A', 1_100 * 1024) } }
                        }
                    }
                }),
                JsonSerializer.Serialize(new
                {
                    type = "assistant", sessionId = id, timestamp = "2026-08-24T10:01:00.000Z",
                    message = new { role = "assistant", content = new[] { new { type = "text", text = "Done" } } }
                }));
            await File.WriteAllTextAsync(file, data);
            var written = new DateTimeOffset(2026, 8, 24, 11, 0, 0, TimeSpan.Zero);
            File.SetLastWriteTimeUtc(file, written.UtcDateTime);
            var bytes = await File.ReadAllBytesAsync(file);
            Assert.True(bytes.Length > 1024 * 1024);
            var setup = new ProviderSetup(home.FullName);
            // The exact complete record and existing authorized full read work.
            // The regression must be discovery, not JSON generation, decoding
            // or an inability to import an image-rich Claude conversation.
            var complete = Assert.IsType<NativeSessionHistory>(ProviderSetup.ParseNativeHistory(provider, relative, data, written));
            Assert.Equal(id, complete.Candidate.Id);
            Assert.Equal(workspace, complete.Candidate.Folder);
            var full = await setup.ReadNativeSessionAsync(complete.Candidate, CancellationToken.None);
            Assert.Equal(new[] { "Look at this screenshot", "Done" }, full.Messages.Select(message => message.Content));
            Assert.Equal(new[] { "user", "assistant" }, full.Messages.Select(message => message.Role));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
            output.WriteLine("native Claude large image preflight: existing authorized full read yields exact prompt and answer, inert image text exceeds 1 MiB, source unchanged");

            var candidates = await setup.ScanNativeSessionsAsync(provider, CancellationToken.None);
            if (candidates.Count == 0)
                output.WriteLine("native Claude large image old outcome: bounded discovery omits the owned first prompt while full read succeeds");
            Assert.True(candidates.Count == 1,
                "native Claude large image red: discovery must retain the local session whose first prompt contains a bounded large image field");
            var candidate = Assert.Single(candidates);
            Assert.Equal(id, candidate.Id);
            Assert.Equal(relative, candidate.File);
            Assert.Equal(workspace, candidate.Folder);
            var history = await setup.ReadNativeSessionAsync(candidate, CancellationToken.None);
            Assert.Equal(new[] { "Look at this screenshot", "Done" }, history.Messages.Select(message => message.Content));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
            output.WriteLine("native Claude large image accepted: exact discovered local session, cached prompt and answer, unchanged source");
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }
}
