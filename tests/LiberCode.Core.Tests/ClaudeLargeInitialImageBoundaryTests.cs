using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeLargeInitialImageBoundaryTests
{
    private static readonly DateTimeOffset Written = new(2026, 8, 24, 11, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("decoy")]
    [InlineData("oversized")]
    [InlineData("bad-base64")]
    [InlineData("incomplete-then-real")]
    [InlineData("sidechain")]
    [InlineData("meta")]
    [InlineData("compact-summary")]
    [InlineData("duplicate-id")]
    [InlineData("foreign-queue-id")]
    [InlineData("earlier-user")]
    public async Task RejectsUnownedMalformedOrOutOfScopeLargeMetadataWithoutReadingPastRecord(string variant)
    {
        var home = Directory.CreateTempSubdirectory("libercode-claude-large-image-boundary-");
        try
        {
            var logs = home.CreateSubdirectory("projects").CreateSubdirectory("p");
            var folder = home.CreateSubdirectory("workspace").FullName;
            const string id = "fixture";
            var file = Path.Combine(logs.FullName, id + ".jsonl");
            var row = LargeRow(id, folder, variant == "oversized" ? 2_200_000 : 1_100 * 1024,
                blockType: variant == "decoy" ? "other" : "image",
                suffix: variant == "bad-base64" ? "!" : "");
            row = variant switch
            {
                "sidechain" => row[..^1] + ",\"isSidechain\":true}",
                "meta" => row[..^1] + ",\"isMeta\":true}",
                "compact-summary" => row[..^1] + ",\"isCompactSummary\":true}",
                "duplicate-id" => row[..^1] + ",\"sessionId\":\"other\"}",
                "incomplete-then-real" => row[..^1] + "\n" + SmallRow(id, folder),
                _ => row
            };
            var queueId = variant == "foreign-queue-id" ? "foreign" : id;
            var preceding = Queue(queueId) + "\n";
            if (variant == "earlier-user")
                preceding += "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"Earlier without cwd\"}}\n";
            await File.WriteAllTextAsync(file, preceding + row);
            File.SetLastWriteTimeUtc(file, Written.UtcDateTime);
            var bytes = await File.ReadAllBytesAsync(file);
            var setup = new ProviderSetup(home.FullName);
            Assert.Empty(await setup.ScanNativeSessionsAsync(Source(home.FullName), CancellationToken.None));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task CompleteFinalImageRecordAtEofIsDiscoverableWithoutNewline()
    {
        var home = Directory.CreateTempSubdirectory("libercode-claude-large-image-eof-");
        try
        {
            var logs = home.CreateSubdirectory("projects").CreateSubdirectory("p");
            var folder = home.CreateSubdirectory("workspace").FullName;
            var file = Path.Combine(logs.FullName, "eof.jsonl");
            await File.WriteAllTextAsync(file, Queue("eof") + "\n" + LargeRow("eof", folder, 1_100 * 1024));
            File.SetLastWriteTimeUtc(file, Written.UtcDateTime);
            var setup = new ProviderSetup(home.FullName);
            var candidate = Assert.Single(await setup.ScanNativeSessionsAsync(Source(home.FullName), CancellationToken.None));
            Assert.Equal("eof", candidate.Id);
            Assert.Equal("Prompt", Assert.Single((await setup.ReadNativeSessionAsync(candidate, CancellationToken.None)).Messages).Content);
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task AggregateLargeRecordAllowanceNeverPreventsOrdinarySmallMetadata()
    {
        var home = Directory.CreateTempSubdirectory("libercode-claude-large-image-budget-");
        try
        {
            var logs = home.CreateSubdirectory("projects").CreateSubdirectory("p");
            var folder = home.CreateSubdirectory("workspace").FullName;
            // Four admitted completions fit the aggregate 8 MiB extra-read cap;
            // a fifth cannot finish. The ordinary old path still sees its row.
            for (var i = 0; i < 6; i++)
            {
                var id = $"large-{i}";
                var file = Path.Combine(logs.FullName, id + ".jsonl");
                await File.WriteAllTextAsync(file, Queue(id) + "\n" + LargeRow(id, folder, 1_800_000));
                File.SetLastWriteTimeUtc(file, Written.AddMinutes(-i).UtcDateTime);
            }
            var ordinary = Path.Combine(logs.FullName, "ordinary.jsonl");
            await File.WriteAllTextAsync(ordinary, SmallRow("ordinary", folder));
            File.SetLastWriteTimeUtc(ordinary, Written.AddHours(-1).UtcDateTime);
            var setup = new ProviderSetup(home.FullName);
            var candidates = await setup.ScanNativeSessionsAsync(Source(home.FullName), CancellationToken.None);
            Assert.Equal(new[] { "large-0", "large-1", "large-2", "large-3", "ordinary" },
                candidates.Select(candidate => candidate.Id).OrderBy(id => id, StringComparer.Ordinal));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => setup.ScanNativeSessionsAsync(
                Source(home.FullName), cancelled.Token));
        }
        finally { home.Delete(recursive: true); }
    }

    private static ProviderInstanceInfo Source(string home) =>
        new("claude-large-boundary", ProviderDriverKind.Claude, "Fixture", "", false, false, [],
            new ProviderConfiguration(HomePath: home));

    private static string Queue(string id) => JsonSerializer.Serialize(new
    {
        type = "queue-operation", operation = "enqueue", sessionId = id
    });

    private static string SmallRow(string id, string folder) => JsonSerializer.Serialize(new
    {
        type = "user", sessionId = id, cwd = folder, timestamp = "2026-08-24T10:00:00.000Z",
        message = new { role = "user", content = "Prompt" }
    });

    private static string LargeRow(string id, string folder, int length, string blockType = "image", string suffix = "") =>
        JsonSerializer.Serialize(new
        {
            type = "user", sessionId = id, cwd = folder, timestamp = "2026-08-24T10:00:00.000Z",
            message = new
            {
                role = "user",
                content = new object[]
                {
                    new { type = "text", text = "Prompt" },
                    new { type = blockType, source = new { type = "base64", media_type = "image/png", data = new string('A', length) + suffix } }
                }
            }
        });
}
