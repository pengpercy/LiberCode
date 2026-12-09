using System.Text.Json;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeDraftRouteMetadataTests
{
    // Partial counterpart to useDraftEnvironmentRouting.browser.test.tsx:458/477.
    // The native metadata preserves the difference between Use Default and an
    // explicit local choice; there is no claim that it transfers drafts between hosts.
    [Theory]
    [InlineData(null, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void DefaultAndExplicitWorkspaceModesStayDistinctInNativeDraftMetadata(bool? choice, bool hasChoice)
    {
        var preferences = new NewThreadDraftPreferences("inert-project", "fixture-machine", null, null,
            choice, null, false);
        var schema = NewThreadDraftJsonContext.Default.NewThreadDraftPreferences;

        var restored = Assert.IsType<NewThreadDraftPreferences>(JsonSerializer.Deserialize(
            JsonSerializer.Serialize(preferences, schema), schema));

        Assert.Equal(choice, restored.WorkspaceOverride);
        Assert.Equal(hasChoice, restored.HasChoice);
        Assert.True(restored.MatchesProject("inert-project", "fixture-machine"));
        Assert.False(restored.MatchesProject("inert-project", "other-inert-machine"));
    }
}
