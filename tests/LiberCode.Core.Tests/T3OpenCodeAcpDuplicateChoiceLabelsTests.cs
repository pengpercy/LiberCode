using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpDuplicateChoiceLabelsTests
{
    private const string Shape = """
        {"mode":"form","message":"Which result should be used?","requestedSchema":{"type":"object","properties":{
          "result":{"type":"array","title":"Result","minItems":1,"items":{"anyOf":[
            {"const":" first\t","title":"Result","description":"First result"},
            {"const":"second","title":"Result","description":"Second result"}
          ]}}
        },"required":["result"]}}
        """;

    [Fact]
    public async Task DistinctInternalSelectionsPreserveRawOrderWithoutAcceptingLabelsOrRawAliases()
    {
        var request = Assert.IsType<ProviderUserQuestion>(Parse(Shape));
        var options = Assert.Single(request.Questions).Options;
        Assert.Equal(new[] { "Result", "Result" }, options.Select(option => option.Label));
        Assert.Equal(new[] { "First result", "Second result" }, options.Select(option => option.Description));
        var keys = options.Select(option => Assert.IsType<string>(option.SelectionId)).ToArray();
        Assert.NotEqual(keys[0], keys[1]);
        Assert.False(request.TryAnswer(Answers("Result")));
        Assert.False(request.TryAnswer(Answers(" first\t")));
        Assert.False(request.TryAnswer(Answers("second")));
        Assert.True(request.IsPending);
        Assert.True(request.TryAnswer(Answers(keys)));
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        Assert.Equal(new[] { " first\t", "second" }, reply.RootElement.GetProperty("content").GetProperty("result")
            .EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public void GeneratedIdentifiersDoNotAliasAnyRawValueOrVisibleLabelAndRemainStable()
    {
        var collision = Shape.Replace(" first\\t", "#acp-choice-0", StringComparison.Ordinal)
            .Replace("second", "#acp-choice-1", StringComparison.Ordinal)
            .Replace("\"title\":\"Result\",\"description\"", "\"title\":\"#acp-choice-2\",\"description\"", StringComparison.Ordinal);
        var first = Assert.IsType<ProviderUserQuestion>(Parse(collision));
        var other = Assert.IsType<ProviderUserQuestion>(Parse(collision));
        var keys = Assert.Single(first.Questions).Options.Select(option => option.SelectionId).ToArray();
        Assert.Equal(new[] { "#acp-choice-3", "#acp-choice-4" }, keys);
        Assert.Equal(keys, Assert.Single(other.Questions).Options.Select(option => option.SelectionId));
        foreach (var alias in new[] { "#acp-choice-0", "#acp-choice-1", "#acp-choice-2" })
            Assert.False(first.TryAnswer(Answers(alias)));
        Assert.True(first.IsPending);
    }

    [Fact]
    public void DuplicateRawValuesOrIndistinguishableChoicesStillRejectTheSchema()
    {
        Assert.Null(Parse(Shape.Replace("\"const\":\"second\"", "\"const\":\" first\\t\"", StringComparison.Ordinal)));
        Assert.Null(Parse(Shape.Replace("Second result", "First result", StringComparison.Ordinal)));
    }

    private static Dictionary<string, IReadOnlyList<string>> Answers(params string[] values) => new() { ["result"] = values };

    private static ProviderUserQuestion? Parse(string shape)
    {
        using var document = JsonDocument.Parse(shape);
        return ProviderUserQuestion.ParseOpenCodeElicitation("duplicate-choices", document.RootElement, Path.GetTempPath());
    }
}
