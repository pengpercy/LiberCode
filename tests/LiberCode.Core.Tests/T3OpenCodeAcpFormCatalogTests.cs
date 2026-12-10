using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpFormCatalogTests
{
    [Fact]
    public void CompanionTextRemainsSeparateFromTheCatalogChoice()
    {
        using var fixture = JsonDocument.Parse("""
            {"mode":"form","message":"Questions","requestedSchema":{"type":"object","properties":{
              "q0":{"type":"string","title":"Color preference",
                     "oneOf":[{"const":"red","title":"Red"},{"const":"blue","title":"Blue"}]},
              "q0_custom":{"type":"string","title":"Other","minLength":1},
              "q1":{"type":"string","title":"Notes"}
            }}}
            """);
        var fields = Assert.IsType<OpenCodeAcpForms.Field[]>(OpenCodeAcpForms.Read(fixture.RootElement));
        Assert.Equal(new[] { "q0", "q0_custom", "q1" }, fields.Select(field => field.Question.Id));
        Assert.Equal("blue", fields[0].Values["Blue"]);
        Assert.Empty(fields[1].Values);
        Assert.Equal(1, fields[1].Minimum);
    }
}
