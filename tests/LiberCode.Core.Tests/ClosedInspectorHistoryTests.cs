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
