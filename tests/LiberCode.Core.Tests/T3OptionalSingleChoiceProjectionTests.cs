using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OptionalSingleChoiceProjectionTests
{
    [Fact]
    public void ElicitationCanSkipAnOptionalSingleChoiceButNotItsRequiredSibling()
    {
        using var wire = JsonDocument.Parse("""
            {"mode":"form","message":"Synthetic options",
              "requestedSchema":{"type":"object","required":["requiredChoice"],"properties":{
                "optionalChoice":{"type":"string","oneOf":[{"const":"one","title":"One"},{"const":"two","title":"Two"}]},
                "requiredChoice":{"type":"string","oneOf":[{"const":"a","title":"A"},{"const":"b","title":"B"}]}
              }}}
            """);
        // The parser holds this inert label only. Never import or open anything.
        var request = Assert.IsType<ProviderUserQuestion>(
            ProviderUserQuestion.ParseOpenCodeElicitation("synthetic-question", wire.RootElement, "unused-fixture-root"));
        Assert.Collection(request.Questions,
            optional => { Assert.False(optional.Multiple); Assert.True(request.MaySkip(optional)); },
            required => { Assert.False(required.Multiple); Assert.False(request.MaySkip(required)); });
        Assert.True(request.IsPending);
    }
}
