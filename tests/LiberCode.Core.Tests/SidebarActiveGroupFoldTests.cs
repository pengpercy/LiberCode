using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarActiveGroupFoldTests
{
    [Fact]
    public void InitiallyExpandedPreferencesHaveExactProjectAndStaleRevisionsCannotOverwriteThem()
    {
        var id = Guid.NewGuid();
        var first = new SidebarActiveGroupFoldKey("project:first", id);
        var other = new SidebarActiveGroupFoldKey("project:other", id);
        Assert.True(SidebarActiveGroupFold.TryRead(null, out var initial));
        Assert.Empty(initial.Collapsed);
        var one = Assert.IsType<string>(SidebarActiveGroupFold.Change(null, initial.Revision, first, true));
        Assert.True(SidebarActiveGroupFold.TryRead(one, out var current));
        Assert.Equal(first, Assert.Single(current.Collapsed));
        Assert.Null(SidebarActiveGroupFold.Change(one, initial.Revision, other, true));
        var both = Assert.IsType<string>(SidebarActiveGroupFold.Change(one, current.Revision, other, true));
        Assert.True(SidebarActiveGroupFold.TryRead(both, out var pair));
        var remaining = Assert.IsType<string>(SidebarActiveGroupFold.Change(both, pair.Revision, first, false));
        Assert.True(SidebarActiveGroupFold.TryRead(remaining, out var end));
        Assert.Equal(other, Assert.Single(end.Collapsed));
        Assert.NotEqual(initial.Revision, end.Revision);
    }

    [Fact]
    public void FoldHistoryKeepsOnlyTwoHundredMostRecentChoicesAndDoesNotResetMalformedBytes()
    {
        string? raw = null;
        var keys = Enumerable.Range(0, 202).Select(i => new SidebarActiveGroupFoldKey($"project:{i}", Guid.NewGuid())).ToArray();
        foreach (var key in keys)
        {
            Assert.True(SidebarActiveGroupFold.TryRead(raw, out var previous));
            raw = Assert.IsType<string>(SidebarActiveGroupFold.Change(raw, previous.Revision, key, true));
        }
        Assert.True(SidebarActiveGroupFold.TryRead(raw, out var latest));
        Assert.Equal(keys[2..], latest.Collapsed);
        Assert.Null(SidebarActiveGroupFold.Change(raw, latest.Revision, keys[^1], true));
        Assert.Null(SidebarActiveGroupFold.Change("{\"malformed\":true}", Guid.Empty, keys[^1], true));
        Assert.Null(SidebarActiveGroupFold.Change(new string('x', 70_000), Guid.Empty, keys[^1], true));
    }
}
