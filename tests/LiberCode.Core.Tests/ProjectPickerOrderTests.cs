using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectPickerOrderTests
{
    [Fact]
    public void MovesVisibleProjectsWithoutLosingUnavailableOrArchivedIdsAcrossReopen()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-project-order-");
        try
        {
            var path = Path.Combine(folder.FullName, "workspace.db");
            using (var sqlite = new SqliteOrchestrationEngine(path))
            {
                var order = ProjectPickerOrder.Complete(["archived", "project:a", "unavailable", "project:b"],
                    ["project:c", "project:a", "project:b"]);
                var moved = ProjectPickerOrder.Swap(order, "project:b", "project:a");
                sqlite.WriteSetting(ProjectPickerOrder.SettingKey, ProjectPickerOrder.Write(moved));
            }
            using var reopened = new SqliteOrchestrationEngine(path);
            var saved = ProjectPickerOrder.Read(reopened.ReadSetting(ProjectPickerOrder.SettingKey));
            Assert.Equal(["archived", "project:b", "unavailable", "project:a", "project:c"], saved);
            Assert.Equal(["archived", "project:b", "unavailable", "project:a", "project:c", "new"],
                ProjectPickerOrder.Complete(saved, ["new", "project:a", "archived"]));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void EmptyOverrideStaysResetAcrossReopenAndDoesNotModifyProjectSettings()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-project-order-reset-");
        try
        {
            var path = Path.Combine(folder.FullName, "workspace.db");
            const string archived = "archived";
            const string pinned = "pinned";
            using (var store = new SqliteOrchestrationEngine(path))
            {
                store.WriteSetting(ProjectConfiguration.SettingKey(archived), new ProjectConfiguration { Archived = true }.Serialize());
                store.WriteSetting(ProjectConfiguration.SettingKey(pinned), new ProjectConfiguration { Pinned = true }.Serialize());
                store.WriteSetting(ProjectPickerOrder.SettingKey, ProjectPickerOrder.Write(["b", pinned, "absent", archived, "a"]));
                store.WriteSetting(ProjectPickerOrder.SettingKey, ProjectPickerOrder.Write([]));
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            var saved = ProjectPickerOrder.Read(reopened.ReadSetting(ProjectPickerOrder.SettingKey));
            Assert.Empty(saved);
            Assert.Equal([pinned, "a", "b"], ProjectPickerOrder.Complete(saved, [pinned, "a", "b"]));
            Assert.True(ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey(archived))).Archived);
            Assert.True(ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey(pinned))).Pinned);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-list")]
    [InlineData("null")]
    public void MissingAndInvalidDataFallBackDeterministically(string? raw)
    {
        Assert.Equal(["a", "b"], ProjectPickerOrder.Complete(ProjectPickerOrder.Read(raw), ["a", "b", "a"]));
        Assert.Equal(["a", "b"], ProjectPickerOrder.Read("""["a",null,"a","b",""]"""));
    }
}
