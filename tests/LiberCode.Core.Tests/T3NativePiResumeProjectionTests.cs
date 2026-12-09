using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativePiResumeProjectionTests
{
    // Frozen adapter.test.ts:1545. These are inert path spellings only;
    // nothing checks, opens, or writes a file or starts a provider.
    [Fact]
    public void ExistingRouteKeepsExactSessionAtSpawnAndDoesNotEraseModelSelection()
    {
        const string nativeId = "b777e460-4b02-4686-839f-ef779b2f309c";
        const string sessionDirectory = "inert-session-directory";
        const string sessionFile = "inert-session-directory/record.jsonl";
        var route = new PiSessionRoute(sessionDirectory, "inert-workspace", nativeId, sessionFile);
        var model = new ModelSelection("fixture", ProviderDriverKind.Pi, "fixture/exact-model", "off");
        var build = typeof(ProviderSetup).GetMethod("PiTurnArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
        var arguments = Assert.IsType<string[]>(build.Invoke(null, [Array.Empty<string>(), model, route]));

        Assert.Equal(["--mode", "rpc", "--session-dir", sessionDirectory, "--session", sessionFile,
            "--no-approve", "--model", "fixture/exact-model", "--thinking", "off"], arguments);
        Assert.True(route.MatchesRequested((nativeId, sessionFile)));
        Assert.False(route.MatchesRequested((nativeId, "another-inert-record")));
        Assert.False(route.MatchesRequested(("another-id", sessionFile)));
        Assert.False(route.MatchesRequested(null));
    }
}
