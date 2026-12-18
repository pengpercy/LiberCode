using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpArrayMinimumTests
{
    private const string Shape = """
        {"mode":"form","message":"Choose","requestedSchema":{"type":"object","properties":{
          "targets":{"type":"array","minItems":1,"items":{"type":"string","enum":["web","mobile"]}},
          "extras":{"type":"array","items":{"type":"string","enum":["web","mobile"]}},
          "platforms":{"type":"array","minItems":1,"items":{"type":"string","enum":["web","mobile"]}},
          "pair":{"type":"array","minItems":2,"items":{"type":"string","enum":["web","mobile"]}}
        },"required":["targets","pair"]}}
        """;

    [Fact]
    public async Task ExactOptionalPositiveMinimumIsOmittedButZeroMinimumIsAnEmptyArray()
    {
        var request = Parse(Shape);
        Assert.Equal(new[] { false, true, true, false }, request.Questions.Select(request.MaySkip));
        var answers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["targets"] = ["web"], ["extras"] = [], ["platforms"] = [], ["pair"] = ["web"]
        };
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["pair"] = ["web", "mobile"];
        Assert.True(request.TryAnswer(answers));
        Assert.False(request.IsPending);
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        Assert.Equal("""{"action":"accept","content":{"targets":["web"],"extras":[],"pair":["web","mobile"]}}""",
            reply.RootElement.GetRawText());
    }

    [Fact]
    public async Task OptionalNonemptySelectionMustStillMeetItsOwnMinimumAndMaximum()
    {
        var request = Parse(Shape.Replace(
            "\"platforms\":{\"type\":\"array\",\"minItems\":1",
            "\"platforms\":{\"type\":\"array\",\"minItems\":2,\"maxItems\":2", StringComparison.Ordinal));
        var answers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["targets"] = ["web"], ["extras"] = [], ["platforms"] = ["web"], ["pair"] = ["web", "mobile"]
        };
        Assert.False(request.IsValidSelectionCount("platforms", 1));
        Assert.False(request.IsValidSelectionCount("platforms", 3));
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["platforms"] = ["web", "web"];
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["platforms"] = ["web", "mobile", "web"];
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["platforms"] = ["mobile", "web"];
        Assert.True(request.TryAnswer(answers));
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        Assert.Equal("""["mobile","web"]""", reply.RootElement.GetProperty("content").GetProperty("platforms").GetRawText());
    }

    private static ProviderUserQuestion Parse(string shape)
    {
        using var document = JsonDocument.Parse(shape);
        return Assert.IsType<ProviderUserQuestion>(
            ProviderUserQuestion.ParseOpenCodeElicitation("array-minimum", document.RootElement, Path.GetTempPath()));
    }
}
