using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpOptionalTextTests
{
    [Theory]
    [InlineData(0, """{"action":"accept","content":{"notes":""}}""")]
    [InlineData(1, """{"action":"accept","content":{}}""")]
    public async Task UnansweredOptionalTextUsesEmptyOnlyWhenTheSchemaAllowsIt(int minimum, string expected)
    {
        var request = Read(minimum, required: false);
        Assert.True(request.TryAnswer(new Dictionary<string, IReadOnlyList<string>> { ["notes"] = [] }));
        Assert.Equal(expected, await request.TakeAnswerAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RequiredBlankDoesNotResolveTheOwnedRequest()
    {
        var request = Read(0, required: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = request.TakeAnswerAsync(deadline.Token);
        foreach (var invalid in new string[][] { [], [""], [" "] })
        {
            Assert.False(request.TryAnswer(new Dictionary<string, IReadOnlyList<string>> { ["notes"] = invalid }));
            Assert.True(request.IsPending);
            Assert.False(pending.IsCompleted);
        }
        Assert.True(request.TryAnswer(new Dictionary<string, IReadOnlyList<string>> { ["notes"] = ["text"] }));
        Assert.Equal("""{"action":"accept","content":{"notes":"text"}}""", await pending);
        Assert.Null(await request.TakeAnswerAsync(deadline.Token));
    }

    private static ProviderUserQuestion Read(int minimum, bool required)
    {
        const string optional = """{"mode":"form","message":"Review notes","requestedSchema":{"type":"object","properties":{"notes":{"type":"string","minLength":0}},"required":[]}}""";
        var schema = minimum == 1 ? optional.Replace("minLength\":0", "minLength\":1", StringComparison.Ordinal) : optional;
        if (required) schema = schema.Replace("required\":[]", "required\":[\"notes\"]", StringComparison.Ordinal);
        using var document = JsonDocument.Parse(schema);
        return Assert.IsType<ProviderUserQuestion>(
            ProviderUserQuestion.ParseOpenCodeElicitation("optional-text", document.RootElement, Path.GetTempPath()));
    }
}
