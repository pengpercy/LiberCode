using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarNavigationPreferencesTests
{
    [Fact]
    public void OneEntryChangesWithoutTouchingOtherEntriesAndResetWritesDefault()
    {
        var state = SidebarNavigationPreferences.Parse(null).SetVisible(SidebarNavigationEntry.Issues, false);
        Assert.False(state.IsVisible(SidebarNavigationEntry.Issues));
        Assert.True(state.IsVisible(SidebarNavigationEntry.PullRequests));
        Assert.True(state.IsVisible(SidebarNavigationEntry.Usage));
        Assert.True(state.HasHiddenEntries);
        Assert.Equal("2", state.Serialize());
        Assert.Equal(state, SidebarNavigationPreferences.Parse(state.Serialize()));
        Assert.Equal(state, state.SetVisible((SidebarNavigationEntry)8, false));
        Assert.Equal(default(SidebarNavigationPreferences), state.SetVisible(SidebarNavigationEntry.Issues, true));
    }

    [Theory]
    [InlineData("8")]
    [InlineData("-1")]
    [InlineData("not a mask")]
    public void UnrecognizedStorageDefaultsToShowingAllStandardEntries(string body)
    {
        var state = SidebarNavigationPreferences.Parse(body);
        Assert.False(state.HasHiddenEntries);
        Assert.All(new[] { SidebarNavigationEntry.PullRequests, SidebarNavigationEntry.Issues, SidebarNavigationEntry.Usage },
            entry => Assert.True(state.IsVisible(entry)));
    }
}
