using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class InspectorBatchCloseHistoryTests
{
    [Fact]
    public void ValidBatchMergesCurrentPeerHistoryWhileInvalidBatchPreservesIt()
    {
        var folder = Directory.CreateTempSubdirectory("inspector-batch-close-");
        try
        {
            var path = Path.Combine(folder.FullName, "app.db");
            using var active = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            peer.UpdateClosedInspectorHistory("peer", "Files");
            Assert.Null(active.RecordInspectorPanelBatchClose("owner", ["Diff", "Terminal"]));
            Assert.Equal("peer\tFiles", peer.ReadClosedInspectorHistory().Serialize());
            var saved = active.RecordInspectorPanelBatchClose("owner", ["Files", "Diff"]);
            Assert.NotNull(saved);
            Assert.Equal("owner\tDiff\nowner\tFiles\npeer\tFiles", saved.Serialize());
            Assert.Equal(saved.Serialize(), peer.ReadClosedInspectorHistory().Serialize());
            Assert.Null(active.RecordInspectorPanelBatchClose("owner", ["Files", "Files"]));
            Assert.Equal(saved.Serialize(), peer.ReadClosedInspectorHistory().Serialize());
        }
        finally { folder.Delete(recursive: true); }
    }
}
