using System.Reflection;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativePiSelectionProjectionTests
{
    private const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;

    [Fact] // Frozen adapter.test.ts:1865, with non-addressable provider identifiers.
    public void ExactInventoryKeepsSlashBearingProviderAndModelParts()
    {
        var resolve = typeof(ProviderSetup).GetMethod("ResolvePiSelection", StaticPrivate)!;
        using var inventory = JsonDocument.Parse("""
            [{"provider":"router","id":"router/auto"},{"provider":"hub/region/tenant","id":"model-v2"}]
            """);
        Assert.Equal(("router", "router/auto"), Resolve("router/router/auto", inventory.RootElement));
        Assert.Equal(("hub/region/tenant", "model-v2"), Resolve("hub/region/tenant/model-v2", inventory.RootElement));

        using var ambiguous = JsonDocument.Parse("""
            [{"provider":"hub/region","id":"model-v2"},{"provider":"hub","id":"region/model-v2"}]
            """);
        Assert.Null(resolve.Invoke(null, ["hub/region/model-v2", ambiguous.RootElement]));

        (string, string) Resolve(string slug, JsonElement catalog) =>
            Assert.IsType<(string, string)>(resolve.Invoke(null, [slug, catalog]));
    }

    [Fact] // Passive launch-argument subsets of frozen adapter.test.ts:1918,2080.
    public void ExplicitThinkingFollowsTheRequestWithoutChangingConfiguredDefaults()
    {
        var explicitOriginal = Build("fixture/model-a", "high");
        var explicitNext = Build("fixture/model-b", "high");
        var appDefault = Build("default", "");
        Assert.Equal(["--model", "fixture/model-a", "--thinking", "high"], explicitOriginal[4..]);
        Assert.Equal(["--model", "fixture/model-b", "--thinking", "high"], explicitNext[4..]);
        Assert.Equal(["--model", "fixture/configured-default", "--thinking", "medium"], appDefault[4..]);

        static string[] Build(string model, string thinking)
        {
            var build = typeof(ProviderSetup).GetMethod("PiTurnArguments", StaticPrivate)!;
            string[] configured = ["--model", "fixture/configured-default", "--thinking", "medium"];
            return Assert.IsType<string[]>(build.Invoke(null,
                [configured, new ModelSelection("fixture", ProviderDriverKind.Pi, model, thinking), null]));
        }
    }
}
