using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpOptionalChoicesTests
{
    private const string Shape = """
        {"mode":"form","message":"Configure run","requestedSchema":{"type":"object","properties":{
          "extras":{"type":"boolean"},"mode":{"type":"string","enum":["","fast"]},
          "confirm":{"type":"boolean"},"tier":{"type":"string","enum":["free","pro"]}
        },"required":["confirm","tier"]}}
        """;

    [Fact]
    public async Task SkippedAndExplicitEmptyChoicesProduceDistinctTypedReplies()
    {
        var skipped = Assert.IsType<ProviderUserQuestion>(Parse(Shape));
        var answers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["extras"] = [], ["mode"] = [], ["confirm"] = ["true"], ["tier"] = ["pro"]
        };
        Assert.True(skipped.TryAnswer(answers));
        Assert.Equal("""{"action":"accept","content":{"confirm":true,"tier":"pro"}}""",
            await skipped.TakeAnswerAsync(CancellationToken.None));

        var selected = Assert.IsType<ProviderUserQuestion>(Parse(Shape));
        answers["extras"] = ["false"];
        answers["mode"] = ["\"\""];
        Assert.False(selected.CanAttachTo("extras"));
        Assert.False(selected.CanAttachTo("mode"));
        Assert.True(selected.TryAnswer(answers));
        Assert.Equal("""{"action":"accept","content":{"extras":false,"mode":"","confirm":true,"tier":"pro"}}""",
            await selected.TakeAnswerAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RequiredBooleanCannotBeSkippedAndUnknownWireLabelsCannotCommit()
    {
        var request = Assert.IsType<ProviderUserQuestion>(Parse(Shape));
        var answers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["extras"] = ["true"], ["mode"] = [], ["confirm"] = [], ["tier"] = ["pro"]
        };
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["confirm"] = ["False"];
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["confirm"] = ["false"];
        answers["mode"] = [""];
        Assert.False(request.TryAnswer(answers)); // A raw blank is not the selected literal label.
        Assert.True(request.IsPending);
        answers["mode"] = ["fast"];
        Assert.True(request.TryAnswer(answers));
        Assert.Equal("""{"action":"accept","content":{"extras":true,"mode":"fast","confirm":false,"tier":"pro"}}""",
            await request.TakeAnswerAsync(CancellationToken.None));
    }

    [Fact]
    public void CollidingLabelsUnsupportedConstraintsAndNonSingleEmptyEnumsFailClosed()
    {
        const string emptyEnum = """{"type":"string","enum":["","fast"]}""";
        Assert.Null(Parse(Shape.Replace(emptyEnum, """{"type":"string","enum":["","fast","\"\""]}""", StringComparison.Ordinal)));
        Assert.Null(Parse(Shape.Replace(emptyEnum, """{"type":"string","enum":["\"\"",""]}""", StringComparison.Ordinal)));
        Assert.Null(Parse(Shape.Replace(emptyEnum, """{"type":"string","enum":["","fast"],"minLength":1}""", StringComparison.Ordinal)));
        Assert.Null(Parse(Shape.Replace(emptyEnum, """{"type":"array","items":{"type":"string","enum":["","fast"]}}""", StringComparison.Ordinal)));
        Assert.Null(Parse(Shape.Replace("""{"type":"boolean"}""", """{"type":"boolean","default":true}""", StringComparison.Ordinal)));
    }

    private static ProviderUserQuestion? Parse(string shape)
    {
        using var document = JsonDocument.Parse(shape);
        return ProviderUserQuestion.ParseOpenCodeElicitation("optional-choices", document.RootElement, Path.GetTempPath());
    }
}
