using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeTitledMultiChoiceSchemaTests
{
    [Fact]
    public void PassiveArraySchemaRetainsLabelDescriptionAndValueSeparately()
    {
        using var fixture = JsonDocument.Parse("""
            {"sessionId":"fixture-session","mode":"form","message":"Pick areas","requestedSchema":{
              "type":"object","required":["areas"],"properties":{"areas":{"type":"array","minItems":1,"items":{"anyOf":[
                {"const":"engine","title":"Engine","description":"Core logic"},
                {"const":"view","title":"Interface"}
              ]}}}
            }}
            """);
        var field = Assert.Single(Assert.IsType<OpenCodeAcpForms.Field[]>(OpenCodeAcpForms.Read(fixture.RootElement)));
        Assert.True(field.Question.Multiple);
        Assert.True(field.Question.Required);
        Assert.Equal(1, field.Minimum);
        Assert.Collection(field.Question.Options,
            first => { Assert.Equal("Engine", first.Label); Assert.Equal("Core logic", first.Description); },
            second => { Assert.Equal("Interface", second.Label); Assert.Empty(second.Description); });
        Assert.Equal("engine", field.Values["Engine"]);
        Assert.Equal("view", field.Values["Interface"]);
    }
}
