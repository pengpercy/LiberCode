using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeQuestionPresentationTests
{
    [Fact]
    public void PassiveQuestionPreviewKeepsMultipleAndCustomFlagsIndependent()
    {
        using var wire = JsonDocument.Parse("""
            {"questions":[
              {"header":"First","question":"Pick labels","multiple":true,"custom":false,
               "options":[{"label":"A","description":"First choice"},{"label":"B","description":"Second choice"}]},
              {"header":"Second","question":"Pick or describe","multiple":false,"custom":true,
               "options":[{"label":"C","description":"Third choice"}]},
              {"header":"Third","question":"Describe","options":[]}
            ]}
            """);

        Assert.True(ProviderUserQuestion.TryParseOpenCode("fixture-question", wire.RootElement, out var parsed));

        Assert.Collection(parsed!.Questions,
            first =>
            {
                Assert.True(first.Multiple);
                Assert.False(first.AllowsOther);
                Assert.Equal(new[] { "A", "B" }, first.Options.Select(option => option.Label));
            },
            second =>
            {
                Assert.False(second.Multiple);
                Assert.True(second.AllowsOther);
                Assert.Equal("C", Assert.Single(second.Options).Label);
            },
            third =>
            {
                Assert.False(third.Multiple);
                Assert.True(third.AllowsOther);
                Assert.Empty(third.Options);
            });
    }
}
