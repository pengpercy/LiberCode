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
