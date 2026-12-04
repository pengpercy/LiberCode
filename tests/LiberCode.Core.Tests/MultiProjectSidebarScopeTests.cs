using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MultiProjectSidebarScopeTests
{
    [Fact]
    public void LegacySingleAndVersionedMultipleSelectionsRoundTripByExactId()
    {
        Assert.Equal(new[] { "old" }, SidebarProjectScope.ReadSelection("old"));
        Assert.Equal("old", SidebarProjectScope.WriteSelection(["old", "old"]));
        Assert.Equal(new[] { "LOCAL", "local", "remote" }, SidebarProjectScope.ReadSelection(
            SidebarProjectScope.WriteSelection(["remote", "local", "LOCAL", "local", " "])));
        Assert.Equal(new[] { "project-scope-v2:legacy-id" },
            SidebarProjectScope.ReadSelection(SidebarProjectScope.WriteSelection(["project-scope-v2:legacy-id"])));
        Assert.Empty(SidebarProjectScope.ReadSelection("project-scope-v2:["));
    }

    [Fact]
    public void ChecklistKeepsUnavailablePreferredProjectsAndNeverAddsAnUnshownId()
    {
        var shown = Ids("local", "remote", "now-archived");
        var available = Ids("local", "remote", "newly-added");
        var preferred = SidebarProjectScope.ApplyChecklist(["saved-archived", "now-archived", "local"],
            shown, Ids("remote", "newly-added"), available.Contains);
        Assert.Equal(new[] { "now-archived", "remote", "saved-archived" }, preferred);
        Assert.Equal(new[] { "remote" }, SidebarProjectScope.ResolveSelection(preferred, available.Contains));
        available.Add("now-archived");
        Assert.Equal(new[] { "now-archived", "remote" }, SidebarProjectScope.ResolveSelection(preferred, available.Contains));
        Assert.Empty(SidebarProjectScope.ApplyChecklist(preferred, shown, Ids(), available.Contains));
    }

    [Fact]
    public void DatabaseRestoresMultipleSelectionsWithoutWritingBackEffectiveFallback()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-multi-project-scope-");
        try
        {
            var path = Path.Combine(folder.FullName, "workspace.db");
            var serialized = SidebarProjectScope.WriteSelection(["same-name:a", "same-name:b"]);
            using (var store = new SqliteOrchestrationEngine(path))
                store.WriteSetting(SidebarProjectScope.SettingKey, serialized);

            using var reopened = new SqliteOrchestrationEngine(path);
            var saved = SidebarProjectScope.ReadSelection(reopened.ReadSetting(SidebarProjectScope.SettingKey));
            Assert.Equal(new[] { "same-name:a", "same-name:b" }, saved);
            Assert.Empty(SidebarProjectScope.ResolveSelection(saved, _ => false));
            Assert.Equal(serialized, reopened.ReadSetting(SidebarProjectScope.SettingKey));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    private static HashSet<string> Ids(params string[] ids) => new(ids, StringComparer.Ordinal);
}
