using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpDuplicateSingleChoiceTests
{
    private const string Shape = """
        {"mode":"form","message":"Which result should be used?","requestedSchema":{"type":"object","properties":{
          "result":{"type":"string","title":"Result","oneOf":[
            {"const":" first\t","title":"Result","description":"First result"},
            {"const":"second","title":"Result","description":"Second result"}
          ]}
        },"required":["result"]}}
        """;

    [Fact]
    public async Task UnknownDisplayOrRawAliasIsInertAndSelectionReturnsExactlyOneRawString()
    {
        var request = Assert.IsType<ProviderUserQuestion>(Parse(Shape));
        var options = Assert.Single(request.Questions).Options;
        Assert.Equal(new[] { "Result", "Result" }, options.Select(option => option.Label));
        var keys = options.Select(option => Assert.IsType<string>(option.SelectionId)).ToArray();
        Assert.NotEqual(keys[0], keys[1]);
        foreach (var invalid in new[] { "", "Result", " first\t", "second" })
        {
            Assert.False(request.TryAnswer(new Dictionary<string, string> { ["result"] = invalid }));
            Assert.True(request.IsPending);
        }
        Assert.False(request.TryAnswer(new Dictionary<string, IReadOnlyList<string>> { ["result"] = keys }));
        Assert.True(request.IsPending);
        Assert.True(request.TryAnswer(new Dictionary<string, string> { ["result"] = keys[0] }));
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        Assert.Equal(" first\t", reply.RootElement.GetProperty("content").GetProperty("result").GetString());
    }

    [Fact]
    public void AmbiguousDuplicateTitledSinglesStillFailClosed()
    {
        Assert.Null(Parse(Shape.Replace("Second result", "First result", StringComparison.Ordinal)));
        Assert.Null(Parse(Shape.Replace("\"const\":\"second\"", "\"const\":\" first\\t\"", StringComparison.Ordinal)));
    }

    private static ProviderUserQuestion? Parse(string shape)
    {
        using var document = JsonDocument.Parse(shape);
        return ProviderUserQuestion.ParseOpenCodeElicitation("duplicate-single", document.RootElement, Path.GetTempPath());
    }
}
