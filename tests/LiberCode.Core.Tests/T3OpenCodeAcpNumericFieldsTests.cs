using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpNumericFieldsTests
{
    private const string Shape = """
        {"mode":"form","message":"Configure limits","requestedSchema":{"type":"object",
          "properties":{"limit":{"type":"integer"},"ratio":{"type":"number"},
                        "retries":{"type":"integer"},"threshold":{"type":"number"}},
          "required":["retries","threshold"]}}
        """;

    [Fact]
    public async Task BlankOptionsAreOmittedButBlankRequiredNeverCompletes()
    {
        using var shape = JsonDocument.Parse(Shape);
        var request = Parse(shape);
        Assert.False(request.TryAnswer(Answers("", "0.5")));
        Assert.True(request.IsPending);
        Assert.False(request.TryAnswer(Answers("3", "")));
        Assert.True(request.IsPending);
        Assert.False(request.CanAttachTo("retries"));
        Assert.True(request.TryAnswer(Answers("3", "0.5")));
        Assert.False(request.IsPending);
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        Assert.Equal("""{"action":"accept","content":{"retries":3,"threshold":0.5}}""", reply.RootElement.GetRawText());
        Assert.Null(await request.TakeAnswerAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("3.5","0.5")]
    [InlineData("3.00000000000000001","0.5")]
    [InlineData("1e-500","0.5")]
    [InlineData("3","1e400")]
    [InlineData("3","NaN")]
    [InlineData("3","Infinity")]
    [InlineData("3","0,5")]
    [InlineData("3","0.5, 1")]
    public async Task InvalidInputCanBeCorrectedWithoutCompleting(string integer, string number)
    {
        using var shape = JsonDocument.Parse(Shape);
        var request = Parse(shape);
        Assert.False(request.TryAnswer(Answers(integer, number)));
        Assert.True(request.IsPending);
        Assert.True(request.TryAnswer(Answers("2.50e1", "-0.125")));
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        var content = reply.RootElement.GetProperty("content");
        Assert.Equal(25d, content.GetProperty("retries").GetDouble());
        Assert.Equal(-0.125, content.GetProperty("threshold").GetDouble());
    }

    [Fact]
    public async Task MalformedUnicodeAndControlInputRefuseWithoutCompleting()
    {
        using var shape = JsonDocument.Parse(Shape);
        var request = Parse(shape);
        foreach (var raw in new[] { "\uD800", "3\uD800", "３", "−3", "3\u0000", "\u00853" })
        {
            Assert.False(request.IsValidCustomAnswer("retries", raw));
            Assert.False(request.TryAnswer(Answers(raw, "0.5")));
            Assert.True(request.IsPending);
        }
        Assert.True(request.IsValidCustomAnswer("retries", " 3 "));
        Assert.True(request.TryAnswer(Answers(" 3 ", "0.5")));
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        Assert.Equal(3, reply.RootElement.GetProperty("content").GetProperty("retries").GetInt32());
    }

    [Fact]
    public async Task NullAnswerElementsNeverCompleteNumericStringOrArrayFields()
    {
        using var shape = JsonDocument.Parse("""
            {"mode":"form","message":"Configure limits","requestedSchema":{"type":"object",
              "properties":{"count":{"type":"integer"},"note":{"type":"string"},
                            "flags":{"type":"array","items":{"type":"string","enum":["fast"]}}},
              "required":["note","flags"]}}
            """);
        var request = Parse(shape);
        var answers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["count"] = ["3"], ["note"] = ["ready"], ["flags"] = ["fast"]
        };
        // Even an optional numeric field may not interpret null as a blank answer.
        foreach (var field in new[] { "count", "note", "flags" })
        {
            var original = answers[field];
            answers[field] = [null!];
            Assert.False(request.TryAnswer(answers));
            Assert.True(request.IsPending);
            answers[field] = original;
        }
        Assert.True(request.TryAnswer(answers));
        using var reply = JsonDocument.Parse((await request.TakeAnswerAsync(CancellationToken.None))!);
        Assert.Equal("""{"action":"accept","content":{"count":3,"note":"ready","flags":["fast"]}}""",
            reply.RootElement.GetRawText());
    }

    [Theory]
    [InlineData("\"minimum\":0")]
    [InlineData("\"enum\":[1]")]
    [InlineData("\"default\":1")]
    [InlineData("\"oneOf\":[{\"const\":1}]")]
    [InlineData("\"maxLength\":10")]
    public void UnsupportedNumericConstraintsFailClosed(string keyword)
    {
        using var shape = JsonDocument.Parse(Shape.Replace(
            "\"limit\":{\"type\":\"integer\"}", "\"limit\":{\"type\":\"integer\"," + keyword + "}", StringComparison.Ordinal));
        Assert.Null(ProviderUserQuestion.ParseOpenCodeElicitation("numeric-test", shape.RootElement, Path.GetTempPath()));
    }

    [Fact]
    public async Task RetiringTheExactRequestClearsAnUnconsumedReply()
    {
        using var shape = JsonDocument.Parse(Shape);
        var request = Parse(shape);
        var other = Parse(shape);
        Assert.True(request.TryAnswer(Answers("3", "0.5")));
        request.Retire();
        Assert.Null(await request.TakeAnswerAsync(CancellationToken.None));
        Assert.False(request.TryAnswer(Answers("3", "0.5")));
        Assert.True(other.IsPending);
        Assert.True(other.TryCancel());
        Assert.Null(await other.TakeAnswerAsync(CancellationToken.None));
    }

    private static ProviderUserQuestion Parse(JsonDocument shape) => Assert.IsType<ProviderUserQuestion>(
        ProviderUserQuestion.ParseOpenCodeElicitation("numeric-test", shape.RootElement, Path.GetTempPath()));

    private static Dictionary<string, string> Answers(string integer, string number) => new()
    {
        ["limit"] = "", ["ratio"] = "", ["retries"] = integer, ["threshold"] = number
    };
}
