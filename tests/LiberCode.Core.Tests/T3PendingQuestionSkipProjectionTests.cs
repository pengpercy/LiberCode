using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PendingQuestionSkipProjectionTests
{
    [Fact]
    public void OpenCodeAllowsSkippingAnOptionalMultiChoiceWithoutMakingEveryFieldSkippable()
    {
        using var wire = JsonDocument.Parse("""
            {"questions":[
              {"header":"Scope","question":"Which scope?","multiple":false,"custom":false,
               "options":[{"label":"A","description":"One"}]},
              {"header":"Features","question":"Which extras?","multiple":true,"custom":false,
               "options":[{"label":"B","description":"Two"}]}
            ]}
            """);

        Assert.True(ProviderUserQuestion.TryParseOpenCode("synthetic-question", wire.RootElement, out var parsed));
        var request = Assert.IsType<ProviderUserQuestion>(parsed);
        var single = request.Questions[0];
        var multiple = request.Questions[1];
        Assert.False(request.MaySkip(single));
        Assert.True(request.MaySkip(multiple));
        Assert.False(request.MaySkip(multiple with { Required = true }));
        Assert.True(request.IsPending);
    }
}
