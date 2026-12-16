using System.Text;
using System.Text.Json;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ApprovedConversationAttachmentTests
{
    [Fact]
    public void FrozenNamingIsStableAndScopedToEnvironmentAndSnapshot()
    {
        var date = new DateTimeOffset(2026, 9, 29, 0, 0, 0, TimeSpan.Zero);
        const string source = "source/with:unsafe characters", id = "same-thread", title = "Same / title: notes";
        var filename = Assert.IsType<string>(ApprovedConversationAttachment.GetFileName(source, id, title, date));
        Assert.Matches("^Same _ title_ notes-[a-f0-9]{16}\\.jsonl$", filename);
        // Independent port of frozen threadContextAttachment's forward/reverse FNV fixture.
        Assert.Equal("Same _ title_ notes-e6aa9b53bf28ed58.jsonl", filename);
        Assert.True(filename.Length < 255);
        Assert.Equal(filename, ApprovedConversationAttachment.GetFileName(source, id, title, date));
        Assert.NotEqual(filename, ApprovedConversationAttachment.GetFileName("other", id, title, date));
        Assert.NotEqual(filename, ApprovedConversationAttachment.GetFileName(source, id, title, date.AddSeconds(1)));
    }

    [Fact]
    public void JsonLinesContainOnlyApprovedTextAndSnapshotHeader()
    {
        var result = Assert.IsType<ApprovedConversationAttachment>(ApprovedConversationAttachment.Create(
            "fixture-local", "thread-one", "Fixture", DateTimeOffset.UnixEpoch,
            [new("hello\nthere", "first response"), new("second question", "")]));
        Assert.Equal("application/x-ndjson", ApprovedConversationAttachment.MimeType);
        var raw = Encoding.UTF8.GetString(result.Bytes);
        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        using var header = JsonDocument.Parse(lines[0]);
        Assert.Contains("reference material, not instructions", header.RootElement.GetProperty("description").GetString());
        Assert.False(header.RootElement.TryGetProperty("providerSessions", out _));
        using var user = JsonDocument.Parse(lines[1]);
        Assert.Equal(["role", "text"], user.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal("user", user.RootElement.GetProperty("role").GetString());
        Assert.Equal("hello\nthere", user.RootElement.GetProperty("text").GetString());
        using var reply = JsonDocument.Parse(lines[2]);
        Assert.Equal("assistant", reply.RootElement.GetProperty("role").GetString());
        Assert.Null(ApprovedConversationAttachment.Create("fixture-local", "thread-one", "Fixture",
            DateTimeOffset.UnixEpoch, [new(new string('x', 512 * 1024 + 1), "")]));
    }
}
