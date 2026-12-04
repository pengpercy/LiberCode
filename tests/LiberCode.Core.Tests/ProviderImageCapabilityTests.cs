using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderImageCapabilityTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("null", null)]
    [InlineData("false", null)]
    [InlineData("\"image\"", null)]
    [InlineData("[\"IMAGE\"]", null)]
    [InlineData("[1,\"image\"]", null)]
    [InlineData("[\"video\"]", null)]
    [InlineData("[]", false)]
    [InlineData("[\"text\"]", false)]
    [InlineData("[\"audio\"]", false)]
    [InlineData("[\"text\",\"audio\"]", false)]
    [InlineData("[\"image\"]", true)]
    [InlineData("[\"audio\",\"image\",\"text\"]", true)]
    public void CodexCatalogPreservesUnknownUnsupportedAndAdvertisedImageCapabilities(string? rawModalities, bool? expected)
    {
        var fixture = rawModalities is null ? "" : ",\"inputModalities\":" + rawModalities;
        using var json = JsonDocument.Parse("{\"model\":\"fixture\",\"displayName\":\"Fixture\""
            + ",\"supportedReasoningEfforts\":[{\"reasoningEffort\":\"low\",\"description\":\"Quick\"}]"
            + ",\"defaultReasoningEffort\":\"low\"" + fixture + "}");

        var model = Assert.IsType<ModelDescriptor>(ProviderSetup.ReadCodexCatalogModel(json.RootElement));
        Assert.Equal(ProviderDriverKind.Codex, model.Driver);
        Assert.Equal("fixture", model.Id);
        Assert.Equal(expected, model.SupportsImageInput);
        Assert.Equal("low", model.DefaultEffort);
        Assert.Equal("low", Assert.Single(model.EffortLevels));

        var serialized = JsonSerializer.Serialize(model, LiberCodeJsonContext.Default.ModelDescriptor);
        var roundTrip = Assert.IsType<ModelDescriptor>(JsonSerializer.Deserialize(serialized, LiberCodeJsonContext.Default.ModelDescriptor));
        Assert.Equal(expected, roundTrip.SupportsImageInput);
    }

    [Fact]
    public void PositiveCapabilityDoesNotMakeAnOtherwiseUnselectableCodexModelVisible()
    {
        using var hidden = JsonDocument.Parse("""{"model":"fixture","hidden":true,"inputModalities":["image"]}""");
        using var missingId = JsonDocument.Parse("""{"inputModalities":["image"]}""");
        Assert.Null(ProviderSetup.ReadCodexCatalogModel(hidden.RootElement));
        Assert.Null(ProviderSetup.ReadCodexCatalogModel(missingId.RootElement));
    }
}
