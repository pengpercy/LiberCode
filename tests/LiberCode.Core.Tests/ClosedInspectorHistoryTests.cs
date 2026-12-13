using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClosedInspectorHistoryTests
{
    [Fact]
    public void OrdinaryTabsAreNewestFirstAndAlreadyOpenEntriesAreConsumedOnlyForTheirOwner()
    {
        var entries = ClosedInspectorHistory.Read("peer\tFiles").Close("a", "Files").Close("a", "Diff");
        Assert.Equal("Diff", entries.Next("a", []));
        Assert.Equal("Files", entries.Next("a", ["Diff"]));
        Assert.Null(entries.Next("unknown", []));
        Assert.Equal("peer\tFiles", entries.Consume("a", ["Diff", "Files"]).Serialize());
        Assert.Equal("a\tFiles\npeer\tFiles", entries.Consume("a", ["Diff"]).Serialize());
        Assert.Equal("a\tFiles\na\tDiff\npeer\tFiles", entries.Close("a", "Files").Serialize());
    }

    [Fact]
    public void OnlyBoundedOrdinaryPanelIdentitiesCanSurviveRoundTrip()
    {
        var entries = ClosedInspectorHistory.Read("owner\tFiles\nowner\tFiles\npeer\tTerminal\npeer\tPreview\npeer\tDiff\textra")
            .Close("owner", "Preview").Close("owner", "Terminal").Close("bad\nowner", "Diff");
        Assert.Equal("owner\tFiles", entries.Serialize());
        for (var index = 0; index < 40; index++) entries = entries.Close($"owner-{index}", "Diff");
        Assert.Null(entries.Next("owner", []));
        Assert.Equal("Diff", ClosedInspectorHistory.Read(entries.Serialize()).Next("owner-39", []));
        Assert.Empty(ClosedInspectorHistory.Read(new string('x', 9000) + "\nowner\tDiff").Serialize());
    }

    [Fact]
    public void SideHistoryRetainsOnlyCanonicalPairsAndNeverOccupiesAnOpenSideSlot()
    {
        const string owner = "thread:11111111111111111111111111111111";
        const string side = "thread:abcdef1234567890abcdef1234567890";
        var mixed = $"{owner}\t{side}\n{owner}\tDiff\npeer\tFiles\n{owner}\t{side}\n" +
            $"{owner}\t{owner}\n{owner}\tSide Thread\n{owner}\tPreview\n{owner}\tTerminal\n" +
            $"{owner}\t{side}\tPrivate title\n{owner}\t{side.ToUpperInvariant()}\n{owner}\tthread:private\n" +
            $"other\t{side}\n{owner}\thttps://private.example";
        var history = ClosedInspectorHistory.Read(mixed);
        Assert.Equal($"{owner}\t{side}\n{owner}\tDiff\npeer\tFiles", history.Serialize());
        Assert.Equal(side, history.Next(owner, []));
        Assert.Equal("Diff", history.Next(owner, ["Side Thread"]));
        Assert.Null(history.Next(owner, ["Side Thread", "Diff"]));
        Assert.Null(history.Next("other", []));
        Assert.Equal($"{owner}\t{side}\npeer\tFiles", history.Consume(owner, ["Side Thread", "Diff"]).Serialize());
        Assert.Equal($"{owner}\tDiff\npeer\tFiles", history.Consume(owner, [side]).Serialize());
    }

    [Fact]
    public void AStaleReopenDoesNotDiscardADifferentChoiceOrAnotherWindowsHistory()
    {
        var folder = Directory.CreateTempSubdirectory("panel-history-");
        try
        {
            var path = Path.Combine(folder.FullName, "app.db");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            owner.UpdateClosedInspectorHistory("a", "Files");
            peer.UpdateClosedInspectorHistory("b", "Diff");
            peer.UpdateClosedInspectorHistory("a", "Diff");
            owner.UpdateClosedInspectorHistory("a", "Files", []);
            Assert.Equal("a\tDiff\nb\tDiff\na\tFiles", peer.ReadClosedInspectorHistory().Serialize());
            owner.UpdateClosedInspectorHistory("a", "Files", ["Diff"]);
            Assert.Equal("b\tDiff", peer.ReadClosedInspectorHistory().Serialize());
        }
        finally { folder.Delete(recursive: true); }
    }
}
